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
    public sealed record Result(GroundedReply? Reply, KnowledgeAnswer? Kb, IReadOnlyList<SiteConflict> Conflicts);

    public static GroundedReply Escalation(string text, string reason) => new(text, [], [], Escalate: true, EscalationReason: reason, Kind: "policy_question");

    public static Result Answer(StoreDb db, SqliteConnection hn, long store, long uid, string message, string root, AnswerabilityModel? ans,
        KnowledgeService.Mode mode, IEnumerable<string> computedFacts, bool unknownTermGuard = true)
    {
        // Prompt 05: site öğrenen mağazada ürün fiyatı/stok/indirim sorusu bilgi bankasından cevaplanmaz (canlı katalog/API yolu).
        if (SiteKnowledge.HasContent(db, store) && SiteKnowledge.IsPriceQuestion(message))
            return new(Escalation("Ürün fiyatı, stok ve indirim bilgisini sayfa metninden vermiyorum; güncel bilgi ürün sayfasında ya da temsilcimizde.",
                "Fiyat/stok sorusu: sayfa metninden cevaplanmaz"), null, []);
        var grounded = GroundedAnswerer.AnswerPolicy(db, store, uid, message);
        var index = KnowledgeService.Index(hn, store, root, ans);
        if (index == null) return new(Guard(db, store, grounded, grounded?.Sources.Select(s => s.Quote) ?? []), null, []);
        var ka = KnowledgeService.Answer(index, ans, message, mode, grounded?.Text);
        if (!ka.Answered)
            return new(Escalation("Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem.", "Bilgi bankasında cevap yok (" + ka.Reason + ")"), ka, []);
        // Site içeriği kelime dağarcığını genişletir ve sözcük çakışmalarını artırır ("havuç suyu" → "limon suyu"). Bu yüzden site öğrenen
        // mağazada sorudaki bir içerik kelimesi bilgi bankasında hiç geçmiyorsa cevap verilmez (ml/site/RAPOR.md, dev bölümünde seçildi).
        if (unknownTermGuard && SiteKnowledge.HasContent(db, store) && UnknownTerm(index, message) is { } unknown)
            return new(Escalation("Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem.", $"Bilgi bankasında geçmeyen kelime: {unknown}"), ka, []);
        // Kişiye özel hesaplanmış bilgi (iade son tarihi vb.) GroundedAnswerer'dan; aynı cümleyi seçtiyse onun cevabı kullanılır.
        var top = ka.Candidates[0].Sentence;
        var reply = grounded != null && grounded.Text.Contains(ka.Text, StringComparison.Ordinal)
            ? grounded
            : new GroundedReply(ka.Text, [new AnswerSource(top.Section, top.Page, ka.Text, top.Url)], ["Siparişlerim"], Kind: "policy_question");
        // Sadakat: cevaptaki her sayı kaynak cümlelerde veya veritabanı değerlerinde geçmeli.
        var sources = ka.Candidates.Select(c => c.Sentence.Text).Concat(reply.Sources.Select(s => s.Quote)).ToList();
        if (!Faithfulness.Check(reply.Text, sources, computedFacts, out var unsupported))
            return new(Escalation("Bu soruya mağaza kayıtlarıyla doğrulayabildiğim bir cevap oluşturamadım; tahminde bulunmak istemem.",
                "Sadakat kontrolü: kaynakta olmayan değer (" + string.Join(", ", unsupported) + ")"), ka, []);
        var conflicts = SiteKnowledge.Conflicts(db, store);
        return new(Guard(db, store, reply, sources), ka, conflicts);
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
    static bool NotTopical(string t) => VerbLike.IsMatch(t) || QuestionWord.IsMatch(t) || Generic.Contains(t);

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
