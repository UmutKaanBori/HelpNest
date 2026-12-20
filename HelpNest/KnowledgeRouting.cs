using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>Mesaj mağaza bilgisine mi, müşterinin kendi siparişine mi, ürün aramasına mı gider? Yalnızca sözcük kuralları; hiçbir işlem başlatmaz.</summary>
public static class KnowledgeRouting
{
    static readonly Regex Own = new(@"\b(siparisim\w*|siparislerim\w*|kargom\w*|paketim\w*|iadem\w*|iadelerim\w*|talebim\w*|taleplerim\w*|adresim\w*|faturam\w*|takip\s+numara\w*)\b", RegexOptions.Compiled);
    // "adresimi sonradan değiştirebilir miyim", "siparişimi iptal edersem ne olur": kendi siparişi geçse de kural sorusudur.
    static readonly Regex Rule = new(@"\w+(ebilir|abilir|ebiliyor|abiliyor)\s*(mi|mu)\w*|\bnasil\b|\bne\s+olur\b|\bolur\s+mu\b|\bmumkun\s+mu\b|\bkac\s+(gun|saat)\b|\w+(ersem|arsam|irsem|irsam|ursam|ursem|mazsam|mezsem)\b|\b(kosul|sart|kural)\w*|\b(kim|nereye|neden|kimler)\b|\w+(acak|ecek)\s+mi\w*", RegexOptions.Compiled);
    static readonly Regex Status = new(@"\b(nerede|asama\w*|ne\s+durumda|ne\s+oldu|geldi\s+mi|cikti\s+mi|onaylandi\s+mi|takip\s+(et|numara)\w*)\b", RegexOptions.Compiled);
    static readonly Regex OrderNo = new(@"#\s*\d+|\b\d{2,10}\s*(numarali|nolu|no\s?lu)\b", RegexOptions.Compiled);
    static readonly Regex Action = new(@"\b(iade|iptal|siparis|degisim)\w*\s+(\w+\s+)?(istiyorum|edin|et|edecegim|verecegim|vermek|var|olustur\w*|baslat\w*)\s*$|\biade\s+(talebi|etmek|yapmak)\b.*\bistiyorum\b|\b(yeni|hizli)\s+siparis\b|\bsiparis\w*\s+(vermek|olusturmak|iptal\s+etmek)\s+istiyorum\b", RegexOptions.Compiled);
    static readonly Regex Recommend = new(@"\b(oner\w*|tavsiye\w*|ne\s+al\w*|alsam|alayim|alalim|yanina|ne\s+gider|ne\s+(yapsam|pisir\w*|hazirla\w*|ikram\w*)|en\s+(ucuz|pahali)\w*)\b", RegexOptions.Compiled);
    static readonly Regex Shop = new(@"\b(fiyat\w*|stok\w*|kac\s+(tl|para|lira)\w*|ne\s+kadar|var\s+mi\w*|kaldi\s+mi|satiyor\w*|satilir\w*|bulunur\w*|satin|almak|alabilir\w*|alayim|alacagim|istiyorum|ekle\w*|sepet\w*|olsun|taze\w*|\d{1,3}(\s*(kilo|kg|gram|adet|tane|demet|paket|kasa))?|\d{1,3}(kg|ser|sar))\b", RegexOptions.Compiled);
    static readonly Regex Topic = new(@"\b(nasil|sakla\w*|dayan\w*|tarif\w*|mevsim\w*|kesil\w*|organik\w*|iade\w*|kargo\w*|teslim\w*)\b", RegexOptions.Compiled);
    static readonly Regex Question = new(@"\?|\b(mi|mu|miyim|miyiz|misiniz|musunuz|nasil|nedir|ne|neden|kac|hangi|nerede|nereye|kim)\b", RegexOptions.Compiled);

    // "Yanlış ürün geldi", "eksik ürün çıktı": soru değil, müşterinin kendi teslimatı; kural metni yerine iade yolu açılır.
    static readonly Regex Report = new(@"\b(yanlis|eksik|curuk|bozuk|bozulmus|ezik|ezilmis|kuflu|kirik|hasarli)\b.*\b(geldi|gelmis|cikti|cikmis|gonderdiniz|gondermissiniz|gonderildi|gonderilmis)\b", RegexOptions.Compiled);
    static readonly Regex FreshReturnShippingQuestion = new(@"\b(curuk|bozuk|bozulmus|ezik|ezilmis|kuflu)\b.*\bgeri\s+(yolla|gonder|kargola)\w*\s+(miyim|muyum|miyiz|muyuz|gerek\w*|sart\w*)\b", RegexOptions.Compiled);
    internal static bool IsFreshReturnShippingQuestion(string folded) => FreshReturnShippingQuestion.IsMatch(folded);

    static readonly Regex JoinedQuestion = new(@"\b(var|yok|olur|taze|geldi|gelir|çıktı|cikti|açık|acik|ucuz)(m[ıiuü](?:yım|yim|yız|yiz|sınız|siniz)?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex HowMuch = new(@"\b(nekad\p{L}*|nekdar|ne\s+(kadr|kdar|kader|kadad))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    /// <summary>Çok sık yazım kusurları: bitişik soru eki ("varmı", "tazemi") ve "nekadr". Başka sözcüğe dokunmaz; mesajın kaydı özgün kalır.</summary>
    public static string Tidy(string message) => JoinedQuestion.Replace(HowMuch.Replace(message, "ne kadar"), "$1 $2");

    static readonly Regex CareCue = new(@"\b(sakla(n|r|mak|ma|yay|ya|sam|r\s+mi)\w*|(buz)?dolab\w*|kac\s+gun\s+dayan\w*|dayanir\s+mi|nasil\s+(yapilir|pisir\w*|pisiril\w*|kizar\w*|haslan\w*|olgunlas\w*)|olgunlas\w*)\b", RegexOptions.Compiled);
    static readonly Regex NotCare = new(@"\b(siparis\w*|iade\w*|kargo\w*|odeme\w*|kart\w*|veri\w*|bilgi\w*|uye\w*)\b", RegexOptions.Compiled);
    /// <summary>Saklama/pişirme sorusu ("domatesi dolaba koyayım mı", "mercimek çorbası nasıl yapılır"): sayfalarda cevabı yoksa ürün listesi cevap değildir.</summary>
    public static bool IsCare(string message) { string f = IntentRouter.Fold(message); return CareCue.IsMatch(f) && !NotCare.IsMatch(f); }
    public const string CareReply = "Mağaza sayfalarımızda saklama ya da tarif bilgisi bulamadım. Ürünlerimiz, fiyatlar, sipariş, kargo ve iade konularında yardımcı olabilirim.";

    // "50 tl altı meyve var mı": fiyat sınırı olan ürün araması.
    static readonly Regex PriceFilter = new(@"\d+\s*(tl|lira)\w*\s*(alti\w*|ustu\w*|uzeri\w*|\w+\s+ucuz)\b.*\b(urun|meyve|sebze)\w*|\b(urun|meyve|sebze)\w*\b.*\d+\s*(tl|lira)\w*\s*(alti\w*|ustu\w*|uzeri\w*)", RegexOptions.Compiled);
    static readonly Regex Shipping = new(@"\b(kargo|teslimat|gonderim)\w*", RegexOptions.Compiled);

    static readonly Regex Inedible = new(@"\b(yenmeye\w*|yenmez|yenmiyor|yenilmeye\w*|yenilmez|berbat|kurtlu)\b", RegexOptions.Compiled);
    static readonly Regex BareReturn = new(@"^\w+(\s+\w+)?\s+iade(si)?(\s+(et\w*|yap\w*|istiyorum))?$", RegexOptions.Compiled);

    /// <summary>Müşterinin kendi siparişi/iadesi/adresi hakkında istek ya da durum sorusu (kural sorusu değil).</summary>
    public static bool IsPersonal(string message)
    {
        string f = IntentRouter.Fold(message);
        if (OrderNo.IsMatch(f) || Action.IsMatch(f)) return true;
        if (IsFreshReturnShippingQuestion(f)) return false;
        if (Report.IsMatch(f) && !Question.IsMatch(message.Contains('?') ? "?" : f) && !Rule.IsMatch(f)) return true;
        // "elma yenmeyecek halde geldi", "muz iade": soru değil, müşterinin kendi teslimatı; kural metni yerine iade formu açılır.
        if ((Inedible.IsMatch(f) || BareReturn.IsMatch(f)) && !message.Contains('?') && !Question.IsMatch(f) && !Rule.IsMatch(f)) return true;
        return Own.IsMatch(f) && (Status.IsMatch(f) || !Rule.IsMatch(f));
    }
    static readonly Regex Need = new(@"\b(meyve\w*|sebze\w*|yesillik\w*|bakliyat\w*|kuru\s*gida\w*|kuruyemis\w*|kahvalti\w*|salata\w*|corba\w*|yemek\w*|yemeg\w*|atistir\w*|ikram\w*|smoothie\w*|meyve\s+suyu|tatli\w*|eksi\w*|aci|acili|acisiz|sulu|vitamin\w*|diyet\w*|ucuz\w*|malzeme\w*|sepet\w*|yeni\s+siparis|siparis\s+(ver|olustur)\w*)\b", RegexOptions.Compiled);
    static readonly Regex NotNeed = new(@"\btaze\w*|\bgunluk\s+m[iu]|\b(nereden|kimden)\b|\bmisafir\s+olarak\b", RegexOptions.Compiled);
    /// <summary>Ürün listesi göstermeye değer mi: ürün adı (yazım hatası dahil), ürün grubu, kullanım amacı ya da öneri isteği olmalı. "altın kaç lira" için rastgele ürün listelenmez.</summary>
    public static bool WantsProducts(string message, IEnumerable<string> productNames)
    {
        string f = IntentRouter.Fold(message);
        var names = productNames.ToList();
        if (MentionsProduct(message, names)) return true;
        if (NotNeed.IsMatch(f)) return false;
        if (Recommend.IsMatch(f) && !Shipping.IsMatch(f) || Need.IsMatch(f)) return true;
        var roots = names.SelectMany(n => Regex.Split(IntentRouter.Fold(n.Split('(')[0]), "[^a-z0-9]+")).Where(w => w.Length >= 5).Distinct().ToArray();
        return ConversationAgent.HasWord(f, roots);
    }
    public static bool IsQuestion(string message) => Question.IsMatch(IntentRouter.Fold(message));

    /// <summary>Katalogdaki bir ürünün fiyatı, stoğu, tazeliği ya da alımı; veya ürün önerisi isteği.</summary>
    public static bool IsShopping(string message, IEnumerable<string> productNames)
    {
        string f = IntentRouter.Fold(message);
        // "200 liralık alsam kargo öder miyim" ürün önerisi değil kargo kuralıdır.
        if (Recommend.IsMatch(f) && !Shipping.IsMatch(f) || PriceFilter.IsMatch(f) && !Shipping.IsMatch(f)) return true;
        if (Topic.IsMatch(f) || !MentionsProduct(message, productNames)) return false;
        return Shop.IsMatch(f) || f.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 2;
    }

    // Birçok üründe geçen niteleyiciler tek başına ürün adı değildir ("ürünler ne kadar taze" → "Taze soğan" değil).
    static readonly HashSet<string> Qualifier = ["taze", "kuru", "kirmizi", "yesil", "beyaz", "siyah", "sari", "kara", "tatli", "eksi", "aci", "yerli", "demet", "paket", "dilim"];

    /// <summary>Mesajda ürün adı ("domates", "domatesin") geçiyor mu. Parantez içi birim bilgisi sayılmaz.</summary>
    public static bool MentionsProduct(string message, IEnumerable<string> productNames)
    {
        var words = Regex.Split(IntentRouter.Fold(message), "[^a-z0-9]+").Where(w => w.Length >= 3).ToList();
        return productNames.Any(n => Regex.Split(IntentRouter.Fold(n.Split('(')[0]), "[^a-z0-9]+").Where(w => w.Length >= 3 && !Qualifier.Contains(w)).Any(p =>
            words.Any(w => w == p || p.Length >= 4 && w.StartsWith(p, StringComparison.Ordinal) || w.Length <= p.Length + 3 && p.Length == 3 && w.StartsWith(p, StringComparison.Ordinal) && Regex.IsMatch(w[3..], "^(un|u|lar|lari|larin|in|i|a|e|ler|da|de)$"))));
    }

    // Manavda sık sorulan ama bu mağazanın kataloğunda olmayabilecek ürünler (katlanmış yazım → gösterim adı).
    static readonly (string Root, string Name)[] Produce =
    [
        ("kudret", "Kudret narı"), ("bamya", "Bamya"), ("mandalina", "Mandalina"), ("kivi", "Kivi"), ("nar", "Nar"), ("uzum", "Üzüm"), ("karpuz", "Karpuz"), ("kavun", "Kavun"), ("seftali", "Şeftali"),
        ("armut", "Armut"), ("limon", "Limon"), ("greyfurt", "Greyfurt"), ("kiraz", "Kiraz"), ("visne", "Vişne"), ("erik", "Erik"), ("incir", "İncir"), ("ayva", "Ayva"),
        ("avokado", "Avokado"), ("ananas", "Ananas"), ("kayisi", "Kayısı"), ("sogan", "Soğan"), ("sarimsak", "Sarımsak"), ("patlican", "Patlıcan"), ("kabak", "Kabak"),
        ("brokoli", "Brokoli"), ("karnabahar", "Karnabahar"), ("lahana", "Lahana"), ("ispanak", "Ispanak"), ("pirasa", "Pırasa"), ("mantar", "Mantar"),
        ("maydanoz", "Maydanoz"), ("dereotu", "Dereotu"), ("roka", "Roka"), ("marul", "Marul"), ("nane", "Nane"), ("fasulye", "Fasulye"), ("bezelye", "Bezelye"),
        ("enginar", "Enginar"), ("kereviz", "Kereviz"), ("turp", "Turp"), ("pancar", "Pancar"), ("mercimek", "Mercimek"), ("bulgur", "Bulgur"), ("pirinc", "Pirinç"),
        ("nohut", "Nohut"), ("ceviz", "Ceviz"), ("findik", "Fındık"), ("badem", "Badem"), ("zeytin", "Zeytin"), ("bal", "Bal"), ("yumurta", "Yumurta"),
    ];
    static readonly Regex Suffix = new(@"^(lar|ler)?(i|u|in|un|iniz|unuz|ni|nin|niz|yi|yu|ya|ye|a|e)?$", RegexOptions.Compiled);

    /// <summary>
    /// "Soğan var mı", "nar ne kadar": fiyat/stok sorusu katalogda olmayan bir ürünü soruyorsa ürünün adı (yoksa null).
    /// Site yazıları (tarif, mevsim yazısı) satılmayan ürünü anlatabilir; bu soruya "var" denmemesi için cevap katalogdan verilir.
    /// </summary>
    public static string? NotSold(string message, IReadOnlyCollection<string> productNames)
    {
        if (productNames.Count == 0) return null;
        string f = IntentRouter.Fold(message);
        if (!Shop.IsMatch(f) || Recommend.IsMatch(f) || Topic.IsMatch(f) || MentionsProduct(message, productNames)) return null;
        var words = Regex.Split(f, "[^a-z0-9]+").Where(w => w.Length >= 3).ToList();
        foreach (var (root, name) in Produce)
            if (words.Any(w => w.StartsWith(root, StringComparison.Ordinal) && Suffix.IsMatch(w[root.Length..]))) return name;
        return null;
    }

    static readonly Regex CatalogAsk = new(@"\b(hangi|neler|ne)\s+(urun|meyve|sebze)\w*\b|\b(urun|meyve|sebze)\w*\s+(neler|hangileri|listesi\w*)\b|\bneler\s+(sat\w*|var)\b|\bne\s+satiyor\w*\b|\b(tum|butun)\s+urun\w*\b", RegexOptions.Compiled);

    /// <summary>"Hangi ürünleriniz var", "neler satıyorsunuz": katalog listesi isteği (kargo, paketleme gibi kural sorusu değil).</summary>
    public static bool WantsCatalog(string message)
    {
        string f = IntentRouter.Fold(message);
        return CatalogAsk.IsMatch(f) && !Topic.IsMatch(f) && !Regex.IsMatch(f, @"\b(paket\w*|ambalaj\w*|iade\w*|kargo\w*|tazelik|garanti\w*|kisin|yazin|ilkbahar\w*|sonbahar\w*|bedava|ucretsiz)\b");
    }

    /// <summary>Katalog listesi cevabı: satıştaki ürün adları (birim bilgisi atılır).</summary>
    public static string CatalogReply(IEnumerable<string> productNames) =>
        "Satıştaki ürünlerimiz: " + string.Join(", ", productNames.Select(n => n.Split('(')[0].Trim())) + ". Fiyatını merak ettiğiniz ürünü yazabilirsiniz.";

    /// <summary>Satılmayan ürün cevabı: katalogdaki ürünler adlarıyla (birim bilgisi atılır) listelenir.</summary>
    public static string NotSoldReply(string name, IEnumerable<string> productNames) =>
        $"{name} şu an mağazamızda satılmıyor. Satıştaki ürünlerimiz: " + string.Join(", ", productNames.Select(n => n.Split('(')[0].Trim())) + ".";
}
