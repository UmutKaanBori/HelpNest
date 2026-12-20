using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace HelpNestApp;

public sealed record PdfPageText(int PageNumber, string Text);

public sealed record PdfChunkDraft(
    int ChunkIndex,
    int PageNumber,
    string SectionKey,
    string SectionTitle,
    string ChunkText
);

public sealed record PdfDocumentSummary(
    long Id,
    string FileName,
    int PageCount,
    int CharCount,
    int ChunkCount,
    string UploadedAt
);

public sealed record ExtractedCommerceRules(
    int? ReturnDays,
    long? FreeShippingKurus,
    long? ShippingKurus,
    double? ConfidenceThreshold,
    bool? ReturnsEnabled
);

public sealed record PdfIndexResult(
    long DocumentId,
    string FileName,
    int PageCount,
    int TotalCharacters,
    int ChunkCount,
    ExtractedCommerceRules ExtractedRules
);

public sealed record KnowledgeChunkMatch(
    long ChunkId,
    int PageNumber,
    string SectionKey,
    string SectionTitle,
    string ChunkText,
    double Similarity,
    int GroundedMatches
);

public static class PdfKnowledgeService
{
    private static readonly (string Concept, string[] Triggers)[] GroundedConcepts =
    {
        ("concept:iade", new[] { "iade", "kusurlu", "hasarli", "curuk", "bozuk", "ezik", "geri odeme", "return", "refund", "damaged" }),
        ("concept:fatura", new[] { "fatura", "fis", "belge", "ibraz", "invoice", "receipt" }),
        ("concept:iptal", new[] { "iptal", "vazgec", "hazirlik", "hazirlaniyor", "cancel" }),
        ("concept:ucretsiz_kargo", new[] { "ucretsiz kargo", "kargo ucretsiz", "kargo bedava", "bedava kargo", "kargo muafiyet", "kargo ucreti muafiyet", "teslimat ucretsiz", "teslimat bedeli alinmaz", "teslimat ucreti alinmaz", "ucretsiz teslimat", "free above", "free shipping", "shipping is free" }),
        ("concept:kargo", new[] { "kargo", "teslimat ucreti", "kargo ucreti", "kargo bedeli", "gonderim ucreti", "kurye", "shipping", "delivery fee" }),
        ("concept:adres", new[] { "adres", "teslimat adresi", "mahalle", "sokak", "sehir", "address" }),
        ("concept:kampanya", new[] { "kampanya", "indirim", "kupon", "promosyon", "sadakat", "firsat", "discount", "promo" }),
        ("concept:cuzdan", new[] { "cuzdan", "bakiye", "hesabiniza", "bakiyenize", "wallet", "balance" }),
        ("concept:sure", new[] { "gun icinde", "is gunu", "saat icinde", "suresi", "kac gun", "within", "days" })
    };

    private static readonly string[] IncidentEscalationCues =
    {
        "kayboldu", "kayip", "teslim edildi gorunuyor", "gelmedi", "eksik cikti", "yanlis urun geldi",
        "iki kere cekil", "mukerrer", "fazla cekil", "bloke", "teknik ariza", "hata aliyorum",
        "sayfa donuyor", "firlatip", "sikayetciyim", "avukat", "hakem heyeti", "toptan", "kurumsal teklif",
        "vergi numarasi hatali", "alerjen", "sertifika raporu"
    };

    public static void EnsureSchema(SqliteConnection db) => SchemaOnce.Run(db, "PdfKnowledgeService", () =>
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS store_policy_documents (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                store_id INTEGER NOT NULL,
                file_name TEXT NOT NULL,
                page_count INTEGER NOT NULL,
                char_count INTEGER NOT NULL,
                chunk_count INTEGER NOT NULL,
                extracted_text TEXT NOT NULL,
                uploaded_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS store_policy_chunks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                store_id INTEGER NOT NULL,
                document_id INTEGER NOT NULL,
                chunk_index INTEGER NOT NULL,
                page_number INTEGER NOT NULL,
                section_key TEXT NOT NULL,
                section_title TEXT NOT NULL,
                chunk_text TEXT NOT NULL,
                vector_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_policy_chunks_store ON store_policy_chunks(store_id);
            CREATE INDEX IF NOT EXISTS idx_policy_docs_store ON store_policy_documents(store_id);
            """;
        cmd.ExecuteNonQuery();
    });

    public static List<PdfPageText> ExtractPages(byte[] pdfBytes)
    {
        if (pdfBytes == null || pdfBytes.Length == 0)
            throw new StoreError(400, "Politika PDF dosyası boş olamaz.");
        if (pdfBytes.Length > 10 * 1024 * 1024)
            throw new StoreError(400, "Politika PDF dosyası en fazla 10 MB olabilir.");

        var pages = new List<PdfPageText>();
        try
        {
            using var pdf = PdfDocument.Open(pdfBytes);
            if (pdf.NumberOfPages <= 0 || pdf.NumberOfPages > 100)
                throw new StoreError(400, "PDF belgesi 1 ile 100 sayfa arasında olmalıdır.");

            foreach (Page page in pdf.GetPages())
            {
                string raw = ExtractPageTextOrdered(page);
                string cleaned = CleanExtractedText(raw);
                if (!string.IsNullOrWhiteSpace(cleaned))
                {
                    pages.Add(new PdfPageText(page.Number, cleaned));
                }
            }
        }
        catch (StoreError)
        {
            throw;
        }
        catch
        {
            throw new StoreError(400, "PDF dosyası okunamadı. Lütfen şifresiz ve geçerli bir PDF belgesi yükleyin.");
        }

        int totalChars = pages.Sum(p => p.Text.Length);
        if (totalChars < 20)
            throw new StoreError(400, "PDF içinden yeterli metin çıkarılamadı (taranmış görsel tabanlı PDF yerine metin içeren PDF yükleyin).");
        if (totalChars > 250_000)
            throw new StoreError(400, "PDF metni çok uzun (en fazla 250.000 karakter).");

        return pages;
    }

    private static string ExtractPageTextOrdered(Page page)
    {
        var words = page.GetWords().ToList();
        if (words.Count == 0)
            return page.Text ?? "";

        // Group words into horizontal visual lines (PDF Y-axis grows bottom-to-top)
        var lines = new List<(double CenterY, List<Word> Words)>();
        foreach (var w in words)
        {
            double cy = (w.BoundingBox.Top + w.BoundingBox.Bottom) * 0.5;
            double tol = Math.Max(3.0, w.BoundingBox.Height * 0.45);
            int idx = lines.FindIndex(l => Math.Abs(l.CenterY - cy) <= tol);
            if (idx >= 0)
            {
                lines[idx].Words.Add(w);
            }
            else
            {
                lines.Add((cy, new List<Word> { w }));
            }
        }

        var orderedLines = lines
            .OrderByDescending(l => l.CenterY)
            .Select(l =>
            {
                var sortedWords = l.Words.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text);
                return (l.CenterY, Text: string.Join(" ", sortedWords));
            })
            .ToList();

        var sb = new StringBuilder();
        double? prevY = null;
        foreach (var line in orderedLines)
        {
            if (prevY.HasValue)
            {
                double gap = prevY.Value - line.CenterY;
                sb.Append(gap > 20.0 ? "\n\n" : "\n");
            }
            sb.Append(line.Text);
            prevY = line.CenterY;
        }
        return sb.ToString();
    }

    private static string CleanExtractedText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string norm = raw.Normalize(NormalizationForm.FormC)
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Replace('\u00A0', ' ');

        // Rejoin hyphenated line-wraps
        norm = Regex.Replace(norm, @"(\p{L})-\n(\p{L})", "$1$2");
        var lines = norm.Split('\n')
            .Select(l => Regex.Replace(l, @"[ \t]+", " ").Trim())
            .ToList();

        var sb = new StringBuilder();
        int blankRun = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrEmpty(line))
            {
                blankRun++;
                if (blankRun == 1 && sb.Length > 0) sb.Append('\n');
                continue;
            }
            blankRun = 0;
            if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
            sb.Append(line);
        }
        return sb.ToString().Trim();
    }

    public static List<PdfChunkDraft> ChunkPages(List<PdfPageText> pages)
    {
        const int MaxChunkChars = 460;
        var drafts = new List<PdfChunkDraft>();
        string activeHeading = "Mağaza Politikası";

        foreach (var page in pages)
        {
            var lines = page.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var segments = new List<(string Heading, string TopicKey, string TopicTitle, string Sentence)>();

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                if (LooksLikeHeading(line))
                {
                    activeHeading = CleanHeading(line);
                    continue;
                }

                foreach (var sentence in SplitSentences(line))
                {
                    string cleanSentence = sentence.Trim();
                    if (cleanSentence.Length < 4) continue;
                    var (topicKey, topicTitle) = ClassifyTopic(cleanSentence, activeHeading);
                    string effectiveTitle = activeHeading != "Mağaza Politikası" && activeHeading.Length >= 3
                        ? activeHeading
                        : topicTitle;
                    segments.Add((effectiveTitle, topicKey, topicTitle, cleanSentence));
                }
            }

            int i = 0;
            while (i < segments.Count)
            {
                string groupKey = segments[i].TopicKey;
                string groupTitle = segments[i].Heading;
                var bucket = new List<string>();
                int charLen = 0;
                int startIdx = i;

                while (i < segments.Count)
                {
                    var seg = segments[i];
                    bool sameTopic = seg.TopicKey == groupKey || (bucket.Count > 0 && seg.TopicKey == "genel" && charLen < 200);
                    if (!sameTopic && bucket.Count > 0) break;
                    if (bucket.Count > 0 && charLen + 1 + seg.Sentence.Length > MaxChunkChars) break;

                    bucket.Add(seg.Sentence);
                    charLen += seg.Sentence.Length + 1;
                    i++;
                }

                string chunkBody = string.Join(" ", bucket).Trim();
                if (chunkBody.Length >= 8)
                {
                    drafts.Add(new PdfChunkDraft(
                        ChunkIndex: drafts.Count,
                        PageNumber: page.PageNumber,
                        SectionKey: groupKey,
                        SectionTitle: groupTitle,
                        ChunkText: chunkBody
                    ));
                }

                // 1-sentence overlap when a single long section was split due to MaxChunkChars
                if (i < segments.Count && segments[i].TopicKey == groupKey && bucket.Count >= 3 && i - 1 > startIdx)
                {
                    i = i - 1;
                }
            }
        }

        if (drafts.Count == 0 && pages.Count > 0)
        {
            string fallback = string.Join(" ", pages.Select(p => p.Text)).Trim();
            var (key, title) = ClassifyTopic(fallback, "Mağaza Politikası");
            drafts.Add(new PdfChunkDraft(0, pages[0].PageNumber, key, title, fallback[..Math.Min(fallback.Length, 900)]));
        }

        return drafts;
    }

    private static bool LooksLikeHeading(string line)
    {
        if (line.Length < 3 || line.Length > 78) return false;
        if (line.EndsWith('.') || line.EndsWith('?') || line.EndsWith('!')) return false;

        if (line.EndsWith(':'))
        {
            int words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (words <= 8) return true;
        }

        if (Regex.IsMatch(line, @"^(\d+[\.\)\-]|Madde\s*\d+|BÖLÜM\s*\d+|BOLUM\s*\d+)\s+\p{L}", RegexOptions.IgnoreCase))
        {
            int words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (words <= 9 && !Regex.IsMatch(line, @"\d+\s*(TL|gün|gun|saat|%|adet)", RegexOptions.IgnoreCase))
                return true;
        }

        string ascii = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(line));
        string[] headingEndings = { "politikasi", "kurallari", "kosullari", "sartlari", "muafiyeti", "islemleri", "hakkinda", "policy", "rules" };
        if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 6 && headingEndings.Any(h => ascii.EndsWith(h)))
            return true;

        return false;
    }

    private static string CleanHeading(string line)
    {
        string cleaned = Regex.Replace(line.Trim().TrimEnd(':'), @"^(\d+[\.\)\-]\s*|[•\-\*]\s*)", "").Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Mağaza Politikası" : cleaned;
    }

    private static IEnumerable<string> SplitSentences(string line)
    {
        // Avoid splitting inside decimal numbers like 49.90 TL or numbered prefixes like "1. İade..."
        string protectedLine = Regex.Replace(line, @"^(\d+)\.\s+", "$1) ");
        var parts = Regex.Split(protectedLine, @"(?<=[\.\!\?])\s+(?=[\p{Lu}\d•\-])");
        foreach (var p in parts)
        {
            if (!string.IsNullOrWhiteSpace(p))
                yield return p.Trim();
        }
    }

    public static (string Key, string Title) ClassifyTopic(string text, string headingHint = "")
    {
        string combined = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(text));
        string head = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(headingHint));

        int Score(params string[] terms)
        {
            int s = 0;
            foreach (var t in terms)
            {
                if (combined.Contains(t)) s += 3;
                else if (head.Contains(t)) s += 1;
            }
            return s;
        }

        var candidates = new (string Key, string Title, int Score)[]
        {
            ("iade", "İade Politikası", Score("iade", "curuk", "hasarli", "kusurlu", "bozuk", "ezik", "fatura", "return", "refund", "fourteen days")),
            ("kargo_muafiyeti", "Kargo ve Ücretsiz Kargo Politikası", Score("kargo", "ucretsiz", "bedava", "muafiyet", "teslimat ucreti", "shipping", "free above", "delivery fee")),
            ("iptal", "Sipariş İptal Politikası", Score("iptal", "hazirlan", "hazirlik", "vazgec", "cancel")),
            ("adres_degisikligi", "Teslimat ve Adres Değişikliği", Score("adres", "mahalle", "sokak", "teslimat adresi", "address")),
            ("kampanyalar", "Kampanya ve İndirim Kuralları", Score("kampanya", "indirim", "kupon", "promosyon", "sadakat", "discount"))
        };

        var best = candidates.OrderByDescending(c => c.Score).First();
        if (best.Score > 0) return (best.Key, best.Title);
        return ("genel", "Genel İşleyiş Kuralları");
    }

    public static List<string> ExtractGroundedFeatures(string text)
    {
        var feats = PolicyMlEngine.ExtractFeatures(text);
        string ascii = " " + PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(text)) + " ";

        foreach (var (concept, triggers) in GroundedConcepts)
        {
            if (triggers.Any(t => ascii.Contains(t)))
            {
                feats.Add(concept);
                feats.Add(concept); // Emphasize grounded domain concept match
            }
        }
        return feats;
    }

    public static ExtractedCommerceRules ExtractNumericCommercePolicy(string fullText)
    {
        string norm = fullText.Normalize(NormalizationForm.FormC);
        string ascii = PolicyMlEngine.FoldTurkishAscii(norm.ToLowerInvariant());

        int? returnDays = null;
        long? freeShippingKurus = null;
        long? shippingKurus = null;
        double? threshold = null;
        bool? returnsEnabled = null;

        // 1. Return window days (Turkish & English)
        var trDays = Regex.Match(ascii, @"(\d{1,3})\s*(?:is\s*)?gun(?:u|de|luk|e)?\s*(?:icinde|icerisinde|suresince|kadar)?[^\.\n]{0,55}iade|iade[^\.\n]{0,45}?(\d{1,3})\s*(?:is\s*)?gun");
        if (trDays.Success)
        {
            string val = !string.IsNullOrEmpty(trDays.Groups[1].Value) ? trDays.Groups[1].Value : trDays.Groups[2].Value;
            if (int.TryParse(val, out int d) && d is >= 0 and <= 365) returnDays = d;
        }
        else
        {
            var enDays = Regex.Match(ascii, @"within\s+(\d{1,3}|fourteen|seven|thirty|ten|fifteen)\s+days");
            if (enDays.Success)
            {
                returnDays = enDays.Groups[1].Value switch
                {
                    "seven" => 7,
                    "ten" => 10,
                    "fourteen" => 14,
                    "fifteen" => 15,
                    "thirty" => 30,
                    var s when int.TryParse(s, out int d) && d is >= 0 and <= 365 => d,
                    _ => null
                };
            }
        }

        if (Regex.IsMatch(ascii, @"iade\s+kabul\s+edilmemektedir|iade\s+yoktur"))
            returnsEnabled = false;

        // 2. Free shipping limit (e.g. "500 TL ve üzeri ... ücretsiz", "ücretsiz kargo limiti 750 TL", "free above 500 TL")
        var freePatterns = new[]
        {
            @"(\d{2,6}(?:[.,]\d{1,2})?)\s*(?:tl|lira)\s*(?:ve\s*)?(?:uzeri|ustu|uzerindeki|ustundeki)[^\.\n]{0,70}(?:ucretsiz|bedava|muaf|alinmaz)",
            @"(?:ucretsiz\s+kargo|kargo\s+muafiyeti)\s*(?:limiti|alt\s*limiti|siniri|tutari)?[^\.\n\d]{0,25}(\d{2,6}(?:[.,]\d{1,2})?)\s*(?:tl|lira)",
            @"free\s+(?:shipping\s+)?above\s+(\d{2,6}(?:[.,]\d{1,2})?)\s*(?:tl|lira)?"
        };
        foreach (var pat in freePatterns)
        {
            var m = Regex.Match(ascii, pat);
            if (m.Success && TryParseTlToKurus(m.Groups[1].Value, out long kurus) && kurus is >= 1000 and <= 100_000_000)
            {
                freeShippingKurus = kurus;
                break;
            }
        }

        // 3. Standard shipping fee (e.g. "kargo ücreti 49,90 TL", "standart teslimat 59.90 TL", "(500 TL altı 49,90 TL)")
        var shipPatterns = new[]
        {
            @"(?:kargo|teslimat|gonderim)\s*(?:ve\s*kargo\s*)?(?:ucreti|bedeli)\s*(?:standart\s*)?(\d{1,4}(?:[.,]\d{1,2})?)\s*(?:tl|lira)",
            @"alti\s+(\d{1,4}(?:[.,]\d{1,2})?)\s*(?:tl|lira)"
        };
        foreach (var pat in shipPatterns)
        {
            var m = Regex.Match(ascii, pat);
            if (m.Success && TryParseTlToKurus(m.Groups[1].Value, out long kurus) && kurus is >= 0 and <= 1_000_000)
            {
                if (freeShippingKurus == null || kurus < freeShippingKurus.Value)
                {
                    shippingKurus = kurus;
                    break;
                }
            }
        }

        // 4. Confidence threshold if specified (e.g. "%80 güven", "%85 eşik")
        var confMatch = Regex.Match(ascii, @"%\s*(\d{2,3})\s*(?:ve\s*uzeri\s*)?(?:guven|esik)");
        if (confMatch.Success && int.TryParse(confMatch.Groups[1].Value, out int pct) && pct is >= 50 and <= 100)
        {
            threshold = Math.Round(pct / 100.0, 2);
        }

        return new ExtractedCommerceRules(returnDays, freeShippingKurus, shippingKurus, threshold, returnsEnabled);
    }

    private static bool TryParseTlToKurus(string raw, out long kurus)
    {
        kurus = 0;
        string normalized = raw.Trim();
        // Handle Turkish thousand separator vs decimal comma (e.g., "1.000" vs "49,90" vs "49.90")
        if (normalized.Contains(',') && normalized.Contains('.'))
            normalized = normalized.Replace(".", "").Replace(',', '.');
        else if (normalized.Contains(','))
            normalized = normalized.Replace(',', '.');
        else if (Regex.IsMatch(normalized, @"^\d{1,3}\.\d{3}$"))
            normalized = normalized.Replace(".", "");

        if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal tl))
            return false;
        kurus = (long)Math.Round(tl * 100m);
        return true;
    }

    public static PdfIndexResult IndexPdfForStore(
        SqliteConnection db,
        long storeId,
        string fileName,
        byte[] pdfBytes,
        string nowStr,
        bool replaceExistingStoreKnowledge = false)
    {
        EnsureSchema(db);
        var pages = ExtractPages(pdfBytes);
        string fullText = string.Join("\n\n", pages.Select(p => p.Text));
        var drafts = ChunkPages(pages);
        var rules = ExtractNumericCommercePolicy(fullText);
        string safeFileName = string.IsNullOrWhiteSpace(fileName) ? "magaza_politikasi.pdf" : Path.GetFileName(fileName);

        if (replaceExistingStoreKnowledge)
        {
            using var clearCmd = db.CreateCommand();
            clearCmd.CommandText = """
                DELETE FROM store_policy_chunks WHERE store_id = $s;
                DELETE FROM store_policy_documents WHERE store_id = $s;
                DELETE FROM store_policies WHERE store_id = $s;
                """;
            clearCmd.Parameters.AddWithValue("$s", storeId);
            clearCmd.ExecuteNonQuery();
        }

        long docId;
        using (var docCmd = db.CreateCommand())
        {
            docCmd.CommandText = """
                INSERT INTO store_policy_documents (store_id, file_name, page_count, char_count, chunk_count, extracted_text, uploaded_at)
                VALUES ($s, $f, $pc, $cc, $ck, $txt, $u);
                SELECT last_insert_rowid();
                """;
            docCmd.Parameters.AddWithValue("$s", storeId);
            docCmd.Parameters.AddWithValue("$f", safeFileName);
            docCmd.Parameters.AddWithValue("$pc", pages.Count);
            docCmd.Parameters.AddWithValue("$cc", fullText.Length);
            docCmd.Parameters.AddWithValue("$ck", drafts.Count);
            docCmd.Parameters.AddWithValue("$txt", fullText);
            docCmd.Parameters.AddWithValue("$u", nowStr);
            docId = Convert.ToInt64(docCmd.ExecuteScalar());
        }

        // Insert raw chunks first, then recompute TF-IDF normalized vectors across all chunks of this store
        foreach (var draft in drafts)
        {
            using var cCmd = db.CreateCommand();
            cCmd.CommandText = """
                INSERT INTO store_policy_chunks
                (store_id, document_id, chunk_index, page_number, section_key, section_title, chunk_text, vector_json, created_at)
                VALUES ($s, $d, $idx, $pg, $sk, $st, $txt, '{}', $cr)
                """;
            cCmd.Parameters.AddWithValue("$s", storeId);
            cCmd.Parameters.AddWithValue("$d", docId);
            cCmd.Parameters.AddWithValue("$idx", draft.ChunkIndex);
            cCmd.Parameters.AddWithValue("$pg", draft.PageNumber);
            cCmd.Parameters.AddWithValue("$sk", draft.SectionKey);
            cCmd.Parameters.AddWithValue("$st", draft.SectionTitle);
            cCmd.Parameters.AddWithValue("$txt", draft.ChunkText);
            cCmd.Parameters.AddWithValue("$cr", nowStr);
            cCmd.ExecuteNonQuery();
        }

        RebuildStoreChunkVectors(db, storeId);
        SyncStructuredPoliciesFromChunks(db, storeId, drafts, nowStr);

        return new PdfIndexResult(
            DocumentId: docId,
            FileName: safeFileName,
            PageCount: pages.Count,
            TotalCharacters: fullText.Length,
            ChunkCount: drafts.Count,
            ExtractedRules: rules
        );
    }

    public static void RebuildStoreChunkVectors(SqliteConnection db, long storeId)
    {
        EnsureSchema(db);
        var rows = new List<(long Id, string Title, string Text)>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT id, section_title, chunk_text FROM store_policy_chunks WHERE store_id = $s ORDER BY id";
            cmd.Parameters.AddWithValue("$s", storeId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                rows.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
            }
        }
        if (rows.Count == 0) return;

        var docTermCounts = new List<(long Id, Dictionary<string, int> Counts)>();
        var df = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var feats = ExtractGroundedFeatures($"{row.Title} {row.Text}");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var f in feats)
                counts[f] = counts.TryGetValue(f, out int c) ? c + 1 : 1;

            foreach (var term in counts.Keys)
                df[term] = df.TryGetValue(term, out int d) ? d + 1 : 1;

            docTermCounts.Add((row.Id, counts));
        }

        int N = rows.Count;
        foreach (var (chunkId, counts) in docTermCounts)
        {
            var weighted = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (term, cnt) in counts)
            {
                double idf = 1.0 + Math.Log((1.0 + N) / (1.0 + df[term]));
                double boost = term.StartsWith("concept:") ? 2.2
                    : term.StartsWith("w:") || term.StartsWith("a:") ? 1.55
                    : term.StartsWith("p4:") || term.StartsWith("p5:") || term.StartsWith("ap4:") ? 1.35
                    : term.StartsWith("bg:") ? 1.45
                    : 0.45; // c3 trigrams
                weighted[term] = (1.0 + Math.Log(cnt)) * idf * boost;
            }

            // Keep top 220 features per chunk and L2-normalize
            var pruned = weighted
                .OrderByDescending(kv => kv.Value)
                .Take(220)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

            double norm = Math.Sqrt(pruned.Values.Sum(v => v * v));
            if (norm > 0)
            {
                foreach (var k in pruned.Keys.ToList())
                    pruned[k] = Math.Round(pruned[k] / norm, 5);
            }

            using var up = db.CreateCommand();
            up.CommandText = "UPDATE store_policy_chunks SET vector_json = $v WHERE id = $id";
            up.Parameters.AddWithValue("$v", JsonSerializer.Serialize(pruned));
            up.Parameters.AddWithValue("$id", chunkId);
            up.ExecuteNonQuery();
        }
    }

    private static void SyncStructuredPoliciesFromChunks(
        SqliteConnection db,
        long storeId,
        List<PdfChunkDraft> drafts,
        string nowStr)
    {
        // Aggregate chunks by section key so the dashboard policy cards and Softmax classifier reflect the PDF
        var grouped = drafts
            .GroupBy(d => d.SectionKey)
            .Select(g =>
            {
                string key = g.Key == "genel" ? $"pdf_genel_{storeId}" : g.Key;
                string title = g.Select(x => x.SectionTitle).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? "Mağaza Politikası";
                var distinctTexts = new List<string>();
                foreach (var chunk in g)
                {
                    if (!distinctTexts.Contains(chunk.ChunkText))
                        distinctTexts.Add(chunk.ChunkText);
                }
                string merged = string.Join("\n", distinctTexts);
                if (merged.Length > 2400) merged = merged[..2400];
                return (Key: key, Title: title, Text: merged);
            });

        foreach (var item in grouped)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO store_policies (store_id, policy_key, title, policy_text, updated_at)
                VALUES ($s, $k, $t, $p, $u)
                ON CONFLICT(store_id, policy_key)
                DO UPDATE SET title = excluded.title, policy_text = excluded.policy_text, updated_at = excluded.updated_at
                """;
            cmd.Parameters.AddWithValue("$s", storeId);
            cmd.Parameters.AddWithValue("$k", item.Key);
            cmd.Parameters.AddWithValue("$t", item.Title);
            cmd.Parameters.AddWithValue("$p", item.Text);
            cmd.Parameters.AddWithValue("$u", nowStr);
            cmd.ExecuteNonQuery();
        }
    }

    public static List<PdfDocumentSummary> ListStoreDocuments(SqliteConnection db, long storeId)
    {
        EnsureSchema(db);
        var list = new List<PdfDocumentSummary>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT id, file_name, page_count, char_count, chunk_count, uploaded_at
            FROM store_policy_documents
            WHERE store_id = $s
            ORDER BY id DESC
            """;
        cmd.Parameters.AddWithValue("$s", storeId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PdfDocumentSummary(
                r.GetInt64(0),
                r.GetString(1),
                r.GetInt32(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.GetString(5)
            ));
        }
        return list;
    }

    public static int CountStoreChunks(SqliteConnection db, long storeId)
    {
        EnsureSchema(db);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM store_policy_chunks WHERE store_id = $s";
        cmd.Parameters.AddWithValue("$s", storeId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public static List<KnowledgeChunkMatch> SearchChunks(SqliteConnection db, long storeId, string query, int topK = 3)
    {
        EnsureSchema(db);
        var queryFeats = ExtractGroundedFeatures(query);
        if (queryFeats.Count == 0) return new List<KnowledgeChunkMatch>();

        var qCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in queryFeats)
            qCounts[f] = qCounts.TryGetValue(f, out int c) ? c + 1 : 1;

        var qVec = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (term, cnt) in qCounts)
        {
            double boost = term.StartsWith("concept:") ? 2.2
                : term.StartsWith("w:") || term.StartsWith("a:") ? 1.55
                : term.StartsWith("p4:") || term.StartsWith("p5:") || term.StartsWith("ap4:") ? 1.35
                : term.StartsWith("bg:") ? 1.45
                : 0.45;
            qVec[term] = (1.0 + Math.Log(cnt)) * boost;
        }
        double qNorm = Math.Sqrt(qVec.Values.Sum(v => v * v));
        if (qNorm <= 0) return new List<KnowledgeChunkMatch>();
        foreach (var k in qVec.Keys.ToList()) qVec[k] /= qNorm;

        var matches = new List<KnowledgeChunkMatch>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT id, page_number, section_key, section_title, chunk_text, vector_json
            FROM store_policy_chunks
            WHERE store_id = $s
            ORDER BY id
            """;
        cmd.Parameters.AddWithValue("$s", storeId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            long id = r.GetInt64(0);
            int page = r.GetInt32(1);
            string sKey = r.GetString(2);
            string sTitle = r.GetString(3);
            string cText = r.GetString(4);
            string vJson = r.GetString(5);

            var chunkVec = JsonSerializer.Deserialize<Dictionary<string, double>>(vJson);
            if (chunkVec == null || chunkVec.Count == 0) continue;

            double dot = 0.0;
            int grounded = 0;
            foreach (var (term, qVal) in qVec)
            {
                if (chunkVec.TryGetValue(term, out double cVal))
                {
                    dot += qVal * cVal;
                    if (!term.StartsWith("c3:"))
                        grounded++;
                }
            }

            if (dot > 0.05 && grounded > 0)
            {
                matches.Add(new KnowledgeChunkMatch(id, page, sKey, sTitle, cText, dot, grounded));
            }
        }

        return matches
            .OrderByDescending(m => m.Similarity)
            .Take(topK)
            .ToList();
    }

    public static bool ContainsIncidentEscalationCue(string message)
    {
        string ascii = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(message));
        return IncidentEscalationCues.Any(c => ascii.Contains(c));
    }

    public static PolicyPrediction AnswerFromStoreKnowledge(
        SqliteConnection db,
        long storeId,
        string storeName,
        TrainedStoreModel? trainedModel,
        string userMessage)
    {
        string norm = PolicyMlEngine.NormalizeTurkish(userMessage);
        string ascii = PolicyMlEngine.FoldTurkishAscii(norm);
        var words = ascii.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // 1. Polite greetings: greet using ONLY the store's actual loaded policy topics
        string[] greetings = { "merhaba", "selam", "selamlar", "iyi gunler", "gunaydin", "iyi aksamlar", "hey" };
        if (words.Length <= 3 && greetings.Any(g => ascii == g || words.Contains(g)))
        {
            var topics = new List<string>();
            using (var tCmd = db.CreateCommand())
            {
                tCmd.CommandText = "SELECT DISTINCT title FROM store_policies WHERE store_id = $s LIMIT 6";
                tCmd.Parameters.AddWithValue("$s", storeId);
                using var r = tCmd.ExecuteReader();
                while (r.Read()) topics.Add(r.GetString(0));
            }
            string topicInfo = topics.Count > 0
                ? $"Mağazamızın yüklenen politika bilgi tabanındaki ({string.Join(", ", topics)}) konularında sorularınızı yanıtlayabilirim."
                : "Mağazamızın politika ve sipariş işlemleri konusunda sorunuzu yazabilirsiniz.";
            return new PolicyPrediction(
                Escalate: false,
                Reason: "Selamlama",
                CategoryTitle: "Karşılama Asistanı",
                Answer: $"Merhaba! {storeName} yapay zeka destek asistanıyım. {topicInfo}",
                Confidence: 0.99
            );
        }

        // 2. Customer reports a real incident/dispute that static policies cannot resolve (lost package, double charge, etc.)
        if (ContainsIncidentEscalationCue(userMessage))
        {
            return new PolicyPrediction(
                Escalate: true,
                Reason: "Müşteri özel inceleme gerektiren bir teslimat/ödeme/operasyon sorunu bildirdi.",
                CategoryTitle: "Otomatik Temsilci Aktarımı",
                Answer: "",
                Confidence: 0.20
            );
        }

        // 3. Bare manual request for a live agent without a policy question: explain automatic handoff rule
        string[] manualTriggers = { "temsilci", "musteri hizmetleri", "canli destek", "insanla", "gercek kisi", "operator" };
        if (words.Length <= 5 && manualTriggers.Any(t => ascii.Contains(t)))
        {
            return new PolicyPrediction(
                Escalate: false,
                Reason: "Otomatik aktarım bilgilendirmesi",
                CategoryTitle: "Destek Yönlendirme Kuralı",
                Answer: "Canlı müşteri temsilcisine manuel bağlanma seçeneği bulunmamaktadır. Lütfen yaşadığınız sorunu veya sorunuzu yazın; mağaza politikalarımız veya işlem araçlarımızla çözülemeyen durumlarda görüşmeniz tüm bağlamıyla otomatik olarak canlı müşteri temsilcimize aktarılır.",
                Confidence: 0.95
            );
        }

        // 4. Query the store's PDF Vector Store (store_policy_chunks)
        var chunkMatches = SearchChunks(db, storeId, userMessage, topK: 3);
        int totalChunks = CountStoreChunks(db, storeId);

        // Also run the store's trained Policy/FAQ classifier
        var mlPred = PolicyMlEngine.Predict(trainedModel, userMessage);

        // If an exact store FAQ matched with high confidence, prefer the store's explicit FAQ answer
        if (!mlPred.Escalate && mlPred.CategoryTitle.StartsWith("SSS:") && mlPred.Confidence >= 0.62)
        {
            return mlPred;
        }

        if (totalChunks > 0)
        {
            if (chunkMatches.Count == 0)
            {
                return new PolicyPrediction(
                    Escalate: true,
                    Reason: "Soru mağazanın PDF politika bilgi tabanında yer almıyor.",
                    CategoryTitle: "Temsilci Aktarımı",
                    Answer: "",
                    Confidence: 0.12
                );
            }

            var top = chunkMatches[0];
            double mlBoost = (!mlPred.Escalate && mlPred.Confidence >= 0.48) ? 0.12 * mlPred.Confidence : 0.0;
            double calibrated = Math.Min(0.99, top.Similarity * 1.38 + mlBoost);

            if (top.Similarity < 0.20 || top.GroundedMatches < 1 || calibrated < 0.36)
            {
                return new PolicyPrediction(
                    Escalate: true,
                    Reason: $"PDF bilgi tabanı eşleşme güveni yetersiz kaldı (%{Math.Round(calibrated * 100)}).",
                    CategoryTitle: top.SectionTitle,
                    Answer: "",
                    Confidence: Math.Round(calibrated, 3)
                );
            }

            string answer = top.ChunkText;
            if (chunkMatches.Count > 1)
            {
                var second = chunkMatches[1];
                if (second.SectionKey == top.SectionKey
                    && second.Similarity >= top.Similarity * 0.78
                    && !answer.Contains(second.ChunkText, StringComparison.Ordinal)
                    && answer.Length + second.ChunkText.Length <= 720)
                {
                    answer = $"{answer}\n{second.ChunkText}";
                }
            }

            return new PolicyPrediction(
                Escalate: false,
                Reason: "Mağaza PDF bilgi tabanından yanıtlandı.",
                CategoryTitle: $"{top.SectionTitle} (Sayfa {top.PageNumber})",
                Answer: answer,
                Confidence: Math.Round(calibrated, 3)
            );
        }

        // 5. Fallback if store has no PDF chunks yet (e.g. only manually entered policies/FAQs or empty store)
        return mlPred;
    }

    public static byte[] BuildSamplePolicyPdf(string storeName = "Örnek Mağaza")
    {
        var builder = new PdfDocumentBuilder();
        PdfDocumentBuilder.AddedFont font;
        bool supportsTurkish = false;

        string[] candidateFonts =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "calibri.ttf")
        };

        string? ttfPath = candidateFonts.FirstOrDefault(File.Exists);
        if (ttfPath != null)
        {
            try
            {
                font = builder.AddTrueTypeFont(File.ReadAllBytes(ttfPath));
                supportsTurkish = true;
            }
            catch
            {
                font = builder.AddStandard14Font(Standard14Font.Helvetica);
            }
        }
        else
        {
            font = builder.AddStandard14Font(Standard14Font.Helvetica);
        }

        string Txt(string s) => supportsTurkish ? s : PolicyMlEngine.FoldTurkishAscii(s)
            .Replace('İ', 'I').Replace('Ğ', 'G').Replace('Ü', 'U').Replace('Ş', 'S').Replace('Ö', 'O').Replace('Ç', 'C');

        var page = builder.AddPage(PageSize.A4);
        double y = 790;
        void WriteLine(string line, int size = 11, double gap = 18)
        {
            page.AddText(Txt(line), size, new PdfPoint(44, y), font);
            y -= gap;
        }

        WriteLine($"{storeName.ToUpper(new System.Globalization.CultureInfo("tr-TR"))} - MÜŞTERİ HİZMETLERİ VE SATIŞ POLİTİKASI", 14, 26);
        WriteLine("Yürürlük: 14.12.2026 | Sürüm: 1.0 | Kapsam: yaş sebze ve meyve satışları", 10, 27);

        WriteLine("1. Ürün kalitesi ve iade bildirimi", 12, 19);
        WriteLine("Teslimden itibaren 48 saat (2 gün) içinde fotoğraflı kalite iade talebi oluşturulabilir.");
        WriteLine("Çürük, ezik, hasarlı veya yanlış teslim edilen her ürün türü ayrı seçilir ve");
        WriteLine("her tür için o ürünü gösteren ayrı, net bir görsel ve açıklama eklenir.");
        WriteLine("Farklı ürünün fotoğrafı ilgili kalemin iadesi için kabul edilmez.");
        WriteLine("Belirsiz görseller ve uyuşmazlıklar müşteri temsilcisi tarafından incelenir.", 11, 24);

        WriteLine("2. Değerlendirme ve geri ödeme", 12, 19);
        WriteLine("Sipariş sahipliği, ödeme kaydı, başvuru süresi ve ürün-görsel eşleşmesi doğrulanır.");
        WriteLine("Koşulları sağlayan açık hasar talepleri otomatik onaylanabilir; diğerleri incelenir.");
        WriteLine("Bir üründen tek parça bile çürük veya ezik çıkarsa o ürünün siparişteki tamamının");
        WriteLine("bedeli iade edilir; gram hesabı yapılmaz, siparişteki diğer ürünler iade edilmez.");
        WriteLine("Demo mağazada ödeme müşteri bakiyesinden yapıldığından onaylı tutar aynı");
        WriteLine("bakiyeye aktarılır. Aynı kalem için mükerrer iade yapılmaz.", 11, 24);

        WriteLine("3. Kargo ve ücretsiz teslimat", 12, 19);
        WriteLine("Standart kargo ücreti 49,90 TL'dir.");
        WriteLine("250 TL ve üzeri siparişlerde kargo ücretsizdir; bu tutarın altında");
        WriteLine("standart kargo bedeli sipariş toplamına eklenir.", 11, 24);

        WriteLine("4. İptal ve adres değişikliği", 12, 19);
        WriteLine("Hazırlık aşamasındaki sipariş müşteri onayıyla iptal edilebilir; kalan ödeme");
        WriteLine("bakiyeye aktarılır. Teslim edilmiş sipariş otomatik iptal edilemez.");
        WriteLine("Teslimat adresi yalnızca hazırlık aşamasındaki sipariş için güncellenebilir.", 11, 24);

        WriteLine("5. Yasal haklar ve destek", 12, 19);
        WriteLine("Bu 48 saatlik hızlı kalite bildirim süresi, ayıplı mala ilişkin kanuni");
        WriteLine("başvuru ve seçimlik hakları sınırlandırmaz. Çabuk bozulan mallarda");
        WriteLine("mesafeli satış cayma hakkı istisnaları ayrıca değerlendirilir.");
        WriteLine("Çözülemeyen taleplerde müşteri onayıyla temsilciye aktarım yapılır.");

        return builder.Build();
    }
}
