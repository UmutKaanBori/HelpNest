using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

public sealed record KnowledgeAnswer(bool Answered, string Text, double Probability, double Threshold, IReadOnlyList<KbCandidate> Candidates,
    string Mode, string Reason, IReadOnlyList<string> Unsupported);

/// <summary>
/// Mağaza bilgi bankası: politika parçalarından cümle indeksi, hibrit arama, cevaplanabilirlik ve sadakat kontrolü.
/// Cümle vektörleri bir kez hesaplanır ve hn.store_sentence_vectors tablosunda saklanır (PDF yüklenince arka planda).
/// Embedding modeli yoksa BM25 + "bm25" cevaplanabilirlik değişkeniyle çalışır.
/// </summary>
public static class KnowledgeService
{
    public enum Mode { Strict, Agreement, Loose, Off }

    static readonly ConcurrentDictionary<string, HybridRetriever> Indexes = new();

    public static void EnsureSchema(SqliteConnection db) => SchemaOnce.Run(db, "KnowledgeService", () =>
    {
        using var c = db.CreateCommand();
        c.CommandText = """
            CREATE TABLE IF NOT EXISTS store_sentence_vectors (
                store_id INTEGER NOT NULL,
                sentence_hash TEXT NOT NULL,
                model_version TEXT NOT NULL,
                vector BLOB NOT NULL,
                PRIMARY KEY (store_id, sentence_hash, model_version)
            )
            """;
        c.ExecuteNonQuery();
    });

    /// <summary>Site sayfasındaki kısa ama tam cümleler de bilgidir ("Pazar kapalıyız."); PDF'te 25 karakter sınırı sürer (satır artıkları).</summary>
    public static int MinLength(string url) => url != "" ? 12 : 25;

    /// <summary>GroundedAnswerer ile aynı cümle bölme kuralı (PDF'te ≥ 25, sitede ≥ 12 karakter, tekrarsız).</summary>
    public static List<KbSentence> SplitSentences(IEnumerable<(string Title, int Page, string Text)> chunks) =>
        SplitSentences(chunks.Select(c => (c.Title, c.Page, c.Text, "")));

    /// <summary>Url: site sayfası parçası (Prompt 05); PDF parçasında boş.</summary>
    public static List<KbSentence> SplitSentences(IEnumerable<(string Title, int Page, string Text, string Url)> chunks)
    {
        var list = new List<KbSentence>();
        var seen = new HashSet<string>();
        foreach (var (title, page, text, url) in chunks)
            foreach (var raw in Regex.Split(text, @"(?<=[.!?])\s+|\n+"))
            {
                string s = raw.Trim();
                if (s.Length < MinLength(url) || !seen.Add(s)) continue;
                list.Add(new KbSentence("s" + list.Count, title, s, page, url));
            }
        return list;
    }

    internal static List<(string Title, int Page, string Text, string Url)> Chunks(SqliteConnection db, long store)
    {
        var rows = new List<(string Title, int Page, string Text, string Url)>();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT section_title, page_number, chunk_text FROM store_policy_chunks WHERE store_id=$s ORDER BY id";
            c.Parameters.AddWithValue("$s", store);
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                string title = r.GetString(0), text = r.GetString(2); int page = r.GetInt32(1);
                // PDF parçası cümle ortasında bölünmüşse kalan kısım önceki parçaya eklenir; yarım cümle cevap olamaz.
                if (rows.Count > 0 && text.Length > 0 && char.IsLower(text[0]) && rows[^1].Text.TrimEnd() is { Length: > 0 } prev && !".!?:".Contains(prev[^1]))
                {
                    var end = Regex.Match(text, @"[.!?](\s+|$)");
                    int cut = end.Success ? end.Index + end.Length : text.Length;
                    rows[^1] = rows[^1] with { Text = prev + " " + text[..cut].Trim() };
                    text = text[cut..];
                    if (text.Trim().Length == 0) continue;
                }
                rows.Add((title, page, text, ""));
            }
        }
        using (var t = db.CreateCommand())
        {
            t.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='site_chunks'";
            if (Convert.ToInt64(t.ExecuteScalar()) == 0) return rows;
        }
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT section_title, chunk_text, url FROM site_chunks WHERE store_id=$s ORDER BY id";
            c.Parameters.AddWithValue("$s", store);
            using var r = c.ExecuteReader();
            while (r.Read()) rows.Add((r.GetString(0), 0, r.GetString(1), r.GetString(2)));
        }
        return rows;
    }

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..32];

    internal static string ContentKey(long store, List<(string Title, int Page, string Text, string Url)> chunks) =>
        $"{store}:" + Hash(string.Join("\n", chunks.Select(c => c.Title + "\u0001" + c.Text + "\u0001" + c.Url)));

    static float[][]? Vectors(SqliteConnection db, long store, List<KbSentence> sentences, EmbeddingModel emb)
    {
        var map = VectorsFor(db, store, sentences.Select(s => s.Text).Distinct().ToList(), emb);
        return sentences.Select(s => map[s.Text]).ToArray();
    }

    /// <summary>Metinlerin vektörleri: veritabanında saklananlar okunur, eksikler hesaplanıp saklanır.</summary>
    internal static Dictionary<string, float[]> VectorsFor(SqliteConnection db, long store, List<string> texts, EmbeddingModel emb)
    {
        EnsureSchema(db);
        var cached = new Dictionary<string, float[]>();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT sentence_hash, vector FROM store_sentence_vectors WHERE store_id=$s AND model_version=$v";
            c.Parameters.AddWithValue("$s", store); c.Parameters.AddWithValue("$v", emb.Version);
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                var bytes = (byte[])r[1];
                var v = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, v, 0, bytes.Length);
                cached[r.GetString(0)] = v;
            }
        }
        var missing = texts.Where(s => !cached.ContainsKey(Hash(s))).ToList();
        if (missing.Count > 0)
        {
            var computed = emb.EmbedBatch(missing, query: false);
            using var tx = db.BeginTransaction();
            for (int i = 0; i < missing.Count; i++)
            {
                string h = Hash(missing[i]);
                cached[h] = computed[i];
                var bytes = new byte[computed[i].Length * 4];
                Buffer.BlockCopy(computed[i], 0, bytes, 0, bytes.Length);
                using var ins = db.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR REPLACE INTO store_sentence_vectors(store_id,sentence_hash,model_version,vector) VALUES($s,$h,$v,$b)";
                ins.Parameters.AddWithValue("$s", store); ins.Parameters.AddWithValue("$h", h);
                ins.Parameters.AddWithValue("$v", emb.Version); ins.Parameters.AddWithValue("$b", bytes);
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return texts.ToDictionary(s => s, s => cached[Hash(s)]);
    }

    /// <summary>Mağazanın güncel parçalarından indeks (içerik özetiyle önbelleklenir; belge değişince yeniden kurulur).</summary>
    public static HybridRetriever? Index(SqliteConnection db, long store, string root, AnswerabilityModel? ans)
    {
        var chunks = Chunks(db, store);
        if (chunks.Count == 0) return null;
        return FromChunks(chunks, root, ans, ContentKey(store, chunks), db, store);
    }

    /// <summary>Taslak metinden geçici indeks ("yayımlamadan önce dene"): vektörler saklanmaz.</summary>
    public static HybridRetriever? DraftIndex(string draftText, string root, AnswerabilityModel? ans) =>
        string.IsNullOrWhiteSpace(draftText) ? null : FromChunks([("Taslak", 0, draftText, "")], root, ans, "draft:" + Hash(draftText), null, 0);

    static HybridRetriever? FromChunks(List<(string, int, string, string)> chunks, string root, AnswerabilityModel? ans, string key, SqliteConnection? db, long store)
    {
        var emb = EmbeddingModel.TryLoad(root, out _);
        key += emb == null ? ":bm25" : ":" + emb.Version;
        if (Indexes.TryGetValue(key, out var hit)) return hit;
        var sentences = SplitSentences(chunks);
        if (sentences.Count == 0) return null;
        float[][]? vectors = emb == null ? null : db != null ? Vectors(db, store, sentences, emb) : emb.EmbedBatch(sentences.Select(s => s.Text).ToList(), false).ToArray();
        var r = new HybridRetriever(sentences, emb, vectors)
        {
            Fusion = ans?.Fusion ?? FusionMethod.Linear,
            LinearWeight = ans?.LinearWeight ?? 0.5,
        };
        if (Indexes.Count > 200) Indexes.Clear();
        Indexes[key] = r;
        return r;
    }

    static readonly System.Threading.Channels.Channel<(string Db, long Store, string Root)> WarmQueue =
        System.Threading.Channels.Channel.CreateUnbounded<(string, long, string)>();
    static int workerStarted;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<long, (string State, DateTime At, string? Error)> IndexState = new();

    /// <summary>Mağazanın arama indeksi durumu: sirada, indeksleniyor, hazir, hata (yoksa bilinmiyor). Panel "İndeksleniyor…" gösterir.</summary>
    public static object IndexStatus(long store) => IndexState.TryGetValue(store, out var s)
        ? new { state = s.State, at = s.At.ToString("O"), error = s.Error }
        : new { state = "bilinmiyor", at = (string?)null, error = (string?)null };

    /// <summary>
    /// İndeksleme işini tek bir arka plan işçisine sıraya koyar: istek beklemez; işler sırayla, 2 sn gecikmeyle ve
    /// "database is locked" durumunda artan beklemeyle yeniden denenerek çalışır (kayıt isteğiyle yazma çakışmasını önler).
    /// </summary>
    public static void QueueWarm(string helpnestDbPath, long store, string root)
    {
        IndexState[store] = ("sirada", DateTime.UtcNow, null);
        WarmQueue.Writer.TryWrite((helpnestDbPath, store, root));
        if (Interlocked.Exchange(ref workerStarted, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await foreach (var job in WarmQueue.Reader.ReadAllAsync())
            {
                await Task.Delay(2000);
                IndexState[job.Store] = ("indeksleniyor", DateTime.UtcNow, null);
                string? error = "veritabanı kilitli kaldı (5 deneme)";
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try { Warm(job.Db, job.Store, job.Root); error = null; break; }
                    catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6) { await Task.Delay(1000 * (attempt + 1)); }
                    catch (Exception e) { Console.Error.WriteLine($"Bilgi bankası indekslenemedi (mağaza {job.Store}): {e.Message}"); error = e.Message; break; }
                }
                // Aynı mağaza için sırada yeni iş varsa durum "sirada" kalır; sonraki iş bitince güncellenir.
                if (IndexState.TryGetValue(job.Store, out var cur) && cur.State == "indeksleniyor")
                    IndexState[job.Store] = (error == null ? "hazir" : "hata", DateTime.UtcNow, error);
            }
        });
    }

    /// <summary>PDF yüklendikten sonra arka planda çağrılır: vektörleri hesaplayıp saklar.</summary>
    public static void Warm(string helpnestDbPath, long store, string root)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnestDbPath, DefaultTimeout = 30 }.ToString());
        db.Open();
        using (var p = db.CreateCommand()) { p.CommandText = "PRAGMA busy_timeout=10000;"; p.ExecuteNonQuery(); }
        Index(db, store, root, AnswerabilityModel.TryLoad(root, out _));
        SectionAnswerer.Warm(db, store, root);
    }

    /// <summary>
    /// Soruya belgeden cevap. Strict: olasılık ≥ katı eşik. Agreement: katı eşiğin altında ama ürün eşiğinin (veto) üstündeyse,
    /// yalnızca bağımsız ikinci arayıcının (GroundedAnswerer kavram eşleşmesi) seçtiği cümle hibrit ilk 3'teyse cevap.
    /// Her durumda cevaptaki sayılar kaynakta geçmeli (sadakat).
    /// </summary>
    public static KnowledgeAnswer Answer(HybridRetriever? index, AnswerabilityModel? ans, string question, Mode mode, string? secondOpinion = null, Func<KbSentence, double>? bias = null)
    {
        if (index == null) return new(false, "", 0, 0, [], "none", "mağaza belgesi yok", []);
        var top = index.Search(question, 3, bias);
        if (top.Count == 0) return new(false, "", 0, 0, [], "none", "aday cümle yok", []);
        bool full = index.UsesEmbedding;
        double p = ans?.Probability(AnswerabilityModel.Features(question, top, index), full) ?? 1;
        double strict = ans?.Threshold(full) ?? 0, veto = ans?.VetoThreshold(full) ?? 0;
        string text = top[0].Sentence.Text;
        string reason;
        bool answered;
        if (mode == Mode.Off || ans == null) { answered = true; reason = "cevaplanabilirlik kapalı"; }
        else if (p >= strict) { answered = true; reason = "olasılık katı eşiğin üstünde"; }
        // Loose: ikinci arayıcı (kavram eşleşmesi) aynı cümleyi bulduysa cevap. İkinci arayıcı hiçbir şey bulamadıysa
        // yalnızca katı eşik geçerlidir (yukarıda); düşük olasılıkla tek başına cevap verilmez (uydurma riski, smoke testinde görüldü).
        else if (mode == Mode.Loose && secondOpinion != null && top.Any(c => secondOpinion.Contains(c.Sentence.Text, StringComparison.Ordinal)))
        {
            text = top.First(c => secondOpinion.Contains(c.Sentence.Text, StringComparison.Ordinal)).Sentence.Text;
            answered = true;
            reason = "iki bağımsız arama aynı cümlede birleşti";
        }
        else if (mode == Mode.Agreement && p >= veto && secondOpinion != null)
        {
            var match = top.FirstOrDefault(c => secondOpinion.Contains(c.Sentence.Text, StringComparison.Ordinal));
            answered = match != null;
            if (match != null) text = match.Sentence.Text;
            reason = answered ? "iki bağımsız arama aynı cümlede birleşti" : "olasılık düşük ve aramalar uyuşmuyor";
        }
        else { answered = false; reason = p >= veto ? "olasılık katı eşiğin altında" : "olasılık ürün eşiğinin altında"; }
        if (!answered) return new(false, "", p, strict, top, mode.ToString(), reason, []);
        text = WithAmount(question, text, top);
        var wider = index.Search(question, 6, bias);
        text = WithCouponCodes(question, text, top, wider);
        if (!Faithfulness.Check(text, top.Concat(wider).Select(c => c.Sentence.Text), null, out var unsupported))
            return new(false, "", p, strict, top, mode.ToString(), "sadakat kontrolü: kaynakta olmayan sayı", unsupported);
        return new(true, text, p, strict, top, mode.ToString(), reason, []);
    }

    static readonly Regex AmountQuestion = new(@"\b(ne kadar|kac (tl|lira|para)|ucret\w*|bedel\w*)\b", RegexOptions.Compiled);
    static readonly Regex MoneyInText = new(@"\d+([.,]\d+)?\s?(tl|lira)\b", RegexOptions.Compiled);

    /// <summary>
    /// Tutar sorusu ("kargo ücreti ne kadar"): seçilen cümlede tutar yoksa, aynı bölümden tutar içeren aday cümle eklenir.
    /// Örnek: "250 TL ve üzeri siparişlerde kargo ücretsizdir." seçildiyse yanına "Standart kargo ücreti 49,90 TL'dir." gelir.
    /// Cümleler kaynağın kendisidir; sadakat kontrolü değişmez.
    /// </summary>
    public static string WithAmount(string question, string text, IReadOnlyList<KbCandidate> top)
    {
        string q = IntentRouter.Fold(question);
        if (!AmountQuestion.IsMatch(q) || Regex.IsMatch(q, @"\b(ucretsiz|bedava|uzeri|ustu)\b")) return text;
        var chosen = top.FirstOrDefault(c => c.Sentence.Text == text)?.Sentence;
        if (chosen == null) return text;
        // Tutarı olan cümle seçildiyse dokunulmaz; "ücretsiz" gibi koşul cümlesi seçildiyse ücret cümlesi tamamlar.
        bool hasFee = MoneyInText.IsMatch(IntentRouter.Fold(text)) && !Regex.IsMatch(IntentRouter.Fold(text), @"\b(ucretsiz|bedava|uzeri)\b");
        if (hasFee) return text;
        var fee = top.Select(c => c.Sentence).FirstOrDefault(s => s.Text != text && s.Section == chosen.Section && s.Url == chosen.Url
            && MoneyInText.IsMatch(IntentRouter.Fold(s.Text)) && !Regex.IsMatch(IntentRouter.Fold(s.Text), @"\b(ucretsiz|bedava|uzeri)\b"));
        return fee == null ? text : fee.Text + " " + text;
    }

    static readonly Regex CouponQuestion = new(@"\b(kupon\w*|kampanya\w*|indirim kod\w*|promosyon\w*)\b", RegexOptions.Compiled);
    static readonly Regex CouponCode = new(@"\b[A-ZÇĞİÖŞÜ]{3,}\d{1,3}\b", RegexOptions.Compiled);

    /// <summary>
    /// "Kupon var mı": seçilen cümle kupon kodu içermiyorsa (ör. yalnızca "kodu sepete yazın"), aynı bölümdeki kod içeren
    /// cümleler (en çok 2) başa eklenir. Cümleler kaynağın kendisidir; sadakat kontrolü değişmez.
    /// </summary>
    public static string WithCouponCodes(string question, string text, IReadOnlyList<KbCandidate> top, IReadOnlyList<KbCandidate> wider)
    {
        if (!CouponQuestion.IsMatch(IntentRouter.Fold(question)) || CouponCode.IsMatch(text)) return text;
        if (CouponCode.IsMatch(question)) return text;   // belirli kod soruluyor ("HOSGELDIN25 geçerli mi"): seçim zaten o koda göre
        var chosen = top.Concat(wider).FirstOrDefault(c => text.StartsWith(c.Sentence.Text, StringComparison.Ordinal) || text.EndsWith(c.Sentence.Text, StringComparison.Ordinal))?.Sentence;
        if (chosen == null) return text;
        var codes = wider.Select(c => c.Sentence).Where(x => x.Text != chosen.Text && x.Section == chosen.Section && x.Url == chosen.Url && CouponCode.IsMatch(x.Text))
            .Select(x => x.Text).Distinct().Take(2).ToList();
        return codes.Count == 0 ? text : string.Join(" ", codes) + " " + text;
    }

    public static Mode ModeFromEnv() => (Environment.GetEnvironmentVariable("HELPNEST_KB_MODE") ?? "loose").ToLowerInvariant() switch
    {
        // Varsayılan "loose": dev kümesinde uçtan uca en yüksek rota doğruluğu (ml/retrieval/MODEL_CARD.md).
        "strict" => Mode.Strict, "off" => Mode.Off, "agreement" => Mode.Agreement, _ => Mode.Loose,
    };
}
