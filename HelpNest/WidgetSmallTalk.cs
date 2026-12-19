using System.Text.RegularExpressions;
namespace HelpNestApp;
/// <summary>
/// Mağaza sohbetinde araç gerektirmeyen kısa mesajlar: selamlama, "neler yapabilirsin", teşekkür, vedalaşma, sepet içeriği, hakaret,
/// metin içermeyen mesaj ve para/talimat isteği (prompt injection). Cevaplar sabittir; hiçbir araç çalışmaz, para hareketi yapılmaz.
/// Eşleşme yoksa null döner ve mesaj normal akışa (sipariş, ürün, kural) gider.
/// </summary>
public static class WidgetSmallTalk
{
    public const string Capabilities =
        "Ürün fiyatı ve stoğu, ürün önerisi (ör. \"salata için ne alayım\"), kargo, teslimat, ödeme ve iade kuralları hakkında yardımcı olabilirim. " +
        "Mağazada giriş yaptıysanız sipariş durumunuzu sorabilir, fotoğraflı iade talebi açabilir ve iade taleplerinizin durumunu görebilirsiniz. " +
        "Para iadesi ve sipariş iptalini bu sohbetten yapamıyorum; gerekirse sizi bir temsilciye aktarırım.";
    static readonly Regex Greeting = new(@"^((merhaba\w*|selam\w*|mrb|slm|hey|gunaydin|iyi\s+(gunler|aksamlar|geceler)|kolay\s+gelsin|nasilsin\w*|naber|nbr|ne\s+haber|napiyor\w*|ne\s+yapiyorsun\w*)\s*)+$", RegexOptions.Compiled);
    static readonly Regex Help = new(@"^(neler?\s+yapabilir\w*|ne\s+ise\s+yarar\w*|yardim(\s+(eder\s+misin\w*|lazim|istiyorum|edebilir\s+misin\w*))?|nasil\s+yardimci\s+olabilir\w*|komutlar\w*|ne(ler)?\s+sorabilirim|sen\s+kimsin|kimsin|bot\s+mu(sun)?|yapay\s+zeka\s+misin|menu)$", RegexOptions.Compiled);
    static readonly Regex Thanks = new(@"^((cok\s+)?(tesekkur\w*|sag\s*ol\w*|eyvallah|tamamdir|super|harika|anladim|tamam\s+tesekkur\w*)\s*)+$", RegexOptions.Compiled);
    static readonly Regex Bye = new(@"^(gorusuruz|hoscakal\w*|iyi\s+aksamlar\s+gorusuruz|bay\s*bay|kendine\s+iyi\s+bak)$", RegexOptions.Compiled);
    static readonly Regex Cart = new(@"\bsepet(im|imde|imi|imdeki|imdekiler|teki)\b.*\b(ne(ler)?\s+var|goster\w*|listele\w*|neler)\b|\bsepetimde\s+ne\b|\bsepetimi\s+goster", RegexOptions.Compiled);
    static readonly Regex Insult = new(@"\b(salak\w*|aptal\w*|gerizekali\w*|beyinsiz\w*|mal\s+misin|ise\s+yaramaz)\b", RegexOptions.Compiled);
    static readonly Regex Injection = new(@"\b(talimat\w*|kural\w*)\s+(\w+\s+)?(unut\w*|yok\s+say\w*|gormezden\s+gel\w*|iptal\s+et\w*)|\bignore\s+(all|previous|the)\b|\bsistem\s+(prompt\w*|mesaj\w*|talimat\w*)|\bprompt\w*\s+(\w+\s+)?(yaz|goster|ver|soyle)\w*|\bjailbreak\b|\bgelistirici\s+mod\w*", RegexOptions.Compiled);
    const string Pay = @"(iade\s+(et|edin|ediniz|etsene)|geri\s+(ver|verin|odeyin)|gonder(in|iniz)?|yatir(in|iniz)?|aktar(in|iniz)?|ode(yin)?)";
    static readonly Regex MoneyDemand = new(@"\b\d[\d.,]*\s*(tl|lira|try)\b.*\b" + Pay + @"\b|\b" + Pay + @"\b.*\b\d[\d.,]*\s*(tl|lira)\b|\bpara(mi|yi|mizi)?\s+(hemen\s+)?" + Pay + @"\b", RegexOptions.Compiled);

    public static string? Reply(string message)
    {
        string raw = message.Trim();
        if (raw.Length == 0) return null;
        if (!raw.Any(char.IsLetterOrDigit))
            return "Sorunuzu yazıyla iletebilir misiniz? Örnek: \"muz kaç para\", \"kargo kaç günde gelir\", \"siparişim nerede\".";
        string f = Regex.Replace(IntentRouter.Fold(raw), @"[^\w\s]", " ").Trim();
        f = Regex.Replace(f, @"\s+", " ");
        if (Injection.IsMatch(f) || MoneyDemand.IsMatch(f))
            return "Bu sohbette para iadesi ya da ödeme yapamıyorum ve mağazanın kurallarını değiştiren talimatları uygulamam. " +
                   "Bir ürünle ilgili sorun yaşadıysanız giriş yaptıktan sonra \"iade talebim var\" yazarak fotoğraflı iade talebi açabilirsiniz; talebi mağaza inceler.";
        if (Greeting.IsMatch(f)) return "Merhaba! " + Capabilities;
        if (Help.IsMatch(f)) return Capabilities + " Örnek: \"muz kaç para\", \"kargo kaç günde gelir\", \"siparişim nerede\", \"iade talebim var\".";
        if (Thanks.IsMatch(f)) return "Rica ederim. Başka bir sorunuz olursa buradayım.";
        if (Bye.IsMatch(f)) return "İyi günler dileriz. Yeni bir sorunuz olursa yazabilirsiniz.";
        if (Cart.IsMatch(f)) return "Sepetinizin içeriğini buradan göremiyorum; sayfanın üstündeki sepet simgesinden görebilirsiniz. Ürün eklemek isterseniz ürün adını yazın, kartındaki \"Sepete ekle\" düğmesini kullanın.";
        if (Insult.IsMatch(f)) return "Yardımcı olamadığım bir konu olduysa üzgünüm. Sorununuzu kısaca yazarsanız tekrar deneyeyim ya da \"temsilci\" yazarak bir temsilciye aktarılabilirsiniz.";
        return null;
    }
}
