"""SENTETİK ürün yorumları (eklenti seti Prompt 07). Türkçe manav yorumu için hazır etiketli veri bulunmadığından (kullanıcı kararı BEKLEMEDE) üretildi.

Her yorum 1–3 cümleden oluşur; cümle kalıpları (konu × olumlu/olumsuz/nötr) elle yazıldı. Duygu etiketi cümle kutuplarından kural ile türetilir
(olumlu − olumsuz > 0 → olumlu, < 0 → olumsuz, eşit ve kutuplu cümle varsa nötr/karışık, yalnızca olgu cümleleriyse nötr). Konu etiketi çoklu.
Gürültü: ASCII'ye çevirme (%25), harf düşürme/yazım hatası (%8), büyük harfsiz yazım (%40).
Bölme: eğitim/dev/test (480/160/160). Test yorumlarının yarısı yalnızca test'te kullanılan, eğitimde HİÇ görülmeyen cümle kalıplarını içerir.
Bu veriyle başarı kısmen beklenen sonuçtur: kalıplar elle yazıldığı için gerçek yorumlardan çok daha temizdir.
Çalıştırma: python ml/reviews/make_data.py → ml/reviews/data/{train,dev,test}.jsonl
"""
import json, random
from pathlib import Path

TOPICS = ["tazelik_olgunluk", "ezik_hasar", "lezzet", "miktar_gramaj", "paketleme", "kargo_teslimat", "fiyat"]

# (konu, kutup) → kalıplar. Son 2 kalıp "yalnızca test" kalıbıdır. {p} ürün adı.
P = {
 ("tazelik_olgunluk", "+"): ["{p} çok tazeydi.", "Gayet taze ve olgun geldi {p}.", "{p} bahçeden yeni toplanmış gibi.", "Tam kıvamında olgun {p}, çok memnun kaldım.", "{p} taptaze, hiç bekletilmemiş.", "Olgunluğu mükemmeldi {p} için.",
                           "Bu {p} ne kadar canlı ve taze!", "{p} dalından yeni kopmuş sanki."],
 ("tazelik_olgunluk", "-"): ["{p} taze değildi.", "{p} çok olgunlaşmış, hemen bozuldu.", "Daha yeşildi {p}, olgunlaşmamış geldi.", "{p} bayat gibiydi, tazeliği yoktu.", "{p} yumuşamış ve sararmış geldi.", "Olgunluğu kötüydü {p} için, ham kalmış.",
                           "{p} solmuş, pek canlı değildi.", "{p} günlerce bekletilmiş gibi duruyordu."],
 ("tazelik_olgunluk", "0"): ["{p} bu sefer biraz daha yeşil geldi.", "{p} olgunluğu orta düzeyde.", "{p} raf ömrü iki gün diye not düşmüşler."],
 ("ezik_hasar", "+"): ["{p} hiç ezik yoktu.", "Hasarsız ve sağlam geldi {p}.", "{p} bir tane bile çürüğü yok.", "Ezilmeden gelmiş {p}, sağlam paketlenmiş.", "{p} tertemiz, kusursuz.", "Hiçbir {p} zarar görmemişti.",
                    "{p} kutudan sapasağlam çıktı.", "Çürük ayıklanmış {p}, hepsi sağlam."],
 ("ezik_hasar", "-"): ["{p} ezik geldi.", "{p} birkaç tanesi çürüktü.", "Kutunun içinde ezilmiş {p} vardı.", "{p} hasarlıydı, yarısı atıldı.", "Çürük {p} çıkmış, çok üzüldüm.", "{p} bozuk ve lekeli geldi.",
                    "Ezilmiş ve sulanmış {p} gönderdiler.", "{p} üstü ezik, içi küflü çıktı."],
 ("ezik_hasar", "0"): ["{p} kutuda iki tane küçük leke vardı ama sorun olmadı.", "{p} üzerinde hafif bir iz gördüm.", "{p} sağlam mı bozuk mu karar veremedim."],
 ("lezzet", "+"): ["{p} çok lezzetli.", "Tadı harika {p} için.", "{p} tam istediğim gibi tatlı.", "Lezzeti market ürünlerinden çok farklı {p} için.", "{p} aromalı ve doyurucu.", "{p} ağızda dağılıyor, enfes.",
                  "{p} tadına bayıldık.", "Çocuklar {p} yiyince bitirdi, çok sevdiler."],
 ("lezzet", "-"): ["{p} tatsızdı.", "Lezzeti hiç yok {p} için, su gibi.", "{p} acı ve ekşi çıktı.", "{p} kokusu bile yoktu, lezzetsiz.", "Hiç tat vermiyor {p}.", "{p} yavan ve unlu.",
                  "{p} yiyemedik, tadı kötüydü.", "{p} lezzeti beklentimin çok altında."],
 ("lezzet", "0"): ["{p} tadı normal.", "{p} bildiğimiz {p} tadı.", "{p} ortalama bir lezzette."],
 ("miktar_gramaj", "+"): ["{p} tam gramajında geldi.", "Miktar fazlasıyla yeterli {p}.", "{p} kilosu tam çıktı.", "{p} bol bol vermişler, güzel.", "İstediğim miktarda geldi {p}.", "{p} gramajı doğru, tartıdan eksik değil.",
                         "{p} porsiyonu cömertti.", "{p} belirtilenden fazla çıktı."],
 ("miktar_gramaj", "-"): ["{p} eksik geldi.", "{p} gramajı yanlıştı, bir kilo yok.", "Miktar az {p} için, tartılmış gibi değil.", "{p} yarım kilo çıkmadı.", "Söylenen {p} miktarından daha azdı.", "{p} tartıda eksik çıktı.",
                         "{p} paketi hafif geldi.", "{p} için ödediğim kiloyu bulamadı."],
 ("miktar_gramaj", "0"): ["{p} 2 kilo sipariş verdim.", "{p} paketinde 500 gram yazıyordu.", "{p} kg olarak geldi."],
 ("paketleme", "+"): ["{p} çok iyi paketlenmişti.", "Paketleme çok özenli {p} için.", "{p} kutusu sağlam ve temiz.", "{p} kağıt torbada, plastik yoktu, güzel.", "Paketi çok düzenli {p} için.", "{p} ayrı ayrı sarılmış, harika.",
                      "{p} ambalajı şahane.", "{p} kolisi tertipli geldi."],
 ("paketleme", "-"): ["{p} kötü paketlenmişti.", "Paketleme berbat {p} için, torba yırtık.", "{p} ambalajı ıslak ve yırtıktı.", "{p} gevşek poşette geldi.", "Paketi dağılmış {p} geldi.", "{p} özensiz sarılmış.",
                      "{p} kutusu ezilmişti, koruma yoktu.", "{p} paketinden sızıntı vardı."],
 ("paketleme", "0"): ["{p} kağıt torbada geldi.", "{p} kutuda ve poşette geldi.", "{p} ayrı pakette."],
 ("kargo_teslimat", "+"): ["{p} zamanında geldi.", "Teslimat çok hızlıydı {p} için.", "Kurye nazikti, {p} söz verilen saatte geldi.", "{p} aynı gün kapımdaydı.", "Kargo hızlı, {p} sorunsuz teslim edildi.", "Kurye haber verdi, {p} tam saatinde.",
                         "{p} beklediğimden önce geldi.", "{p} teslimatı çok düzenliydi."],
 ("kargo_teslimat", "-"): ["{p} geç geldi.", "Teslimat çok gecikti {p} için.", "Kurye {p} getirmedi, aradım ulaşılamadı.", "{p} bir gün sonra geldi, söz verilen saat geçti.", "Kargo yavaş, {p} üç gün sürdü.", "Kurye kapıda beklemeden gitmiş, {p} gelmedi.",
                         "{p} siparişi yanlış adrese gitmiş.", "{p} için saatlerce bekledim."],
 ("kargo_teslimat", "0"): ["{p} salı günü geldi.", "{p} akşam diliminde teslim edildi.", "{p} kurye ile geldi."],
 ("fiyat", "+"): ["{p} fiyatı çok uygun.", "Bu fiyata bu kalite {p} için süper.", "{p} ucuz ve kaliteli.", "Fiyat performans {p} için çok iyi.", "{p} marketten daha ucuza geldi.", "{p} için ödediğime değdi.",
                  "{p} indirimde yakaladım, çok memnunum.", "{p} makul bir fiyata."],
 ("fiyat", "-"): ["{p} çok pahalı.", "{p} fiyatı kaliteye göre yüksek.", "Bu fiyata {p} almaya değmez.", "{p} marketten daha pahalı.", "Fiyatı fahiş {p} için.", "{p} için çok para verdim.",
                  "{p} fiyatı geçen haftadan çok arttı.", "{p} için ödediğim ücret yüksekti."],
 ("fiyat", "0"): ["{p} kilosu 40 TL idi.", "{p} fiyatı etikette yazıyordu.", "{p} indirim kodu ile aldım."],
}
GENEL_P = ["Genel olarak memnun kaldım.", "Tavsiye ederim.", "Yine sipariş vereceğim.", "Çok beğendik."]
GENEL_N = ["Bir daha sipariş vermem.", "Memnun kalmadım.", "Tavsiye etmem.", "Hayal kırıklığı oldu."]
NEUT = ["Bu hafta ikinci kez sipariş verdim.", "Sipariş ilk kez denedim.", "Sitede ürün fotoğrafı vardı."]
PRODUCTS = ["domates", "salatalık", "muz", "elma", "portakal", "çilek", "havuç", "patates", "mandalina", "marul", "biber", "limon", "üzüm", "mantar", "karpuz", "maydanoz"]
ASCII = str.maketrans("çğıöşüÇĞİÖŞÜ", "cgiosuCGIOSU")

def noise(text: str, rnd: random.Random) -> str:
    if rnd.random() < 0.40: text = text.lower()
    if rnd.random() < 0.25: text = text.translate(ASCII)
    if rnd.random() < 0.08 and len(text) > 12:
        i = rnd.randrange(3, len(text) - 3); text = text[:i] + text[i + 1:]
    return text

def make(rnd: random.Random, test_only: bool, held_out: bool):
    """Bir yorum üret. held_out: kalıp havuzunun son 2 kalıbı (yalnızca test); değilse ilk 6 kalıp."""
    n = rnd.choice([1, 1, 2, 2, 3])
    clauses, topics, score = [], set(), 0
    prod = rnd.choice(PRODUCTS)
    used = set()
    for _ in range(n):
        topic = rnd.choice(TOPICS)
        if topic in used: continue
        used.add(topic)
        pol = rnd.choices(["+", "-", "0"], weights=[4, 4, 2])[0]
        pool = P[(topic, pol)]
        variants = pool[6:] if (held_out and pol != "0") else pool[:6] if pol != "0" else pool
        c = rnd.choice(variants).replace("{p}", prod if rnd.random() < .7 else "ürün")
        clauses.append(c); topics.add(topic); score += {"+": 1, "-": -1, "0": 0}[pol]
        if pol == "-" and topic in ("tazelik_olgunluk", "ezik_hasar") and rnd.random() < 0.25:
            pass
    if not clauses: return make(rnd, test_only, held_out)
    pols = [c for c in clauses]
    sentiment = "olumlu" if score > 0 else "olumsuz" if score < 0 else ("nötr")
    if rnd.random() < 0.25 and sentiment != "nötr":
        clauses.append(rnd.choice(GENEL_P if sentiment == "olumlu" else GENEL_N))
    if rnd.random() < 0.12: clauses.append(rnd.choice(NEUT))
    if rnd.random() < 0.3: rnd.shuffle(clauses)
    text = noise(" ".join(clauses), rnd)
    return {"text": text, "sentiment": sentiment, "topics": sorted(topics), "product": prod, "synthetic": True}

def main():
    rnd = random.Random(2026)
    out = Path(__file__).parent / "data"; out.mkdir(exist_ok=True)
    seen, splits = set(), {"train": [], "dev": [], "test": []}
    def fill(name, n, held_frac):
        while len(splits[name]) < n:
            r = make(rnd, name == "test", rnd.random() < held_frac)
            if r["text"] in seen: continue
            seen.add(r["text"]); r["held_out_patterns"] = False
            splits[name].append(r)
    fill("train", 480, 0.0); fill("dev", 160, 0.0); fill("test", 160, 0.5)
    for k, rows in splits.items():
        (out / f"{k}.jsonl").write_text("\n".join(json.dumps(r, ensure_ascii=False) for r in rows) + "\n", encoding="utf-8")
        from collections import Counter
        print(k, len(rows), dict(Counter(r["sentiment"] for r in rows)), {t: sum(t in r["topics"] for r in rows) for t in TOPICS})

if __name__ == "__main__":
    import sys; sys.stdout.reconfigure(encoding="utf-8"); main()
