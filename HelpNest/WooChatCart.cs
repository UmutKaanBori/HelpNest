using System.Text.RegularExpressions;

namespace HelpNestApp;


/// <summary>
/// WooCommerce sohbetinden sipariş (eski Manavınız akışı): "2 kilo muz ve 2 kilo elma" → fiyatlı sepet ve "başka eklemek ister misiniz",
/// "yok" → kayıtlı teslimat adresi ve onay sorusu, "evet" → sipariş. Ürün ve miktar kuralla ayrıştırılır (dil modeli ve ürün araması çağrılmaz);
/// fiyat ve stok tek bir canlı WooCommerce isteğinden gelir.
/// </summary>
public static class WooChatCart
{
    public sealed record Line(long ProductId, string Name, int Quantity, string Unit);

    const string Num = @"\d{1,4}|on\s+(?:bir|iki|uc|dort|bes)|bir|bi|iki|uc|dort|bes|alti|yedi|sekiz|dokuz|on|yarim";
    static readonly Dictionary<string, int> Words = new()
    {
        ["bir"] = 1, ["bi"] = 1, ["iki"] = 2, ["uc"] = 3, ["dort"] = 4, ["bes"] = 5, ["alti"] = 6, ["yedi"] = 7, ["sekiz"] = 8, ["dokuz"] = 9, ["on"] = 10
    };
    static int ToInt(string v)
    {
        if (int.TryParse(v, out var d)) return d;
        var w = v.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length == 2 && w[0] == "on" && Words.TryGetValue(w[1], out var u)) return 10 + u;
        return Words.GetValueOrDefault(v, 0);
    }

    /// <summary>Sohbetten bir üründen en çok bu kadar eklenir; fazlası mağazayla görüşülür.</summary>
    public const int MaxQuantity = 50;

    /// <summary>
    /// Ham mesajı miktar ayrıştırmaya hazırlar: fiyatlar ("24,90", "35 tl") miktar sanılmasın diye atılır; ondalık, yarım ve buçuklu miktar tama
    /// yuvarlanır (ürünler tam kilo/adet satılır), gram "500gr" biçimine getirilir. rounded: müşteriye yuvarlama söylenmeli.
    /// </summary>
    public static string Clean(string message, out bool rounded)
    {
        const string unit = @"(?=\s*(?:kilo|kg|adet|tane|paket|demet))";
        bool r = false;
        string Up(string v) { r = true; return v; }
        string s = Regex.Replace(message, @"\d+(?:[.,]\d+)?\s*(?:tl|lira|₺)\p{L}*", " ", RegexOptions.IgnoreCase);
        // Bitişik birim ("2kg muz", "3kilo elma") ve üleştirme ("2şer kilo", "ikişer kilo muz ve elma"): sayı ayrı kelime olur.
        s = Regex.Replace(s, @"(\d{1,3})(kg|kilo\p{L}*|adet|tane|paket|demet)\b", "$1 $2", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"(\d{1,3})\s*'?\s*(?:şer|şar|ser|sar|er|ar)\b", "$1", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b(birer|ikişer|ikiser|üçer|ucer|dörder|dorder|beşer|beser|altışar|altisar)\b", m => IntentRouter.Fold(m.Value) switch
        {
            "birer" => "1", "ikiser" => "2", "ucer" => "3", "dorder" => "4", "beser" => "5", _ => "6",
        }, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"(\d{1,3})\s*(?:buçuk|bucuk)\b", m => Up((int.Parse(m.Groups[1].Value) + 1).ToString()), RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b(bir|bi|iki|üç|uc|dört|dort|beş|bes)\s+(?:buçuk|bucuk)\b",
            m => Up((ToInt(IntentRouter.Fold(m.Groups[1].Value)) + 1).ToString()), RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b(?:yarım|yarim)\b" + unit, _ => Up("1"), RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"(\d{1,3})[.,](\d{1,2})" + unit, m => m.Groups[2].Value.Trim('0') == "" ? m.Groups[1].Value : Up((int.Parse(m.Groups[1].Value) + 1).ToString()), RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\d+[.,]\d+", " ");
        s = Regex.Replace(s, @"(\d{2,5})\s*(?:gram|gr|g)\b", m => m.Groups[1].Value + "gr", RegexOptions.IgnoreCase);
        rounded = r;
        return s;
    }

    /// <summary>Gramı satış birimine çevirir: "250 g" paketlerde paket sayısı, kiloyla satılanda yukarı yuvarlanmış kilo.</summary>
    static int FromGrams(int grams, string unit, out bool rounded)
    {
        var pack = Regex.Match(unit, @"^(\d+)\s*g");
        int size = pack.Success ? Math.Max(1, int.Parse(pack.Groups[1].Value)) : 1000;
        rounded = grams % size != 0;
        return Math.Max(1, (grams + size - 1) / size);
    }

    static readonly Regex RemoveCue = new(@"\b(cikar(t|tir|tin|in|ir|alim|sana)?|sil(in|er|elim|sene)?|kaldir(in|ir|alim|sana)?|istemiyorum|istemem|olmasin|almayayim|almayacagim|vazgec\w*|iptal)\b", RegexOptions.Compiled);
    static readonly Regex AddCue = new(@"\b(ekle\w*|istiyorum|istiyom|olsun|alayim|alacagim|alcam|koy\w*)\b", RegexOptions.Compiled);

    /// <summary>"Vazgeçtim", "istemiyorum", "sepeti boşalt": açık sepetin tamamından vazgeçme. Numaralı eski siparişin iptali ("6730'u iptal et") sayılmaz.</summary>
    public static bool Abandon(string folded) =>
        Regex.IsMatch(folded, @"\b(vazgec\w*|istemiyorum|iptal\w*|sepeti?\w*\s+(bosalt|temizle|sil)\w*)\b") && !Regex.IsMatch(folded, @"\d{3,}");

    /// <summary>Çıkarılacak kalemler: Quantity 0 ise ürün tamamen çıkar ("muzu çıkar"), değilse o kadar azalır ("1 kilo muzu çıkar").</summary>
    public static (List<Line> Add, List<Line> Remove, bool Rounded) Actions(string folded, IEnumerable<(long Id, string ShortFolded, string Name, string Unit)> products)
    {
        var all = Hits(folded, products);
        var add = new List<Line>(); var remove = new List<Line>();
        bool removing = false;
        // Fiil Türkçede sonda: "muz ve elmayı çıkar" ikisini de kapsar, "muzu çıkar 2 kilo elma ekle" her ürünü kendi fiiliyle okur.
        for (int i = all.Count - 1; i >= 0; i--)
        {
            string after = all[i].After;
            if (RemoveCue.IsMatch(after)) removing = true; else if (AddCue.IsMatch(after)) removing = false;
            if (removing) remove.Insert(0, all[i].Line with { Quantity = all[i].Own ? all[i].Line.Quantity : 0 }); else add.Insert(0, all[i].Line);
        }
        return (Unique(add), remove, all.Any(h => h.Rounded));
    }

    public static List<Line> Remove(List<Line> cart, List<Line> remove)
    {
        var result = cart.ToList();
        foreach (var l in remove)
        {
            int i = result.FindIndex(x => x.ProductId == l.ProductId);
            if (i < 0) continue;
            if (l.Quantity == 0 || result[i].Quantity <= l.Quantity) result.RemoveAt(i); else result[i] = result[i] with { Quantity = result[i].Quantity - l.Quantity };
        }
        return result;
    }

    static List<Line> Unique(List<Line> lines)
    {
        var res = new List<Line>();
        foreach (var l in lines) { int i = res.FindIndex(x => x.ProductId == l.ProductId); if (i >= 0) res[i] = l; else res.Add(l); }
        return res;
    }

    /// <summary>
    /// Mesajdaki ürünleri ve miktarlarını bulur. Miktar ürün adından önceki en yakın sayıdır ("2 kilo muz ve 3 kilo elma"); yoksa addan sonraki
    /// ("muz 2 kilo"), o da yoksa bir önceki ürünün miktarı ("2 kilo muz ve elma"), hiç yoksa 1. folded: Türkçe karakterleri sadeleştirilmiş metin.
    /// </summary>
    public static List<Line> Parse(string folded, IEnumerable<(long Id, string ShortFolded, string Name, string Unit)> products) =>
        Unique(Hits(folded, products).Select(h => h.Line).ToList());

    static List<(Line Line, bool Own, string After, bool Rounded)> Hits(string folded, IEnumerable<(long Id, string ShortFolded, string Name, string Unit)> products)
    {
        var hits = new List<(int Start, int End, long Id, string Name, string Unit)>();
        foreach (var p in products.Where(p => p.ShortFolded.Length >= 3).OrderByDescending(p => p.ShortFolded.Length))
            foreach (Match m in Regex.Matches(folded, $@"(?<!\w){Root(p.ShortFolded)}\w{{0,4}}(?!\w)"))
                if (!hits.Any(h => m.Index < h.End && h.Start < m.Index + m.Length))
                    hits.Add((m.Index, m.Index + m.Length, p.Id, p.Name, p.Unit));
        // Yazım hatası ("elme", "domatez", "portakl"): tam eşleşmeyen 4+ harfli kelime, tek kelimelik ürün adına en fazla 1 harf uzaksa
        // ve tek bir ürüne en yakınsa o ürün sayılır. Kısa adlar (muz) yanlış eşleşmesin diye bu yola girmez.
        var single = products.Where(p => p.ShortFolded.Length >= 4 && !p.ShortFolded.Contains(' ')).ToList();
        foreach (Match w in Regex.Matches(folded, @"(?<!\w)[a-z]{4,}(?!\w)"))
        {
            if (hits.Any(h => w.Index < h.End && h.Start < w.Index + w.Length)) continue;
            var near = single.Select(p => (P: p, D: Distance1(w.Value, p.ShortFolded))).Where(x => x.D <= 1).ToList();
            if (near.Count == 1 || near.Count > 1 && near.Count(x => x.D == near.Min(y => y.D)) == 1)
            {
                var best = near.OrderBy(x => x.D).First().P;
                hits.Add((w.Index, w.Index + w.Length, best.Id, best.Name, best.Unit));
            }
        }
        hits.Sort((a, b) => a.Start.CompareTo(b.Start));
        // Ünsüz yumuşaması: "çileği", "salatalığı".
        static string Root(string name) => name.EndsWith('k') ? Regex.Escape(name[..^1]) + "[kg]" : Regex.Escape(name);
        var lines = new List<(Line, bool, string, bool)>();
        int prevQty = 0;
        for (int i = 0; i < hits.Count; i++)
        {
            var h = hits[i];
            string before = folded[(i == 0 ? 0 : hits[i - 1].End)..h.Start];
            string after = folded[h.End..(i + 1 < hits.Count ? hits[i + 1].Start : folded.Length)];
            var b = Regex.Matches(before, $@"(?<!\w)({Num})(?!\w)");
            var a = Regex.Match(after, $@"^\s*({Num})(?!\w)");
            var g = Regex.Match(before, @"(?<!\w)(\d{2,5})gr(?!\w)", RegexOptions.RightToLeft);
            if (!g.Success) g = Regex.Match(after, @"^\s*(\d{2,5})gr(?!\w)");
            bool rounded = false;
            int q = g.Success ? FromGrams(int.Parse(g.Groups[1].Value), h.Unit, out rounded) : b.Count > 0 ? ToInt(b[^1].Groups[1].Value) : a.Success ? ToInt(a.Groups[1].Value) : prevQty > 0 ? prevQty : 1;
            if (q <= 0) q = 1;
            prevQty = q;
            lines.Add((new Line(h.Id, h.Name, q, h.Unit), g.Success || b.Count > 0 || a.Success, after, rounded));
        }
        return lines;
    }

    /// <summary>Levenshtein uzaklığı; 1'den büyükse 2 döner (yalnızca "en fazla 1 harf" sorusu için).</summary>
    static int Distance1(string a, string b)
    {
        if (a == b) return 0;
        if (Math.Abs(a.Length - b.Length) > 1) return 2;
        int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        int j = 0; while (j < a.Length - i && j < b.Length - i && a[a.Length - 1 - j] == b[b.Length - 1 - j]) j++;
        return a.Length - i - j <= 1 && b.Length - i - j <= 1 ? 1 : 2;
    }

    /// <summary>Yeni kalemleri sepete ekler; aynı ürün yeniden yazılırsa miktarı yeni değerle değişir.</summary>
    public static List<Line> Merge(List<Line> cart, List<Line> add)
    {
        var result = cart.ToList();
        foreach (var l in add)
        {
            int i = result.FindIndex(x => x.ProductId == l.ProductId);
            if (i >= 0) result[i] = l; else result.Add(l);
        }
        return result;
    }

    static readonly HashSet<string> Filler = ["ve", "ile", "da", "de", "daha", "tane", "istiyorum", "istiyom", "istiyoruz", "olsun", "lutfen", "ekle", "ekler", "alayim", "alacagim", "alcam",
        "almak", "taze", "sepete", "sepetime", "siparis", "ver", "verin", "bana", "birde", "bir", "olarak", "kadar", "alirim", "gonder", "gonderin", "yeter", "tamam", "yap", "yapin", "cikar", "sil", "kaldir", "fazla", "eksik"];

    /// <summary>
    /// "2 kilo muz, 2 kilo salata": miktarı yazılmış ama katalogda karşılığı olmayan ürün sessizce atlanmaz, müşteriye söylenir.
    /// Suggest: adı bu kelimeyle başlayan ya da onu içeren mağaza ürünleri (salata → Salatalık, biber → Dolmalık biber).
    /// </summary>
    public static List<(string Word, List<string> Suggest)> Unknown(string folded, IReadOnlyCollection<(long Id, string ShortFolded, string Name, string Unit)> products)
    {
        var res = new List<(string, List<string>)>();
        foreach (Match m in Regex.Matches(folded, $@"(?<!\w)(?:{Num})\s*(?:kilo|kg|adet|tane|paket|demet)\s+(.+?)(?=$|[,;.+\n]|\sve\s|\s(?:{Num})\s*(?:kilo|kg|adet|tane|paket|demet)(?!\w))"))
        {
            string part = m.Groups[1].Value;
            if (Parse(part, products).Count > 0) continue;
            string word = part.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.Length >= 3 && w.All(char.IsLetter) && !Filler.Contains(w)) ?? "";
            if (word == "" || res.Any(r => r.Item1 == word)) continue;
            res.Add((word, products.Where(p => word.Length >= 4 && p.ShortFolded.Split(' ').Any(w => w.StartsWith(word) || w.Length >= 4 && word.StartsWith(w))).Select(p => p.Name).Distinct().Take(3).ToList()));
        }
        return res;
    }

    /// <summary>Anlaşılmayan ürünlerin müşteriye yazılan cümlesi; message: kelimeyi müşterinin yazdığı gibi (Türkçe harflerle) göstermek için ham mesaj.</summary>
    public static string UnknownText(List<(string Word, List<string> Suggest)> unknown, string message) => string.Join("\n", unknown.Select(u =>
    {
        string shown = Regex.Matches(message, @"\p{L}+").Select(x => x.Value).FirstOrDefault(x => IntentRouter.Fold(x) == u.Word) ?? u.Word;
        return u.Suggest.Count > 0 ? $"\"{shown}\" adında bir ürün bulamadım, sepete eklemedim. Şunu mu demek istediniz: {string.Join(" / ", u.Suggest)}?"
            : $"\"{shown}\" mağazamızda yok, sepete eklemedim.";
    }));

    /// <summary>"Sepeti onaylıyorum", "siparişi onayla", "onaylıyorum": sepet tamam demektir. "Onaylamıyorum" sayılmaz.</summary>
    public static bool Approves(string folded) =>
        Regex.IsMatch(folded, @"^(evet\s+)?((sepet\w*|siparis\w*)\s+)?onay(?!lam(i|a(m|y|z)))\w*(\s+(sepet\w*|siparis\w*|ediyorum|veriyorum))?$");

    public static string Unit(string fullName)
    {
        var m = Regex.Match(fullName, @"\(([^)]+)\)\s*$");
        return m.Success ? m.Groups[1].Value.Trim() : "adet";
    }

    public static bool Done(string folded) =>
        Regex.IsMatch(folded, @"^(yok|hayir|yok tesekkur\w*|hayir tesekkur\w*|bu kadar|bukadar|yeterli|yeter|bitti|baska yok|baska bir sey yok|o kadar|tamam bu kadar|hepsi bu|siparisi tamamla|tamamla|siparis ver|siparisi ver|sepeti onayla|siparisi onayla|onayla|sepet tamam)\b");

    /// <summary>Sohbet sepeti kapalıyken mağaza sepetinin devralınacağı mesajlar: "sepette ne var", "sepeti onaylıyorum", "siparişi tamamla", "muzu çıkar".
    /// Kural soruları ("sepet kaç TL olursa kargo bedava") ve iade mesajları sayılmaz.</summary>
    public static bool UsesStoreCart(string folded) => ShowCartAsk(folded)
        || Regex.IsMatch(folded, @"\bsepet(i|im|imi|te|teki|tekiler|imde|imdeki|imdekiler|ten|imden)?\b|\bsiparisi\s+(tamamla|onayla|ver)\w*|\b(cikar|sil|kaldir)(in|ir|alim|sana|er\s+misin|ir\s+misin)?$")
            && !Regex.IsMatch(folded, @"\b(iade\w*|kargo\w*|kupon\w*|indirim\w*|abone\w*|ne\s+kadar|kac|nasil|neden|ne\s+zaman|adres\w*|hesab\w*|uyelig\w*)\b");

    public static bool ShowCartAsk(string folded) => Regex.IsMatch(folded, @"\bsepet(im|imde|te)?\s+(bos|dolu)\s+mu\b|\bsepet(im|imi|imde|te|teki|tekiler|imdeki|i)?\b.*\b(ne\s+var|neler|goster\w*|listele\w*)\b|^sepet(im)?$");

    public static bool WantsMore(string folded) => Regex.IsMatch(folded, @"^(evet|var|olur|ekle|eklemek istiyorum)$");

    /// <summary>Sepet metni: kalemler, ara toplam, kargo (kural: ücretsiz kargo sınırı ve ücret mağaza politikasından) ve toplam.</summary>
    public static (string Text, long Subtotal, long Shipping, List<string> Missing) Quote(List<Line> cart, IReadOnlyDictionary<long, LiveProduct> live, CommercePolicy policy)
    {
        var rows = new List<string>();
        var missing = new List<string>();
        long subtotal = 0;
        foreach (var l in cart)
        {
            if (!live.TryGetValue(l.ProductId, out var p) || !p.InStock || p.Stock is { } s && s < l.Quantity)
            { missing.Add(l.Name); continue; }
            long sum = p.PriceKurus * l.Quantity;
            subtotal += sum;
            rows.Add($"• {l.Quantity} {l.Unit} {l.Name}: {CommerceTools.Tl(sum)} TL");
        }
        long shipping = subtotal == 0 || subtotal >= policy.FreeShipping ? 0 : policy.Shipping;
        string ship = shipping == 0 ? "Kargo: ücretsiz"
            : $"Kargo: {CommerceTools.Tl(shipping)} TL ({CommerceTools.Tl(policy.FreeShipping)} TL üzeri ücretsiz, {CommerceTools.Tl(policy.FreeShipping - subtotal)} TL kaldı)";
        string text = "Sepetiniz:\n" + string.Join("\n", rows)
            + $"\nAra toplam: {CommerceTools.Tl(subtotal)} TL\n{ship}\nToplam: {CommerceTools.Tl(subtotal + shipping)} TL";
        return (text, subtotal, shipping, missing);
    }
}
