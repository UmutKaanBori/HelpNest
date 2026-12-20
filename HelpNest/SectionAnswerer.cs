using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>
/// Öğrenilen sayfalardan bölüm düzeyinde cevap. Müşterinin sorusu çoğu zaman sayfadaki başlığın kendisidir ("Ürünleri nasıl paketliyorsunuz?");
/// başlık ile altındaki cümleler ayrı ayrı arandığında bu bağ kaybolur. Burada soru; cümle, başlık, aynı bölümdeki komşu cümleler ve sayfa adıyla
/// birlikte karşılaştırılır. Cevap yalnızca mağazanın kendi cümlelerinden oluşur (metin üretilmez). Dil modeli kullanılmaz.
/// Mağaza sahibinin eklediği soru–cevaplar (store_faqs) da serbest metinle eşleştirilir.
/// </summary>
public static class SectionAnswerer
{
    public sealed record Hit(string Text, IReadOnlyList<KbSentence> Sentences, double Score, double Coverage, bool Strong, bool StoreRule = false)
    {
        /// <summary>Cevap bir tutar söylüyor mu ("En az sipariş tutarımız 100 TL").</summary>
        public bool HasAmount => MoneyS.IsMatch(Fold(Text));
    }
    public sealed record FaqHit(string Question, string Answer, double Score);

    // ---------- Sözcükler ----------
    // Müşteri dili ↔ mağaza dili. Kökler ASCII katlanmış öneklerdir; aynı satırdakiler birbirinin yerine geçer (biraz düşük ağırlıkla).
    static readonly string[][] Synonyms =
    [
        ["telefon", "eposta", "mail", "ulas", "iletisim", "numaraniz", "whatsapp"],
        ["haftasonu", "cumartesi", "pazar"],
        ["gelal", "gelip", "elden"],
        ["siparis", "alisveris", "sepet"],
        ["cevre", "donustur"],
        ["odeme", "odey", "oder"],
        ["gunluk", "her sabah", "taze"],
        ["meyve", "sebze", "urunler"],
        ["uzeri", "ustunde", "ustu", "asan", "fazla"],
        ["tedarik", "toptanci", "haldeki"],
        ["ariyor", "arar", "haber", "bildir"],
        ["duzenli", "haftalik", "abone"],
        ["yuklen", "yatar", "iade edil"],
        ["getir", "gonder", "yolla", "yollu", "teslim", "kargo", "dagit", "kurye"],
        ["calis", "acik", "kapali", "hizmet ver"],
        ["ucret", "para", "fiyat", "bedel", "tl", "lira", "tutar"],
        ["bedava", "ucretsiz", "beles", "parasiz"],
        ["minimum", "en az", "alt limit"],
        ["uye", "giris", "misafir", "kayit"],
        ["kurumsal", "sirket", "ofis", "isyeri", "toplu", "firma"],
        ["kuruldu", "kurulan", "kurulus", "hakkimizda", "kimsiniz", "tanitim"],
        ["poset", "naylon", "plastik"],
        ["paket", "ambalaj", "kutu"],
        ["cek", "kart"],
        ["saklan", "saklay", "sakla", "muhafaza", "dayan", "tazeligini koru", "tuket"],
        ["degistir", "degisiklik", "guncelle", "duzelt", "ekle", "cikar", "sonradan"],
        ["degisim", "takas"],
        ["ezik", "curuk", "bozuk", "bozul", "hasar", "kirik", "kuflu", "sorunlu", "kalite"],
        ["fotograf", "gorsel", "resim"],
        ["iade", "geri odeme", "geri ver"],
        ["bulunam", "yoksam", "olmaz", "evde", "kimse"],
        ["nerede", "neresi", "konum", "adres"],
        ["satiy", "satil", "satis", "satma", "sunuyor"],
        ["taksit", "vade"],
        ["kisisel veri", "gizlilik", "kvkk", "veriler"],
    ];
    // Konu taşımayan sözcükler: yardımcı fiiller, soru ve nezaket sözcükleri. Soruda geçmeleri cevabın kapsamını düşürmez.
    static readonly HashSet<string> Empty =
    [
        "acaba", "ama", "bana", "bir", "biz", "bizim", "bu", "cok", "da", "daha", "de", "en", "evet", "gibi", "hangi", "hangisi", "hani", "her", "icin", "ile", "ise", "iste",
        "kac", "kadar", "kim", "lutfen", "merhaba", "mi", "mu", "mıdır", "midir", "mudur", "ne", "neden", "nedir", "neler", "nelerdir", "nasil", "niye", "o", "ben", "benim", "siz", "sizin", "size", "sizi", "sey", "seyi",
        "su", "ve", "veya", "ya", "var", "yok", "zaman", "lazim", "gerek", "gerekli", "gerekir", "gerekiyor", "hakkinda", "bilgi", "konu", "ilgili", "selam", "tum", "hic", "kendi", "musteri", "musunuz", "misiniz", "miyim", "muyum",
        "olur", "olurmu", "oluyor", "olacak", "lan", "abi", "hocam", "peki", "simdi", "su", "an", "bugun", "yarin", "kosul", "kosullari", "kural", "kurallari", "politikaniz", "politika", "politikasi", "sartlari", "sart", "suresi", "sure", "gun", "gunler", "gunu", "gunde", "saat", "saatler", "saatlerde", "saatleri", "nereye", "nereden", "nerden", "kacta", "kaca", "kacinci", "lira", "liralik", "tl", "lirayi", "yerde", "sizde", "sizden", "olarak", "olsa", "ben", "bunu", "bunlar", "onu", "sadece", "hala", "adet", "tane",
    ];
    static readonly Regex EmptyVerb = new(
        @"^(?!alman)(gel|gelir|geliyor\w*|yap|yapi|ed|et|at|ata|gec|koy|dusun|edi|ede|edebil|ol|al|alin|ali|ver|veri|ist|iste|isti|kullan|bul|soyle|anlat|ogren|bil|bak|gor|cikar|mumkun|lazim|gerek)(ma|me|il|in|iyor|uyor|abil|ebil|mak|mek|ir|er|ar|ur|sa|se|di|du|ti|malı|mali|meli|acak|ecek|yor|alim|elim|eyim|ayim|sem|sam|rsem|rsam|rim|iriz|iyoruz|diniz|diniz)\w*$", RegexOptions.Compiled);
    static readonly Regex WordSplit = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    static string Fold(string s) => Regex.Replace(IntentRouter.Fold(s.Replace('’', '\'')), @"\be\s?-?\s?posta", "eposta").Replace("e-mail", "mail").Replace("hafta sonu", "haftasonu").Replace("gel-al", "gelal").Replace("gel al ", "gelal ").Replace("hakkinizda", "hakkimizda");
    // Müşterinin kalıbı → mağaza sayfalarının kalıbı. Yalnızca arama için kullanılır; cevap metnini değiştirmez.
    static readonly (Regex From, string To)[] Phrases =
    [
        (new(@"\b(alt\s+limit\w*|en\s+az|en\s+dusuk|min)\b(?=.*\b(kac|tutar\w*|lira\w*|tl|siparis\w*|alisveris\w*)\b)|\balt\s+limit\w*", RegexOptions.Compiled), "minimum siparis tutari"),
        (new(@"\b(kisisel\s+(veri|bilgi)\w*|verilerim\w*)", RegexOptions.Compiled), "gizlilik kvkk"),
        (new(@"\bis\s*yeri\w*", RegexOptions.Compiled), "ofis"),
        (new(@"\b(dukkan|magaza|yerinize|subeniz|size)\w*\s+gelip\s+(\w+\s+)?al\w*|\bgelip\s+(\w+\s+)?al\w*|\bgel\s+al\b|\belden\s+(al|teslim)\w*", RegexOptions.Compiled), "gelal"),
        (new(@"\b(dukkan|sube)", RegexOptions.Compiled), "magaza"),
        (new(@"\bkapi\w*\s+(onune\s+)?birak\w*", RegexOptions.Compiled), "kapiya birakmamizi"),
        (new(@"\b(nakit|pesin|elden\s+ode)\w*(\s+ode\w*)?", RegexOptions.Compiled), "kapida odeme"),
        (new(@"\b(e\s*-?\s*)?fatura\w*\s+(kes|duzenle|cikar)\w*", RegexOptions.Compiled), "fatura duzenlenir"),
        (new(@"\bkart\s+(numara|bilgi)\w*(\s+(siz|kayit)\w*)?(\s+(kal|sakla|tut)\w*)?", RegexOptions.Compiled), "kart bilgisi saklanmaz"),
        (new(@"\b(?:(?:magaza\w*|musteri\s+hizmetleri\w*)\s+)?iletisim\s+bilgi\w*(?:\s+(?:ver|paylas|gonder|al)\w*)?\b", RegexOptions.Compiled), "iletisim"),
        (new(@"\b(destek\s+hatt\w*|cagri\s+merkez\w*|musteri\s+temsilcisi\s+numara\w*)", RegexOptions.Compiled), "musteri hizmetleri iletisim"),
        (new(@"\b(?:dogum\s+gun\w*\s+icin\s+karta\s+(?:bir\s+sey\s+)?yaz\w*|hediye\s+olarak\s+gonder\w*\s+not\s+(?:dus|yaz|ekle)\w*)\b", RegexOptions.Compiled), "hediye notu"),
        (new(@"\b(ambalaj\w*|paket\w*)\s+cevre\s+dostu\b", RegexOptions.Compiled), "geri donusturulebilir ambalaj"),
        (new(@"\b\d+\s*(tl|lira)\w*\s*(lik|luk)?\s+(siparis|alisveris)\w*", RegexOptions.Compiled), "minimum siparis tutari"),
        (new(@"\bsepet\w*\s+\d+\s*(tl|lira)\w*", RegexOptions.Compiled), "minimum siparis tutari"),
        (new(@"\biade\s+hakk\w*(.*\b(bit|dol|gec)\w*)?", RegexOptions.Compiled), "iade kac saat icinde"),
        (new(@"\b((firma|sirket|magaza|isletme)\w*\s+)?(ne\s+zaman\w*|kac\s+yil\w*|hangi\s+yil\w*|kac\s+sene\w*)\s+(\w+\s+)?(acil|kurul|basla|beri)\w*", RegexOptions.Compiled), "kuruldunuz"),
        (new(@"\bkac\s+(yil|sene)(dir|dan)\w*(\s+\w+)*", RegexOptions.Compiled), "kuruldunuz"),
        (new(@"\b(nereden|nerden|kimden)\s+(al|gel|temin|tedarik)\w*", RegexOptions.Compiled), "tedarikci"),
        (new(@"\bkart(la|\s+ile)\b", RegexOptions.Compiled), "kredi karti ile"),
        (new(@"\bkapiyi\s+(ac(a)?ma\w*)|\bevde\s+(olma\w*|yok\w*|bulunama\w*|degil\w*)(\s+isem)?|\bkimse\s+(yok\w*|olma\w*)", RegexOptions.Compiled), "adreste bulunamazsa"),
        (new(@"\b(yanlis|hatali)\s+adres\w*(\s+(yaz|gir|ver)\w*)?|\badres\w*\s+(yanlis|hatali)\s+\w+", RegexOptions.Compiled), "adresi guncelle"),
        (new(@"\b(nereye|nasil|ne\s+zaman|hesab\w*)\s+(yat|gec|don)(ar|ir|er|iyor|acak|ecek)\w*", RegexOptions.Compiled), "geri yuklenir"),
    ];
    static readonly Regex ClockTime = new(@"\b(sabah|ogle\w*|aksam\w*|gece)\b|\bsaat\s+\d|\b\d{1,2}([.:]\d{2})?\s*'?\s*(de|da|te|ta|den|dan|ten|tan)\b", RegexOptions.Compiled);
    static readonly Regex DeliveryVerb = new(@"\b(teslim\w*|getir\w*|gonder\w*|kurye\w*|kargo\w*|gel(ir|iyor|se|ebilir)\w*)\b", RegexOptions.Compiled);
    static string Rewrite(string fq)
    {
        if (KnowledgeRouting.IsFreshReturnShippingQuestion(fq)) return "bozulmus taze urunu geri gondermeniz";
        if (DamageSafeDelivery.IsMatch(fq)) return "urunleri nasil paketliyorsunuz";
        foreach (var (from, to) in Phrases) fq = from.Replace(fq, to);
        // "Akşam 8'de teslim edebilir misiniz": teslimat saat aralıkları sorusu.
        if (ClockTime.IsMatch(fq) && fq.Contains("musteri hizmet", StringComparison.Ordinal)) return "musteri hizmetleri hangi saatlerde";
        return ClockTime.IsMatch(fq) && DeliveryVerb.IsMatch(fq) ? "teslimat saat araliklari hangi saatlerde" : fq;
    }

    static readonly Regex DamageSafeDelivery = new(@"\bezilme(?:sin|meleri|mesi)\b.*\bnasil\s+(yoll[au]|gonder|paketle)\w*", RegexOptions.Compiled);

    static List<string> Words(string folded) => WordSplit.Split(folded).Where(w => w.Length >= 2).ToList();

    /// <summary>Sorunun konu taşıyan sözcükleri (tekrarsız, sırası korunur).</summary>
    public static List<string> Topical(string question) =>
        Words(Rewrite(Fold(question))).Where(w => !Empty.Contains(w) && !EmptyVerb.IsMatch(w) && !Regex.IsMatch(w, @"^(\d+(de|da|te|ta)?|lira\w*)$")).Distinct().ToList();

    /// <summary>Aynı kök mü: ortak önek en az 5 harf ya da kısa sözcük (≥ 3) diğerinin öneki ve kalan kısım bir Türkçe ek ("kutu" ↔ "kutularda" evet, "kuru" ↔ "kuruldu" hayır).</summary>
    static bool SameRoot(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length), i = 0;
        while (i < n && a[i] == b[i]) i++;
        if (a.StartsWith("hakkimizda", StringComparison.Ordinal) || b.StartsWith("hakkimizda", StringComparison.Ordinal)) return i >= 8;   // "cayma hakkı" ile karışmasın
        // Kişi/meslek adı kökün kendisi değildir: "yazılımcı" ↔ "yazılır", "kurucu" ↔ "kuruldu".
        if (Agent.IsMatch(a) != Agent.IsMatch(b)) return false;
        if (i >= 5) return true;
        string lng = a.Length > b.Length ? a : b;
        // "-le" eki ünlüden sonra "-yle" olur: "hava" ↔ "havale" aynı sözcük değildir.
        if (i == n && n < lng.Length && "aeiou".Contains(lng[n - 1]) && Regex.IsMatch(lng[n..], "^l[ae]($|[^r])")) return false;
        if (i == n && n >= 3) return (n > 3 || lng.Length <= 6) && Inflection.IsMatch(lng[n..]);
        // Ünsüz yumuşaması: "renk" ↔ "rengi", "kitap" ↔ "kitabı"
        if (n < 4 || i != n - 1 || a.Length == b.Length) return false;
        return ((a.Length < b.Length ? a : b)[i], lng[i]) is ('k', 'g') or ('p', 'b') or ('t', 'd') or ('c', 'c');
    }
    static readonly Regex Agent = new(@"^(yazilimci|kurucu|satici|uretici|yatirimci|tedarikci)", RegexOptions.Compiled);
    static readonly Regex Inflection = new(@"^($|l[ae]r|[dt][ae]|n?[iu]n|s?[iu]($|n|y|m)|y?[iuae]($|n|m|y|s)|l[iu]($|k)|l[ae]($|r)|yl[ae]|[mn]($|[iu])|s[iu]z|niz|nuz|miz|muz)", RegexOptions.Compiled);
    /// <summary>Eş anlamlı listesi elle seçilmiş köklerdir: metindeki sözcük bu kökle başlıyorsa eşleşir (çok kısa köklerde ek denetimi sürer).</summary>
    static bool HasSynonym(HashSet<string> words, string folded, string stem) => stem.Contains(' ') ? folded.Contains(stem, StringComparison.Ordinal)
        : stem.Length <= 3 ? words.Any(w => SameRoot(w, stem)) : words.Any(w => w.StartsWith(stem, StringComparison.Ordinal));

    static bool HasTerm(HashSet<string> words, string folded, string term) => term.Contains(' ') ? folded.Contains(term, StringComparison.Ordinal) : words.Any(w => SameRoot(w, term));
    static string[] SynonymsOf(string word) => Synonyms.Where(g => g.Any(s => !s.Contains(' ') && (word.StartsWith(s, StringComparison.Ordinal) || s.StartsWith(word, StringComparison.Ordinal) && word.Length >= 4))).SelectMany(g => g).Distinct().ToArray();

    // ---------- Yer adı ----------
    static readonly HashSet<string> Places =
    [
        "adana", "adiyaman", "afyon", "agri", "aksaray", "amasya", "ankara", "antalya", "ardahan", "artvin", "aydin", "balikesir", "bartin", "batman", "bayburt", "bilecik", "bingol", "bitlis", "bolu", "burdur", "bursa",
        "canakkale", "cankiri", "corum", "denizli", "diyarbakir", "duzce", "edirne", "elazig", "erzincan", "erzurum", "eskisehir", "gaziantep", "antep", "giresun", "gumushane", "hakkari", "hatay", "igdir", "isparta", "istanbul",
        "izmir", "karabuk", "karaman", "kars", "kastamonu", "kayseri", "kirikkale", "kirklareli", "kirsehir", "kilis", "kocaeli", "izmit", "konya", "kutahya", "malatya", "manisa", "mardin", "mersin", "mugla", "nevsehir", "nigde", "ordu",
        "osmaniye", "rize", "sakarya", "samsun", "siirt", "sinop", "sivas", "sanliurfa", "urfa", "sirnak", "tekirdag", "tokat", "trabzon", "tunceli", "usak", "yalova", "yozgat", "zonguldak",
        "adalar", "arnavutkoy", "atasehir", "avcilar", "bagcilar", "bahcelievler", "bakirkoy", "basaksehir", "bayrampasa", "besiktas", "beykoz", "beylikduzu", "beyoglu", "buyukcekmece", "catalca", "cekmekoy", "esenler", "esenyurt",
        "eyup", "fatih", "gaziosmanpasa", "gungoren", "kadikoy", "kagithane", "kartal", "kucukcekmece", "maltepe", "pendik", "sancaktepe", "sariyer", "silivri", "sultanbeyli", "sultangazi", "sile", "sisli", "tuzla", "umraniye", "uskudar", "zeytinburnu",
        "bodrum", "alanya", "fethiye", "cankaya", "bornova", "karsiyaka", "taksim", "levent", "bostanci",
    ];
    static string? PlaceIn(string word) => Places.FirstOrDefault(p => word.StartsWith(p, StringComparison.Ordinal) && word.Length - p.Length <= 5 && PlaceSuffix.IsMatch(word[p.Length..]));   // "silerim" Şile değildir
    static readonly Regex PlaceSuffix = new(@"^(|y?[aeiu]|[dt][ae]n?|n?[iu]n|y?l[ae]|l[iu]|l[iu]y[iu]m|m[iu]|[dt][ae]y[iu]m)$", RegexOptions.Compiled);
    static readonly Regex DeliverCue = new(@"\b(getir\w*|gonder\w*|yoll[au]\w*|teslim\w*|kargo\w*|gel(ir|iyor|en)\w*|servis\w*|hizmet\w*|dagit\w*|siparis\w*|var\s+mi)\b", RegexOptions.Compiled);
    static readonly Regex RegionQuestion = new(@"\b(nere(ye|lere)|hangi\s+(il|ilce|semt|bolge|sehir|yer)\w*|teslimat\s+(ilce|bolge|alan|yer)\w*)\b", RegexOptions.Compiled);

    // ---------- Dizin ----------
    sealed record Section(string Page, string Heading, string Url, int PageNo, List<KbSentence> Sentences, HashSet<string> HeadWords, HashSet<string> PageWords, List<(HashSet<string> Words, string Folded)> Body, string FoldedHead);
    sealed class Index
    {
        public required List<Section> Sections;
        public required Dictionary<string, float[]> Vectors;
        public EmbeddingModel? Embedding;
        public double Weight(string term, string[] syn)
        {
            int df = Sections.Count(s => HasTerm(s.HeadWords, s.FoldedHead, term) || s.Body.Any(b => HasTerm(b.Words, b.Folded, term)));
            // Mağaza metninde hiç geçmeyen ve eş anlamlısı da olmayan sözcük sorunun asıl konusudur; en yüksek ağırlığı alır ve kapsamı düşürür.
            return df == 0 ? syn.Length > 0 ? 1.4 : 3.2 : Math.Log(1 + (Sections.Count + 1.0) / (1 + df));
        }
    }
    static readonly ConcurrentDictionary<string, Index> Cache = new();

    static Index? Build(SqliteConnection db, long store, string root)
    {
        var chunks = KnowledgeService.Chunks(db, store);
        if (chunks.Count == 0) return null;
        var emb = EmbeddingModel.TryLoad(root, out _);
        string key = KnowledgeService.ContentKey(store, chunks) + ":" + (emb?.Version ?? "bm25");
        if (Cache.TryGetValue(key, out var hit)) return hit;
        var sections = new List<Section>();
        var texts = new List<string>();
        foreach (var group in chunks.GroupBy(c => (c.Title, c.Page, c.Url)))
        {
            var sentences = KnowledgeService.SplitSentences(group.Select(c => (c.Title, c.Page, c.Text, c.Url)));
            if (sentences.Count == 0) continue;
            int cut = group.Key.Url != "" ? group.Key.Title.IndexOf(" — ", StringComparison.Ordinal) : -1;
            string page = cut > 0 ? group.Key.Title[..cut] : group.Key.Title, head = cut > 0 ? group.Key.Title[(cut + 3)..] : group.Key.Title;
            sections.Add(new(page, head, group.Key.Url, group.Key.Page, sentences, Words(Fold(head)).ToHashSet(), Words(Fold(page)).ToHashSet(),
                sentences.Select(s => (Words(Fold(s.Text)).ToHashSet(), Fold(s.Text))).ToList(), Fold(head)));
            texts.Add(head);
            foreach (var s in sentences) { texts.Add(s.Text); texts.Add(head + ": " + s.Text); }
        }
        if (sections.Count == 0) return null;
        var index = new Index { Sections = sections, Embedding = emb, Vectors = emb == null ? [] : KnowledgeService.VectorsFor(db, store, texts.Distinct().ToList(), emb) };
        if (Cache.Count > 200) Cache.Clear();
        Cache[key] = index;
        return index;
    }
    /// <summary>Sayfalar öğrenildikten sonra arka planda çağrılır; ilk müşteri sorusu dizinin kurulmasını beklemez.</summary>
    public static void Warm(SqliteConnection db, long store, string root) => Build(db, store, root);

    static double Sem(double cos) => Math.Clamp((cos - 0.78) / 0.14, 0, 1);

    // ---------- Soru türü ----------
    static readonly Regex MoneyQ = new(@"\b(kac\s+(tl|lira|para)\w*|ucret\w*|ne\s+kadar\s*$|bedel\w*|tutar\w*)\b", RegexOptions.Compiled);
    static readonly Regex MoneyS = new(@"\d\s*(tl|lira)\b", RegexOptions.Compiled);
    static readonly Regex DayQ = new(@"\b(hangi\s+gun\w*|pazar\w*|cumartesi\w*|hafta\s*(sonu|ici)\w*|bayram\w*|tatil\w*)\b", RegexOptions.Compiled);
    static readonly Regex DayS = new(@"\b(pazartesi\w*|cumartesi\w*|pazar|hafta\s*(sonu|ici)|bayram\w*|tatil\w*)\b", RegexOptions.Compiled);
    static readonly Regex NegativeOnly = new(@"\b(bulunmuyor|yok|yapilmaz|vermiyoruz|kullanilamiyor)\b", RegexOptions.Compiled);
    // İletişim sorusu: "telefonla arar" değil, ulaşma yolu (adres, numara, "ulaşabilirsiniz") söyleyen cümle.
    static readonly Regex ContactQ = new(@"\b(telefon\s*numara\w*|telefonunuz|numaraniz|eposta\w*|mail\w*|iletisim\w*|(size|sizinle|sizlere)\s+(\w+\s+)?(ulas|iletisim|yaz)\w*)\b", RegexOptions.Compiled);
    static readonly Regex ContactS = new(@"@|\b0?\d{3}\s?\d{3}\s?\d{2}\s?\d{2}\b|ulasabilirsiniz", RegexOptions.Compiled);
    static readonly Regex CourierContactQ = new(@"\bkurye\w*\b.*\b(numara\w*|telefon\w*|nasil\s+(ara|ulas)\w*)\b", RegexOptions.Compiled);
    static readonly Regex PublishedContact = new(@"\b[\w.+-]+@[\w.-]+\.\w{2,}\b|\b(?:\+?90\s*|0)?\d{3}[- .]?\d{3}[- .]?\d{2}[- .]?\d{2}\b", RegexOptions.Compiled);
    static readonly Regex DigitDuration = new(@"\d\s*(gun|saat|hafta|dakika|is gunu)", RegexOptions.Compiled);
    static readonly Regex PurposeQ = new(@"\b(nasil|neden|niye|nicin|ne\s+icin|kullan\w*|amac\w*)\b", RegexOptions.Compiled);
    static readonly Regex PurposeS = new(@"^amac\b|\bamaciyla\b", RegexOptions.Compiled);
    static readonly Regex FreshQ = new(@"\btaze\w*\s+m[iu]|\bne\s+kadar\s+taze|\bgunluk\s+m[iu]", RegexOptions.Compiled);
    static readonly Regex FreshS = new(@"\b(her\s+sabah|gunluk|hasat\w*|ayni\s+gun\s+paket\w*)", RegexOptions.Compiled);
    static readonly Regex WhereQ = new(@"\b(magaza|adres|yer|merkez|depo)\w*\s+(\w+\s+)?(nerede|neresi|hangi\s+(semt|ilce|il)\w*)", RegexOptions.Compiled);
    static readonly Regex ListQ = new(@"\b(hangi|neler|nelerdir|nedir|nasil)\b", RegexOptions.Compiled);

    static readonly Regex MinimumS = new(@"\b(en\s+az|minimum)\s+(siparis|alisveris)", RegexOptions.Compiled);

    static double KindBias(string fq, PolicyAnswerer.InfoKind kind, KbSentence s, string folded)
    {
        double d = 0;
        if (kind != PolicyAnswerer.InfoKind.None) d += PolicyAnswerer.HasMarker(kind, s.Text) ? DigitDuration.IsMatch(folded) ? 0.15 : 0.12 : -0.04;
        if (ContactQ.IsMatch(fq)) d += ContactS.IsMatch(folded) ? 0.25 : -0.15;
        // "En az ne kadarlık alışveriş": alt sınırı söyleyen cümle; aynı bölümdeki kargo ücreti değil.
        if (fq.Contains("minimum siparis", StringComparison.Ordinal) && MinimumS.IsMatch(folded)) d += 0.20;
        if (MoneyQ.IsMatch(fq)) d += MoneyS.IsMatch(folded) ? 0.10 : -0.04;
        // "Teslimat kaç günde": "Teslimden itibaren 48 saat içinde iade…" teslim süresi değil, iade süresidir.
        if (kind == PolicyAnswerer.InfoKind.Duration && !fq.Contains("iade", StringComparison.Ordinal) && folded.Contains("iade", StringComparison.Ordinal)) d -= 0.25;
        // "Verilerimi nasıl / neden kullanıyorsunuz": aydınlatma metninin amacı söyleyen cümlesi.
        if (PolicyAnswerer.IsPrivacyQuestion(fq) && PurposeQ.IsMatch(fq) && PurposeS.IsMatch(folded)) d += 0.25;
        // "Mağazanız nerede": yer adı söyleyen cümle.
        if (WhereQ.IsMatch(fq)) d += Words(folded).Any(w => PlaceIn(w) != null) ? 0.25 : -0.10;
        // "Sebzeler taze mi": tedarik/hasat düzenini söyleyen cümle; "taze ürünlerde değişim yapılmaz" değil.
        if (FreshQ.IsMatch(fq)) d += FreshS.IsMatch(folded) ? 0.20 : folded.Contains("degisim", StringComparison.Ordinal) || folded.Contains("iade", StringComparison.Ordinal) ? -0.30 : 0;
        // Gün/süre sorusuna ücret cümlesi cevap değildir ("kargo hangi günler geliyor").
        if ((DayQ.IsMatch(fq) || kind != PolicyAnswerer.InfoKind.None) && !MoneyQ.IsMatch(fq) && MoneyS.IsMatch(folded)) d -= 0.15;
        if (DayQ.IsMatch(fq)) d += DayS.IsMatch(folded) ? 0.18 : -0.08;
        // "Hangi ödeme yöntemleri var?" sorusunda neyin olmadığı değil ne olduğu öne gelir.
        if (ListQ.IsMatch(fq) && kind == PolicyAnswerer.InfoKind.None && NegativeOnly.IsMatch(folded)) d -= 0.08;
        return d;
    }

    /// <summary>Soruyu cevaplayan bölüm cümleleri; yeterince örtüşen bölüm yoksa null (çağıran tahmin etmez).</summary>
    public static Hit? Find(SqliteConnection db, long store, string question, string root) => Find(db, store, question, root, out _);
    /// <param name="coverage">En iyi bölümün soruyu karşılama oranı; cevap verilmese de bildirilir.</param>
    public static Hit? Find(SqliteConnection db, long store, string question, string root, out double coverage)
    {
        coverage = 0;
        var index = Build(db, store, root);
        if (index == null) return null;
        string fq = Rewrite(Fold(question));
        bool privacyQ = PolicyAnswerer.IsPrivacyQuestion(fq);
        bool courierContact = CourierContactQ.IsMatch(fq);
        if (Region(index, fq) is { } region) return region;
        if (CouponCue.IsMatch(fq) || CodeIn(question).Count > 0)
        {
            var coupon = Coupon(index, question, fq, out bool foreign);
            if (coupon != null || foreign) return coupon;
        }
        var terms = Topical(question);
        if (terms.Count == 0) return null;
        var syn = terms.ToDictionary(t => t, SynonymsOf);
        var weights = terms.ToDictionary(t => t, t => index.Weight(t, syn[t]));
        double total = weights.Values.Sum();
        var kind = PolicyAnswerer.KindOf(fq);
        float[]? qv = index.Embedding?.Embed(question, query: true);
        float[]? qr = qv != null && fq != Fold(question) ? index.Embedding!.Embed(fq, query: true) : null;   // mağaza diline çevrilmiş soru da anlamca karşılaştırılır
        double Cos(string text) => qv != null && index.Vectors.TryGetValue(text, out var v) ? Math.Max(EmbeddingModel.Cosine(qv, v), qr == null ? 0 : EmbeddingModel.Cosine(qr, v)) : 0;

        double Match(HashSet<string> words, string folded, string term) =>
            HasTerm(words, folded, term) ? 1 : syn[term].Any(x => HasSynonym(words, folded, x)) ? 0.8 : 0;

        (Section Sec, int At, double Score, double Cov, double HeadCov)? best = null;
        var all = new List<(Section Sec, int At, double Score)>();
        foreach (var sec in index.Sections)
        {
            if (!privacyQ && PolicyAnswerer.IsPrivacySentence(sec.Sentences[0])) continue;
            bool intro = sec.Heading == sec.Page;
            var head = terms.ToDictionary(t => t, t => Math.Max(Match(sec.HeadWords, sec.FoldedHead, t), intro ? Match(sec.PageWords, "", t) : 0));
            double headCov = terms.Sum(t => weights[t] * head[t]) / total;
            double headSem = Sem(Cos(sec.Heading));
            for (int i = 0; i < sec.Sentences.Count; i++)
            {
                var (words, folded) = sec.Body[i];
                if (folded.StartsWith("bu sayfadaki bilgiler", StringComparison.Ordinal)) continue;   // sayfa hakkında not, müşteriye cevap değil
                double cov = 0;
                foreach (var t in terms)
                {
                    double m = Math.Max(Match(words, folded, t), 0.95 * head[t]);
                    if (m < 0.5) m = Math.Max(m, 0.6 * Match(sec.PageWords, "", t));
                    if (m < 0.5) m = Math.Max(m, 0.5 * sec.Body.Max(b => Match(b.Words, b.Folded, t)));
                    cov += weights[t] * m;
                }
                cov /= total;
                string text = sec.Sentences[i].Text;
                if (courierContact && (!folded.Contains("kurye", StringComparison.Ordinal) || !PublishedContact.IsMatch(text))) continue;
                // Anlam modeli kurulu değilse (dosya git dışıdır) başlık örtüşmesi onun yerini tutar.
                double sem = qv == null ? Math.Max(0.85 * cov, Math.Min(1, 1.05 * headCov)) : Math.Max(Sem(Cos(text)), Math.Max(Sem(Cos(sec.Heading + ": " + text)), 0.9 * headSem));
                double score = 0.55 * cov + 0.45 * sem + KindBias(fq, kind, sec.Sentences[i], folded) + (sec.Url != "" ? 0.02 : 0) - 0.004 * i;
                all.Add((sec, i, score));
                if (best == null || score > best.Value.Score) best = (sec, i, score, cov, headCov);
            }
        }
        if (best is not { } b0) return null;
        coverage = b0.Cov;
        // Güven: konu sözcüklerinin çoğu karşılanmalı. Yalnızca anlam benzerliği yetmez (ilgisiz soruda da yüksek çıkabilir).
        // "Havuç suyu tarifi": içinde havuç geçen başka bir tarif cevap değildir; tarif istenen şeyin adı sayfa başlığında olmalı.
        if (terms.Any(t => t.StartsWith("tarif", StringComparison.Ordinal)) && !terms.Where(t => !t.StartsWith("tarif", StringComparison.Ordinal)).All(t => HasTerm(b0.Sec.PageWords, "", t)))
        { coverage = 0; return null; }   // kapsam sıfırlanır ki cümle araması da aynı tarifi cevap diye vermesin
        if (b0.Cov < 0.62 || b0.Score < 0.60) return null;
        var picked = Pick(b0.Sec, b0.At, b0.HeadCov, all.Where(x => x.Sec == b0.Sec).ToDictionary(x => x.At, x => x.Score));
        return new(string.Join(" ", picked.Select(s => s.Text)), picked, b0.Score, b0.Cov, b0.Cov >= 0.74 && b0.Score >= 0.70);
    }

    /// <summary>Soru bölümün başlığına denk geliyorsa bölümün kendisi, değilse en iyi cümle (ve ona yakın puanlı komşusu). En fazla 3 cümle.</summary>
    static List<KbSentence> Pick(Section sec, int at, double headCov, Dictionary<int, double> scores)
    {
        bool wholeTopic = headCov >= 0.70;
        double margin = wholeTopic ? 0.16 : 0.05;
        int max = wholeTopic ? 3 : 2;
        var chosen = scores.Where(p => p.Value >= scores[at] - margin).OrderByDescending(p => p.Value).Take(max).Select(p => p.Key).ToHashSet();
        chosen.Add(at);
        var list = new List<KbSentence>(); int length = 0;
        foreach (int i in chosen.OrderBy(i => i == at ? 0 : 1).ThenByDescending(i => scores[i]))
        {
            if (list.Count > 0 && length + sec.Sentences[i].Text.Length > 420) continue;
            list.Add(sec.Sentences[i]); length += sec.Sentences[i].Text.Length;
        }
        return list.OrderBy(s => sec.Sentences.IndexOf(s)).ToList();
    }

    /// <summary>"Ankara'ya gönderiyor musunuz", "nerelere gönderiyorsunuz": mağazanın teslimat bölgesini sayan bölüm. Yer bölgede yazmasa da cevap bölgenin kendisidir.</summary>
    static Hit? Region(Index index, string fq)
    {
        var words = Words(fq);
        bool place = words.Any(w => PlaceIn(w) != null) && DeliverCue.IsMatch(fq);
        if (!place && !(RegionQuestion.IsMatch(fq) && Regex.IsMatch(fq, @"\b(getir|gonder|yoll[au]|teslim|kargo|servis|dagit)\w*"))) return null;
        if (Regex.IsMatch(fq, @"\b(yurt\s*disi\w*|iade\w*|fatura\w*|iptal\w*|para\w*)\b")) return null;
        foreach (var sec in index.Sections)
        {
            if (PolicyAnswerer.IsPrivacySentence(sec.Sentences[0])) continue;
            int at = sec.Body.FindIndex(b => b.Words.Count(w => PlaceIn(w) != null) >= 2 && b.Words.Any(w => w.StartsWith("teslim", StringComparison.Ordinal) || w.StartsWith("gonder", StringComparison.Ordinal) || w.StartsWith("kargo", StringComparison.Ordinal)));
            if (at < 0) continue;
            var list = new List<KbSentence> { sec.Sentences[at] };
            if (at + 1 < sec.Sentences.Count && sec.Body[at + 1].Words.Any(w => w.StartsWith("adres", StringComparison.Ordinal) || w.StartsWith("gonder", StringComparison.Ordinal) || w.StartsWith("bolge", StringComparison.Ordinal))) list.Add(sec.Sentences[at + 1]);
            return new(string.Join(" ", list.Select(s => s.Text)), list, 0.9, 1, true);
        }
        return null;
    }

    // ---------- Kupon ----------
    // Kupon kodu ve koşulu mağaza kuralıdır (SiteKnowledge.CouponPolicy); ürün indirimi değildir.
    static readonly Regex CouponCue = new(@"\b(kupon\w*|kampanya\w*|promosyon\w*|indirim\s+(kod|cek)\w*)\b", RegexOptions.Compiled);
    static readonly Regex CouponWord = new(@"^(kupon|kampanya|promosyon|indirim|kod|cek|gecerli|aktif|guncel|sepet|siparis|alisveris|magaza|kullan|yaz|gir|ekle|uygula|ayni|birden|fazla|iki|tek|kere|kez|defa|tekrar|alabil|yari|yarar|isliyor|calis|paylas|verir|varsa)", RegexOptions.Compiled);
    static readonly Regex CodeToken = new(@"\b(?=[\p{L}]*\d)[\p{L}]{3,}\d{1,3}\b", RegexOptions.Compiled);
    static readonly Regex CouponLimitQ = new(@"\b(kac\s+(kere|kez|defa)|tekrar|birden\s+(fazla|cok)|iki\w*|ayni\s+(anda|siparis\w*)|birlikte)\b", RegexOptions.Compiled);
    static readonly Regex CouponLimitS = new(@"\b(bir\s+kez|tek\s+kupon|bir\s+kere)\b", RegexOptions.Compiled);
    static readonly Regex CouponWhereQ = new(@"\b(nere\w*|nasil)\b", RegexOptions.Compiled);
    static readonly Regex CouponWhereS = new(@"\b(alanina|kutusuna|yazmaniz|girmeniz|yazin|girin)\b", RegexOptions.Compiled);
    static List<string> CodeIn(string text) => CodeToken.Matches(text).Select(m => IntentRouter.Fold(m.Value)).ToList();

    /// <summary>"Kupon var mı", "KAL30 geçerli mi", "kuponu nereye yazacağım": kuponları anlatan bölümün kendi cümleleri.</summary>
    /// <param name="foreign">Sorulan kod mağazada yok; başka bir cümle cevap olarak verilmemeli.</param>
    static Hit? Coupon(Index index, string question, string fq, out bool foreign)
    {
        foreign = false;
        var sec = index.Sections.FirstOrDefault(s => s.Url != "" && s.Sentences.Any(x => Fold(x.Text).Contains("kupon", StringComparison.Ordinal) && CodeIn(x.Text).Count > 0));
        if (sec == null) return null;
        Hit Found(IEnumerable<KbSentence> list) { var l = list.ToList(); return new(string.Join(" ", l.Select(s => s.Text)), l, 0.9, 1, true, StoreRule: true); }
        var asked = CodeIn(question);
        if (asked.Count > 0)
        {
            var own = sec.Sentences.Where(s => CodeIn(s.Text).Intersect(asked).Any()).ToList();
            if (own.Count > 0) return Found(own);
            foreign = CouponCue.IsMatch(fq);
            return null;
        }
        // "Domateste kampanya var mı": başka bir konu geçiyorsa soru mağaza kuponları hakkında değildir.
        if (Topical(question).Any(t => !CouponWord.IsMatch(t))) return null;
        KbSentence? One(Regex mark) { int i = sec.Body.FindIndex(b => mark.IsMatch(b.Folded)); return i < 0 ? null : sec.Sentences[i]; }
        if (CouponLimitQ.IsMatch(fq) && One(CouponLimitS) is { } limit) return Found([limit]);
        if (CouponWhereQ.IsMatch(fq) && One(CouponWhereS) is { } where) return Found([where]);
        return Found(sec.Sentences.Where(s => CodeIn(s.Text).Count > 0).Take(3));
    }

    // ---------- Mağaza sahibinin soru–cevapları ----------
    /// <summary>Sahibin eklediği soruya denk gelen serbest metin. İki yönlü sözcük örtüşmesi aranır: "hediye paketi" sorusu "hediye kartı" cevabını almaz.</summary>
    public static FaqHit? MatchFaq(SqliteConnection db, long store, string question, string root)
    {
        using (var t = db.CreateCommand())
        {
            t.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='store_faqs'";
            if (Convert.ToInt64(t.ExecuteScalar()) == 0) return null;
        }
        var faqs = new List<(string Q, string A)>();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT question, answer FROM store_faqs WHERE store_id=$s";
            c.Parameters.AddWithValue("$s", store);
            using var r = c.ExecuteReader();
            while (r.Read()) if (!r.IsDBNull(0) && !r.IsDBNull(1)) faqs.Add((r.GetString(0), r.GetString(1)));
        }
        if (faqs.Count == 0) return null;
        static string Norm(string s) => string.Join(' ', Words(Fold(s)));
        string nq = Norm(question);
        if (faqs.FirstOrDefault(f => Norm(f.Q) == nq) is { Q: not null } same) return new(same.Q, same.A, 1);
        var terms = Topical(question);
        if (terms.Count == 0) return null;
        // "satıyor musunuz" / "var mı" ayrımı konu değildir.
        static List<string> Core(List<string> w) { var k = w.Where(x => !Regex.IsMatch(x, @"^(sat(i|a|is|iyor)\w*|bulun\w*|mevcut)$")).ToList(); return k.Count > 0 ? k : w; }
        terms = Core(terms);
        FaqHit? best = null;
        foreach (var (q, a) in faqs)
        {
            var other = Core(Topical(q));
            if (other.Count == 0) continue;
            double One(List<string> from, List<string> to) => from.Average(w => to.Any(x => SameRoot(x, w)) ? 1.0 : to.Any(x => SynonymsOf(w).Any(s => SameRoot(s, x))) ? 0.85 : 0);
            double score = Math.Min(One(terms, other), One(other, terms));
            if (score >= 0.8 && score > (best?.Score ?? 0)) best = new(q, a, score);
        }
        return best;
    }
}
