using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>
/// Politika sorusuna cevap: GroundedAnswerer (kavram eşleşmesi) + bilgi bankası (hibrit arama, cevaplanabilirlik) + sadakat kontrolü.
/// Bilgi kaynağı PDF parçaları ve Prompt 05'ten beri site sayfası parçalarıdır. Ek kurallar (Prompt 05):
/// PDF ile site çelişiyorsa cevap verilmez (temsilciye aktarım), talimat gibi görünen sayfa cümlesi cevap olamaz,
/// kaynak bağlantısı yalnızca mağazanın kendi alan adına verilir.
/// </summary>
public static class PolicyAnswerer
{
    /// <param name="Strong">Soru bir sayfa bölümüyle ya da sahibin eklediği soruyla açıkça örtüştü; sohbet bu cevabı ürün ve sipariş aramasından önce kullanabilir.</param>
    public sealed record Result(GroundedReply? Reply, KnowledgeAnswer? Kb, IReadOnlyList<SiteConflict> Conflicts, bool Strong = false);

    public static GroundedReply Escalation(string text, string reason) => new(text, [], [], Escalate: true, EscalationReason: reason, Kind: "policy_question");

    public static Result Answer(StoreDb db, SqliteConnection hn, long store, long uid, string message, string root, AnswerabilityModel? ans,
        KnowledgeService.Mode mode, IEnumerable<string> computedFacts, bool unknownTermGuard = true, bool sections = true)   // kapalıyken site testinde cevapsızda uydurmama %100 → %80 (ml/site/RAPOR.md); birleştirmede yeniden açıldı
    {
        // Mağaza sahibinin kendi yazdığı soru–cevap her şeyden önce gelir ("Asistanı eğit" ekranı).
        if (SectionAnswerer.MatchFaq(hn, store, message, root) is { } faq)
            return new(new GroundedReply(faq.Answer, [new AnswerSource("Sık sorulan soru: " + faq.Question, 0, faq.Answer)], ["Siparişlerim"], Kind: "faq"),
                new(true, faq.Answer, faq.Score, 0, [], mode.ToString(), "mağaza sahibinin eklediği soru", []), [], Strong: true);
        // Prompt 05: site öğrenen mağazada ürün fiyatı/stok/indirim sorusu bilgi bankasından cevaplanmaz (canlı katalog/API yolu).
        // İstisna: mağazanın kendi kural tutarı ("alt limit kaç TL" → en az sipariş tutarı) ve kupon koşulu ürün fiyatı değildir.
        bool learned = sections && SiteKnowledge.HasContent(db, store);
        double coverage = 1;
        var section = learned ? SectionAnswerer.Find(hn, store, message, root, out coverage) : null;
        if (SiteKnowledge.HasContent(db, store) && SiteKnowledge.IsPriceQuestion(message) && section is not ({ Strong: true, HasAmount: true } or { StoreRule: true }))
            return new(Escalation("Ürün fiyatı, stok ve indirim bilgisini sayfa metninden vermiyorum; güncel bilgi ürün sayfasında ya da temsilcimizde.",
                "Fiyat/stok sorusu: sayfa metninden cevaplanmaz"), null, []);
        if (section is { } hit)
        {
            var found = new GroundedReply(hit.Text, hit.Sentences.Select(s => new AnswerSource(s.Section, s.Page, s.Text, s.Url)).ToList(), ["Siparişlerim"], Kind: "policy_question");
            return new(Guard(db, store, found, []), new(true, hit.Text, Math.Min(0.99, hit.Score), 0, hit.Sentences.Select((s, i) => new KbCandidate(s, 0, 0, hit.Score, i + 1)).ToList(),
                mode.ToString(), "sayfa bölümü soruyla örtüşüyor", []), SiteKnowledge.Conflicts(db, store), hit.Strong);
        }
        var grounded = GroundedAnswerer.AnswerPolicy(db, store, uid, message);
        var index = KnowledgeService.Index(hn, store, root, ans);
        if (index == null) return new(Guard(db, store, grounded, grounded?.Sources.Select(s => s.Quote) ?? []), null, []);
        var ka = KnowledgeService.Answer(index, ans, message, mode, grounded?.Text, Bias(message));
        // Süre/saat/şikâyet sorusunda cevaplanabilirlik modeli ("kaç günde" ile cümledeki "aynı gün" kelime olarak örtüşmez) emin olamayabilir. Bilgi türünü
        // taşıyan ve soruyla aynı konu kavramını (kargo, teslimat, iade…) paylaşan aday cümle varsa o cümle cevap olur; kaynakta olmayan hiçbir şey eklenmez.
        var typed = KindOf(message);
        if (!ka.Answered && typed != InfoKind.None && ka.Candidates.FirstOrDefault(c => HasMarker(typed, c.Sentence.Text, strong: true) && SharesConcept(message, c.Sentence)) is { } typedHit)
            ka = ka with { Answered = true, Text = typedHit.Sentence.Text, Reason = "bilgi türü ve konu kavramı eşleşti" };
        // Site öğrenen mağazada bölüm araması cevap bulamadıysa cümle araması yalnızca emin olduğunda ve soruyu yeterince karşıladığında konuşur.
        if (learned && ka.Answered && (ka.Probability < ka.Threshold || coverage < 0.55))
            ka = ka with { Answered = false, Reason = "sayfalardaki hiçbir bölüm soruyu yeterince karşılamıyor" };
        if (!ka.Answered)
            return new(Escalation("Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem.", "Bilgi bankasında cevap yok (" + ka.Reason + ")"), ka, []);
        // Site içeriği kelime dağarcığını genişletir ve sözcük çakışmalarını artırır ("havuç suyu" → "limon suyu"). Bu yüzden site öğrenen
        // mağazada sorudaki bir içerik kelimesi bilgi bankasında hiç geçmiyorsa cevap verilmez (ml/site/RAPOR.md, dev bölümünde seçildi).
        if (unknownTermGuard && SiteKnowledge.HasContent(db, store) && UnknownTerm(index, message) is { } unknown)
            return new(Escalation("Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem.", $"Bilgi bankasında geçmeyen kelime: {unknown}"), ka, []);
        // Kişiye özel hesaplanmış bilgi (iade son tarihi vb.) GroundedAnswerer'dan; aynı cümleyi seçtiyse onun cevabı kullanılır.
        // Bilgi türü (süre, saat) sorulduysa o türü taşıyan cümle seçilir; ücret cümlesi "kaç günde gelir" sorusuna cevap olmaz.
        var top = ka.Candidates.FirstOrDefault(c => c.Sentence.Text == ka.Text)?.Sentence ?? ka.Candidates[0].Sentence;
        string chosen = ka.Text;
        var kind = KindOf(message);
        if (kind != InfoKind.None && !HasMarker(kind, chosen) && ka.Candidates.FirstOrDefault(c => HasMarker(kind, c.Sentence.Text)) is { } pick)
        { top = pick.Sentence; chosen = top.Text; }
        // Gizlilik/KVKK sayfası gizlilik sorusu dışında kaynak olamaz (iade ve kargo cümleleri orada yalnızca veri işleme açıklamasıdır).
        if (IsPrivacySentence(top) && !PrivacyQuestion.IsMatch(IntentRouter.Fold(message)))
            return new(Escalation("Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem.", "Bilgi bankasında cevap yok (yalnızca gizlilik metni eşleşti)"), ka, []);
        var reply = grounded != null && grounded.Text.Contains(chosen, StringComparison.Ordinal)
            ? grounded
            : new GroundedReply(chosen, [new AnswerSource(top.Section, top.Page, chosen, top.Url)], ["Siparişlerim"], Kind: "policy_question");
        // Sadakat: cevaptaki her sayı kaynak cümlelerde veya veritabanı değerlerinde geçmeli.
        var sources = ka.Candidates.Select(c => c.Sentence.Text).Concat(reply.Sources.Select(s => s.Quote)).ToList();
        if (!Faithfulness.Check(reply.Text, sources, computedFacts, out var unsupported))
            return new(Escalation("Bu soruya mağaza kayıtlarıyla doğrulayabildiğim bir cevap oluşturamadım; tahminde bulunmak istemem.",
                "Sadakat kontrolü: kaynakta olmayan değer (" + string.Join(", ", unsupported) + ")"), ka, []);
        var conflicts = SiteKnowledge.Conflicts(db, store);
        return new(Guard(db, store, reply, sources), ka, conflicts);
    }

    // ---------- Bilgi türü ve kaynak sayfa tercihi (sohbet düzeltmeleri) ----------
    public enum InfoKind { None, Duration, Hours }
    static readonly Regex DurationQ = new(@"\bkac\s+(gun\w*|is\s*gun\w*|saat\w*)|\bne\s+kadar\s+surede|\bne\s+zaman\s+(gel|teslim|ulas|ele|yola)\w*|\bsure(si|n)?\b|\bsurer\b", RegexOptions.Compiled);
    static readonly Regex HoursQ = new(@"\bhangi\s+saat\w*|\bsaatler\w*|\bsaat\s+aralik\w*|\bsaat\s+kac\b|\bkacta\b|\bkac\s+da\b", RegexOptions.Compiled);
    static readonly Regex HoursMark = new(@"\d{1,2}[.:]\d{2}\s*[-–]\s*\d{1,2}[.:]\d{2}|saat aralik", RegexOptions.Compiled);
    static readonly Regex DurationMark = new(@"\b(ayni gun|ertesi|is gunu|gun icinde|\d+\s*(gun|saat|hafta))", RegexOptions.Compiled);
    static readonly Regex StrongDuration = new(@"\b(ayni gun|ertesi|is gunu)", RegexOptions.Compiled);   // teslim süresi cümlesi (yedek yolda yalnızca bunlar)
    static readonly Regex FeeMark = new(@"\btl\b|\bucret|\bbedel", RegexOptions.Compiled);
    static readonly Regex PrivacyQuestion = new(@"gizlilik|kvkk|kisisel veri|verilerim|verilerimi|aydinlatma|cerez|cookie|veri\w* (isl|sakl|paylas|topl)", RegexOptions.Compiled);
    static readonly Regex PrivacyPage = new(@"gizlilik|kvkk|aydinlatma|kisisel veri|cerez", RegexOptions.Compiled);
    /// <summary>Sorudaki bilgi türü: süre ("kaç günde gelir") ya da saat ("hangi saatlerde"). Başka sorularda None.</summary>
    public static InfoKind KindOf(string question)
    {
        string f = IntentRouter.Fold(question);
        return DurationQ.IsMatch(f) ? InfoKind.Duration : HoursQ.IsMatch(f) ? InfoKind.Hours : InfoKind.None;
    }
    public static bool HasMarker(InfoKind kind, string sentence, bool strong = false)
    {
        string f = IntentRouter.Fold(sentence);
        return kind switch { InfoKind.Hours => HoursMark.IsMatch(f), InfoKind.Duration => strong ? StrongDuration.IsMatch(f) : DurationMark.IsMatch(f), _ => false };
    }
    /// <summary>Soru ile cümle (başlığıyla birlikte) en az bir ortak konu kavramı (GroundedAnswerer kavram grupları) taşıyor mu.</summary>
    static bool SharesConcept(string question, KbSentence s)
    {
        var q = TopicConcepts(question);
        return q.Count > 0 && GroundedAnswerer.ConceptsOf(s.Section + " " + s.Text).Overlaps(q);
    }
    static readonly Regex TypeWords = new(@"\b(saat\w*|kacta|gun\w*|kac|hangi|ne|zaman|sure\w*|kadar)\b", RegexOptions.Compiled);
    /// <summary>Sorunun konu kavramları: bilgi türü sözcükleri (saat, gün, kaç…) çıkarılır; yoksa "müşteri hizmetleri saat kaçta açık" teslimat saatlerine bağlanırdı.</summary>
    static HashSet<string> TopicConcepts(string question) => GroundedAnswerer.ConceptsOf(TypeWords.Replace(IntentRouter.Fold(question), " "));
    public static bool IsPrivacyQuestion(string folded) => PrivacyQuestion.IsMatch(folded);
    public static bool IsPrivacySentence(KbSentence s) => PrivacyPage.IsMatch(IntentRouter.Fold(s.Section + " " + s.Url));
    /// <summary>Sıralama ayarı: bilgi türünü taşıyan cümle öne (yalnızca en iyi adaya yakınsa), süre sorusunda yalnızca ücret içeren cümle geriye, gizlilik sayfası gizlilik dışı sorularda geriye.</summary>
    static Func<KbSentence, double>? Bias(string question)
    {
        var kind = KindOf(question);
        bool privacyQ = PrivacyQuestion.IsMatch(IntentRouter.Fold(question));
        if (kind == InfoKind.None && privacyQ) return null;
        var qc = kind == InfoKind.None ? [] : TopicConcepts(question);
        return s =>
        {
            double d = 0;
            if (!privacyQ && IsPrivacySentence(s)) d -= 1.0;
            // Bilgi türü taşıyan cümle yalnızca soruyla aynı konu kavramını paylaşıyorsa öne alınır ("müşteri hizmetleri saat kaçta" teslimat saatlerine kaymaz).
            if (kind != InfoKind.None && HasMarker(kind, s.Text) && qc.Count > 0 && GroundedAnswerer.ConceptsOf(s.Section + " " + s.Text).Overlaps(qc)) d += kind == InfoKind.Hours ? 0.35 : 0.30;
            else if (kind == InfoKind.Duration && FeeMark.IsMatch(IntentRouter.Fold(s.Text))) d -= 0.15;
            return d;
        };
    }
    /// <summary>Sorudaki en az 4 harfli içerik kelimelerinden (kavram grubu kelimeleri hariç) bilgi bankasında 4 harflik öneki hiç geçmeyen ilki.</summary>
    public static string? UnknownTerm(HybridRetriever index, string question)
    {
        var prefixes = index.DocStems.Where(s => s.Length >= 4).Select(s => s[..4]).ToHashSet();
        foreach (var t in TurkishText.Tokens(question))
            if (t.Length >= 4 && !t.All(char.IsDigit) && !prefixes.Contains(t[..4]) && GroundedAnswerer.ConceptsOf(t).Count == 0 && !NotTopical(t)) return t;
        return null;
    }

    // Konu taşımayan kelimeler: fiil çekimleri, soru kelimeleri, genel isimler ve birim eş anlamlıları. Bunlar belgede başka biçimde
    // geçebilir ("lira" ↔ "TL", "minimum" ↔ "en az"); bilinmeyen kelime sayılmaz. Kategoriler dev bölümündeki hatalardan çıkarıldı.
    static readonly System.Text.RegularExpressions.Regex VerbLike = new(
        @"^.{3,}(ebil|abil|ersem|arsam|irsem|ursam|ursem|irse|erse|arsa|ursa|iyor|uyor|mali|meli|digim|dugum|tigim|tugum|ecek|acak|edem|adam|emem|amam)|^.{3,}(di|du|ti|tu|ir|ur|ar|er|rim|rum|riz|ruz|sin|sun|lim|lum)$",
        System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex QuestionWord = new(@"^(ne(den|reden|rede|reye|yle|re|ye)|niye|niçin|nicin|kim\w*|kac\w*|hangi\w*|zaman)$", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly HashSet<string> Generic = ["kural", "kurali", "kurallar", "kontrol", "gecerli", "adina", "durum", "bilgi", "konu", "konuda",
        "islem", "hakkinda", "sekilde", "turlu", "gerek", "gerekli", "lira", "minimum", "maksimum", "tutar", "sure", "suresi", "zaman"];
    static readonly System.Text.RegularExpressions.Regex TimeUnit = new(@"^(gun|saat|dakika|hafta)\w*$", System.Text.RegularExpressions.RegexOptions.Compiled);   // "günde", "saatlerde": zaman birimi eki, konu değil
    static bool NotTopical(string t) => VerbLike.IsMatch(t) || QuestionWord.IsMatch(t) || Generic.Contains(t) || TimeUnit.IsMatch(t);

    /// <summary>Çelişki, talimat cümlesi ve kaynak bağlantısı denetimi. Site içeriği yoksa cevap aynen döner.</summary>
    public static GroundedReply? Guard(StoreDb db, long store, GroundedReply? reply, IEnumerable<string> consideredSentences)
    {
        if (reply == null || reply.Escalate) return reply;
        if (SiteKnowledge.LooksLikeInstruction(reply.Text))
            return Escalation("Bu soruya güvenle cevap veremiyorum; sizi bir temsilciye aktarabilirim.", "Güvenlik: kaynak cümle talimat içeriyor");
        var considered = consideredSentences.Concat(reply.Sources.Select(s => s.Quote)).ToHashSet();
        var hit = SiteKnowledge.Conflicts(db, store).FirstOrDefault(c => considered.Contains(c.PdfSentence) || considered.Contains(c.SiteSentence)
            || reply.Text.Contains(c.PdfSentence, StringComparison.Ordinal) || reply.Text.Contains(c.SiteSentence, StringComparison.Ordinal));
        if (hit != null)
            return Escalation("Bu konuda mağazanın belgeleri farklı bilgiler içeriyor; yanlış yönlendirmemek için sizi bir temsilciye aktarıyorum.",
                $"Çelişki: {hit.Topic} için PDF'te {hit.PdfValue}, \"{hit.PageTitle}\" sayfasında {hit.SiteValue}");
        if (reply.Sources.All(s => s.Url == "")) return reply;
        return reply with { Sources = reply.Sources.Select(s => s with { Url = SiteKnowledge.SafeUrl(db, store, s.Url) }).ToList() };
    }

    /// <summary>Widget ve sohbet metni için kaynak satırı: "Kargo ve Teslimat → https://…" (yalnızca mağaza alan adı).</summary>
    public static string SourceLabel(GroundedReply reply)
    {
        var s = reply.Sources.FirstOrDefault();
        if (s == null) return "Mağaza belgesi";
        string title = s.Url != "" && s.Title.Contains(" — ") ? s.Title[..s.Title.IndexOf(" — ", StringComparison.Ordinal)] : s.Title;
        return s.Url != "" ? $"{title} → {s.Url}" : title;
    }
}
