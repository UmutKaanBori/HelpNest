using System.Globalization;
using System.Text.RegularExpressions;

namespace HelpNestApp;

public sealed record ProductMatch(long Id, string Name, int Distance);
public sealed record QuantitySlot(decimal Kilos, bool Fractional, string Text);
public sealed record OrderRef(long Id, bool Latest);

/// <summary>
/// Kurallı varlık çıkarımı: katalog ürünü (Türkçe ek atma + Damerau-Levenshtein), miktar ve sipariş/iade numarası.
/// Belirsiz eşleşmede tahmin etmez; birden çok aday döndürür ve çağıran netleştirme sorusu sorar.
/// </summary>
public static class SlotExtractor
{
    // Uzundan kısaya: isim çekim ve iyelik ekleri (ASCII katlanmış).
    static readonly string[] Suffixes =
    [
        "lerinizden", "larinizdan", "lerinizi", "larinizi", "lerinden", "larindan", "leriniz", "lariniz", "lerimiz", "larimiz",
        "lerden", "lardan", "lerini", "larini", "lerden", "lerin", "larin", "lerde", "larda", "leri", "lari", "ler", "lar",
        "inizden", "unuzdan", "inizi", "unuzu", "iniz", "unuz", "niz", "nuz", "nizi", "nuzu",
        "inden", "undan", "ndan", "nden", "ndan", "nin", "nun", "dan", "den", "tan", "ten", "yla", "yle", "la", "le",
        "nda", "nde", "da", "de", "ta", "te", "yi", "yu", "ya", "ye", "si", "su", "in", "un", "im", "um", "i", "u", "a", "e", "y", "n",
    ];

    public static string Fold(string s) => IntentModel.Normalize(s).Replace(" qq", "");

    static IEnumerable<string> Stems(string token)
    {
        yield return token;
        foreach (var s in Suffixes)
            if (token.Length - s.Length >= 3 && token.EndsWith(s, StringComparison.Ordinal))
                yield return token[..^s.Length];
    }

    // Ünsüz yumuşaması: salatalık → salatalığı (salatalig), armut → armudu, çilek → çileği.
    static string Soften(string name) => name.Length < 3 ? name : name[^1] switch
    {
        'k' => name[..^1] + "g", 't' => name[..^1] + "d", 'p' => name[..^1] + "b", 'c' => name[..^1] + "c", _ => name
    };

    public static int Damerau(string a, string b, int max)
    {
        if (Math.Abs(a.Length - b.Length) > max) return max + 1;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int rowMin = int.MaxValue;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 1);
                d[i, j] = v;
                rowMin = Math.Min(rowMin, v);
            }
            if (rowMin > max) return max + 1;
        }
        return d[a.Length, b.Length];
    }

    static int Limit(string name) => name.Length <= 5 ? 1 : 2;

    /// <summary>Mesajdaki katalog ürünleri. En iyi uzaklıkta birden fazla ürün varsa <paramref name="ambiguous"/> dolar.</summary>
    public static List<ProductMatch> Products(IEnumerable<(long Id, string Name)> catalog, string message, out string[] ambiguous)
    {
        ambiguous = [];
        var tokens = Fold(message).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = new List<ProductMatch>();
        foreach (var (id, name) in catalog)
        {
            string n = Fold(name);
            if (n.Length < 3) continue;
            string soft = Soften(n);
            int best = int.MaxValue;
            if (n.Contains(' ')) { if ((" " + string.Join(' ', tokens) + " ").Contains(" " + n)) best = 0; }
            else
                foreach (var t in tokens)
                    foreach (var st in Stems(t))
                    {
                        if (st == n || st == soft) { best = 0; break; }
                        if (st.Length >= 3) best = Math.Min(best, Math.Min(Damerau(st, n, Limit(n)), Damerau(st, soft, Limit(n))));
                    }
            if (best <= Limit(n)) found.Add(new(id, name, best));
        }
        if (found.Count == 0) return found;
        // Tam eşleşme varsa yalnız tam eşleşmeler; yoksa en yakın uzaklık. Aynı uzaklıkta birden çok ürün belirsizdir.
        int min = found.Min(f => f.Distance);
        var top = found.Where(f => f.Distance == min).ToList();
        if (min > 0 && top.Count > 1) { ambiguous = top.Select(t => t.Name).ToArray(); return []; }
        return min == 0 ? top : top.Take(1).ToList();
    }

    static readonly Dictionary<string, decimal> Words = new()
    {
        ["bir"] = 1, ["bi"] = 1, ["iki"] = 2, ["uc"] = 3, ["dort"] = 4, ["bes"] = 5, ["alti"] = 6, ["yedi"] = 7, ["sekiz"] = 8,
        ["dokuz"] = 9, ["on"] = 10, ["yirmi"] = 20,
    };

    /// <summary>"iki kilo", "yarım kilo", "1,5 kg", "500 gram", "bir buçuk", "3 adet". Kilogram cinsinden.</summary>
    public static QuantitySlot? Quantity(string message)
    {
        string raw = message.ToLower(CultureInfo.GetCultureInfo("tr-TR"));
        string f = Fold(message);
        var dec = Regex.Match(raw, @"(\d+)[,.](\d+)\s*(kg|kilo|kilogram)?");
        if (dec.Success)
        {
            var v = decimal.Parse(dec.Groups[1].Value + "." + dec.Groups[2].Value, CultureInfo.InvariantCulture);
            return new(v, v != Math.Floor(v), dec.Value.Trim());
        }
        var gram = Regex.Match(f, @"\b(\d+)\s*(gr|gram)\b");
        if (gram.Success) { var v = decimal.Parse(gram.Groups[1].Value, CultureInfo.InvariantCulture) / 1000m; return new(v, v != Math.Floor(v), gram.Value); }
        if (Regex.IsMatch(f, @"\byarim\s*(kilo|kg)?\b")) return new(0.5m, true, "yarım kilo");
        var half = Regex.Match(f, @"\b(\d+|bir|bi|iki|uc|dort|bes)\s+bucuk\b");
        if (half.Success)
        {
            decimal b = decimal.TryParse(half.Groups[1].Value, out var d) ? d : Words[half.Groups[1].Value];
            return new(b + 0.5m, true, half.Value);
        }
        var num = Regex.Match(f, @"\b(\d{1,4})\s*(kg|kilo|kilogram|adet|tane)?\b");
        var word = Regex.Match(f, @"\b(on\s+(?:bir|iki|uc|dort|bes)|bir|bi|iki|uc|dort|bes|alti|yedi|sekiz|dokuz|on|yirmi)\s+(kg|kilo|adet|tane)\b");
        // Sipariş numarası olan sayıyı miktar sanma.
        if (num.Success && !Regex.IsMatch(f, $@"\b{num.Groups[1].Value}\s*(numarali|nolu|no)\b") && !message.Contains("#" + num.Groups[1].Value))
            return new(decimal.Parse(num.Groups[1].Value, CultureInfo.InvariantCulture), false, num.Value);
        if (word.Success)
        {
            var parts = word.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            decimal v = parts.Length == 2 ? 10 + Words[parts[1]] : Words[parts[0]];
            return new(v, false, word.Value);
        }
        return null;
    }

    /// <summary>"#12", "12 numaralı", "12 nolu", "sipariş 12", "son siparişim".</summary>
    public static OrderRef? Order(string message)
    {
        string f = Fold(message);
        var m = Regex.Match(message, @"#\s*(\d{1,9})");
        if (m.Success) return new(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), false);
        m = Regex.Match(f, @"\b(\d{1,9})\s*(numarali|nolu|no lu|no)\b");
        if (m.Success) return new(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), false);
        m = Regex.Match(f, @"\b(siparis|iade)\w*\s+(\d{1,9})\b");
        if (m.Success) return new(long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), false);
        if (Regex.IsMatch(f, @"\b(son|en son|son verdigim|gecen)\s+(siparis|iade)\w*")) return new(0, true);
        return null;
    }
}
