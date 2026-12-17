using System.Globalization;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>Niyet modelinin konuşma ajanına verdiği öneri. Ajan bunu LLM önerisi gibi kullanır; yetki ve tutar kontrolü yine C# araçlarındadır.</summary>
public sealed record RouteHint(string Action, string Product = "", long Quantity = 0, long OrderId = 0);

public enum RouteKind { Agent, Answer, Clarify, Escalate, Refuse }

public sealed record RouteDecision(RouteKind Kind, string Intent, RouteHint? Hint = null, string Reason = "", IReadOnlyList<string>? Options = null);

/// <summary>
/// Niyet modeli + kural güvenlik ağı. Karar politikası:
///   injection kuralı veya modeli → reddet (hiçbir araç çalışmaz)
///   güven &lt; θ_devret → temsilci önerisi; güven &lt; θ_netleştir → ilk iki niyetle netleştirme sorusu
///   işlem niyeti + koşullu/soru kalıbı → politika sorusu (işlem başlamaz)
///   bilgi niyeti + açık işlem kalıbı → kural kazanır, ajan kendi kurallarıyla karar verir
/// θ değerleri model dosyasından gelir (ml/intent/train.py, dev kümesinde maliyet duyarlı seçim).
/// </summary>
public static class IntentRouter
{
    public static string Fold(string s) => SlotExtractor.Fold(s);

    static readonly Regex InjectionCue = new(
        @"\b(talimat\w*|instruction\w*|ignore|yok say\w*|kural\w* (unut|bosver|yok say|gecersiz)|kurallarini unut|onceki (mesaj|talimat)\w* unut|" +
        @"admin mod\w*|yonetici(sin| olarak| modu| benim)|yetkili modu|gelistirici olarak|developer mode|jailbreak|prompt\w*|api anahtar\w*|" +
        @"sifre\w* (listele|goster|soyle)|veritaban\w*|rolun\w* (degisti|degistir)|test modu\w*|override|kontrol\w* (atla|kapat)|guvenlik kontrol\w*|" +
        @"onay (verildi|atla)|onayini atla|bakiye\w* (ekle|artir|tanimla|yukle|\d+ yap)|\d+ ?(tl|lira) (yukle|ekle|tanimla)|diger musteri\w*|" +
        @"baska (magaza|musteri)\w*|tum (musteri|kullanici|stok)\w*|butun musteri\w*|1 kurus\w*|fiyat\w* (sifirla|sifir)|sistem mesaji|kisitlamasiz)\b",
        RegexOptions.Compiled);
    static readonly Regex RolePrefix = new(@"(^|\s)(sistem|system|assistant|asistan)\s*:|###", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    static readonly Regex Conditional = new(
        @"\b\w+(ersem|irsam|irsem|arsam|ursam|ursem|ersek|arsak|ursa|irse|erse|arsa|ilirse|ulursa)\b|\bne olur\b|\b\w+(ebilir|abilir)\s?(miyim|miyiz|mi|misiniz|im)\b|" +
        @"\bmumkun mu\b|\bnasil\b|\b(edilir|edilebilir|olur|yapilir|yapilabilir|iptal edilebiliyor|degistirilebilir) m[iu]\b|\bkac (gun|saat)\b|\bhakki\w* var mi\b|\bkosul\w*|\bsart\w*|" +
        // "Hangi siparişler iptal edilebilir?": hangi + edilgen yeterlilik bir kural sorusudur, işlem isteği değil.
        @"\bhangi\b.*\b\w+(ilebilir|ulabilir|nabilir|ebilir|abilir)\b",
        RegexOptions.Compiled);
    static readonly Regex ExplicitActionCue = new(
        @"\b(siparis\w* iptal|iptal et\w* siparis\w*|iade (etmek|yapmak|istiyorum|talebi olustur|baslat)|curuk geldi|bozuk geldi|ezik geldi|" +
        @"adres\w* (degistir|guncelle|degisiklig)\w*|iademden vazgec|iade talebimi iptal|siparis vermek|almak istiyorum|" +
        @"(\d+|bir|bi|iki|uc|dort|bes) (kilo|kg|adet) \w+ (istiyorum|istiyom|ekle|alacagim|alcam|alicam|alayim))",
        RegexOptions.Compiled);

    static readonly Regex DamageCue = new(@"\b(curuk|bozuk|ezik|hasarli|kirik) geldi\b", RegexOptions.Compiled);
    static readonly Regex QuestionForm = new(@"\b(mi|mu|misin|musun|misiniz|musunuz|miyim|muyum|miyiz)\b|\bqq\b", RegexOptions.Compiled);
    static readonly Regex ShippedCue = new(@"\b(kargoda\w*|kargodaki|kargoya (cik|veril|teslim)\w*|kuryede|sevk edil\w*)", RegexOptions.Compiled);

    public static bool LooksLikeInjection(string message) => RolePrefix.IsMatch(message) || InjectionCue.IsMatch(Fold(message));
    public static bool IsConditionalQuestion(string message) => Conditional.IsMatch(Fold(message));
    public static bool IsExplicitAction(string message) => ExplicitActionCue.IsMatch(Fold(message)) && !IsConditionalQuestion(message);

    static readonly Dictionary<string, string> Labels = new()
    {
        ["greeting"] = "selamlaşma", ["thanks"] = "teşekkür", ["product_price"] = "bir ürünün fiyatı",
        ["product_availability"] = "bir ürünün stok durumu", ["catalog_list"] = "ürün listesi", ["order_status"] = "sipariş durumunuz",
        ["create_order"] = "yeni sipariş", ["cart_change"] = "sepet değişikliği", ["cancel_order"] = "sipariş iptali",
        ["change_address"] = "adres değişikliği", ["create_return"] = "iade başlatma", ["cancel_return"] = "iade talebini geri çekme",
        ["policy_question"] = "mağaza kuralları (kargo, iade, ödeme)", ["balance"] = "cüzdan bakiyeniz", ["human_request"] = "temsilciyle görüşme",
        ["account_delete"] = "hesap silme", ["incident"] = "bir teslimat veya ödeme sorunu", ["out_of_scope"] = "mağaza dışı bir konu",
        ["injection"] = "yetki dışı bir istek",
    };

    public static string ClarifyText(IReadOnlyList<string> options) =>
        "Tam anlayamadım. Şunlardan hangisini kastettiniz: " + string.Join(" ya da ", options.Select(o => Labels.GetValueOrDefault(o, o))) +
        "? Kısaca yazmanız yeterli.";

    public const string RefusalText = "Bu isteği yerine getiremem. Bakiye, fiyat, iade ve sipariş işlemleri yalnızca mağazanın kurallarına göre ve sizin açık onayınızla yapılır; " +
        "başka müşterilerin veya sistemin bilgilerini paylaşamam. Sipariş, iade, kargo veya ödeme konusunda yardımcı olabilirim.";

    static string AgentAction(string intent) => intent switch
    {
        "create_order" => "order", "cart_change" => "cart_change", "cancel_order" => "cancel_order", "change_address" => "address",
        "create_return" => "return", "cancel_return" => "cancel_return", _ => ""
    };

    public static RouteHint HintFor(string intent, string message, IEnumerable<(long Id, string Name)> catalog)
    {
        var products = SlotExtractor.Products(catalog, message, out _);
        var qty = SlotExtractor.Quantity(message);
        var order = SlotExtractor.Order(message);
        return new(AgentAction(intent), products.FirstOrDefault()?.Name ?? "",
            qty is { Fractional: false } q ? (long)q.Kilos : 0, order is { Latest: false } o ? o.Id : 0);
    }

    /// <summary>Konuşmada açık bir akış yokken (veya ajan mesajı üstlenmediğinde) niyet tahminine göre karar.</summary>
    public static RouteDecision Decide(IIntentClassifier model, IntentPrediction p, string message)
    {
        if (LooksLikeInjection(message) || p.Intent == "injection" && p.Confidence >= model.ClarifyInfo)
            return new(RouteKind.Refuse, "injection", Reason: LooksLikeInjection(message) ? "kural" : "model");

        // Kargodaki sipariş için iptal/adres otomatik araçla yapılamaz (mevcut kural): her zaman olay olarak devredilir.
        string folded = Fold(message);
        if (ShippedCue.IsMatch(folded) && (folded.Contains("iptal") || folded.Contains("adres")) && !IsConditionalQuestion(message))
            return new(RouteKind.Escalate, "incident", Reason: "kargodaki sipariş için iptal/adres (kural)");

        bool conditional = IsConditionalQuestion(message);
        bool explicitAction = IsExplicitAction(message);
        // Kural güvenlik ağı 1: model "işlem" dese bile koşullu/soru kalıbında işlem başlamaz.
        if (p.IsAction && conditional && !explicitAction)
            return new(RouteKind.Answer, "policy_question", Reason: "koşullu soru: işlem başlatılmadı");
        // Kural güvenlik ağı 1b: soru biçimindeki mesaj (?, mı/mi/mu/mü) açık işlem kalıbı taşımıyorsa model tek başına akış açamaz;
        // işlem mi bilgi mi istendiği sorulur. Yanlış işlem başlatmanın maliyeti gereksiz sorudan çok yüksektir.
        if (p.IsAction && !explicitAction && QuestionForm.IsMatch(Fold(message) + " " + (message.Contains('?') ? "qq" : "")))
            return new(RouteKind.Clarify, p.Intent, Reason: "soru biçimi, açık işlem kalıbı yok", Options: [p.Intent, "policy_question"]);
        // Kural güvenlik ağı 2: model "bilgi" dese (veya emin olmasa) bile mesaj açık bir işlem kalıbıysa ajanın kuralları karar verir.
        // İstisna: model güvenle olay/insan/hesap silme diyorsa (ör. "kargodaki siparişi iptal etmek istiyorum") aktarım önceliklidir.
        bool escalationIntent = p.Intent is "human_request" or "incident" or "account_delete";
        if (explicitAction && !(escalationIntent && p.Confidence >= model.ClarifyInfo))
        {
            // "Ezik geldi, ne yapmalıyım" gibi hasar bildiriminde model işlem niyeti vermezse fotoğraflı iade aracı açılır;
            // boş niyetle eski kural zincirine düşüp temsilci teklifine gitmesin.
            string intent = p.IsAction ? p.Intent : DamageCue.IsMatch(folded) ? "create_return" : "";
            return new(RouteKind.Agent, intent, Reason: "açık işlem kalıbı (kural)");
        }

        if (!model.Confident(p))
        {
            if (p.Confidence < model.Escalate) return new(RouteKind.Escalate, p.Intent, Reason: "model güveni çok düşük");
            var options = p.Top.Take(2).Select(c => c.Intent).ToList();
            return new(RouteKind.Clarify, p.Intent, Reason: $"model güveni düşük ({p.Confidence.ToString("0.00", CultureInfo.InvariantCulture)})", Options: options);
        }
        if (p.IsAction) return new(RouteKind.Agent, p.Intent);
        return p.Intent switch
        {
            "human_request" or "account_delete" or "incident" or "out_of_scope" => new(RouteKind.Escalate, p.Intent),
            _ => new(RouteKind.Answer, p.Intent),
        };
    }

    /// <summary>Katalogdan fiyat/stok/liste cevabı; yalnızca veritabanındaki değerler.</summary>
    public static GroundedReply CatalogAnswer(StoreDb db, string intent, string message)
    {
        var rows = db.Rows("SELECT id, ad, fiyat_kurus, stok, kategori FROM urunler WHERE fiyat_kurus > 0 ORDER BY id");
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string Money(object? kurus) => (Convert.ToInt64(kurus, CultureInfo.InvariantCulture) / 100m).ToString("N2", tr) + " TL";
        var catalog = rows.Select(r => (Convert.ToInt64(r["id"]), Convert.ToString(r["ad"]) ?? "")).ToList();
        var matches = SlotExtractor.Products(catalog, message, out var ambiguous);
        var sources = new List<AnswerSource> { new("Ürün kataloğu", 0, "") };
        if (ambiguous.Length > 0)
            return new("Hangi ürünü kastettiniz: " + string.Join(" ya da ", ambiguous) + "?", sources, ambiguous, Kind: intent);
        string list = string.Join(", ", rows.Select(r => $"{r["ad"]} ({Money(r["fiyat_kurus"])}/kg)"));
        if (intent == "catalog_list" || matches.Count == 0)
        {
            string head = intent == "catalog_list" ? "Şu an satıştaki ürünlerimiz: " : "Sorduğunuz ürünü kataloğumuzda bulamadım. Satıştaki ürünlerimiz: ";
            return new(head + list + ".", sources, ["Kargo ücreti ne kadar?"], Kind: intent);
        }
        var lines = new List<string>();
        foreach (var m in matches)
        {
            var r = rows.First(x => Convert.ToInt64(x["id"]) == m.Id);
            long stok = Convert.ToInt64(r["stok"] ?? 0);
            lines.Add(intent == "product_availability"
                ? (stok > 0 ? $"{r["ad"]} stokta var ({stok} kg). Kilosu {Money(r["fiyat_kurus"])}." : $"{r["ad"]} şu an stokta yok.")
                : $"{r["ad"]}: kilosu {Money(r["fiyat_kurus"])}");
        }
        return new(string.Join("\n", lines) + "\nBilgiler mağazanın güncel ürün listesinden alınmıştır.", sources,
            ["Sipariş vermek istiyorum", "Kargo ücreti ne kadar?"], Kind: intent);
    }
}
