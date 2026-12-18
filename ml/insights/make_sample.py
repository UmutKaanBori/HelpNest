"""İçgörüler ekranı için SENTETİK örnek veri paketi (ml/insights/sample.json). Gerçek mağaza verisi yetersizken ekranın dolu görünmesi içindir ve
ekranda "örnek (sentetik) veri" etiketiyle gösterilir. Aynı C# analizleri (soru eğilimi, yorum, talep) bu girdilerle çalışır.

- questions: 9 küme, 70 günlük sayımlar (gün = bugünden geriye ofset). Kümelerden ikisinde son haftada bilinçli artış; biri ("Kapıda ödeme") ağırlıkla cevapsız.
- reviews: 60 günlük yorumlar (make_data.py kalıpları, farklı tohum); domates ve muzda son 30 günde ezik/olgunluk şikâyetleri bilinçli artırıldı; muzda iade de arttı.
- sales: ml/data/generate_orders.py (tohum 7) son 120 günün ürün başına günlük satışı; çıkış tarihi üretecin son günü (2025-12-31).
Çalıştırma: python ml/insights/make_sample.py
"""
import json, random, sys
from datetime import date, datetime, timedelta
from pathlib import Path
import numpy as np

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml" / "data")); sys.path.insert(0, str(ROOT / "ml" / "reviews"))
import generate_orders as g  # noqa: E402
import make_data as md  # noqa: E402

CLUSTERS = [
    ("Sipariş verme", 24, ["muz almak istiyorum", "iki kilo domates sipariş vermek istiyorum", "sepetime elma ekler misiniz"], 0.05),
    ("Sipariş iptali", 8, ["siparişimi iptal etmek istiyorum", "verdiğim siparişi iptal edebilir miyim", "iptal etmek istiyorum hazırlanıyor mu"], 0.1),
    ("Kargo ve iade kuralları", 8, ["iade süresi kaç gün", "kargo ücreti ne kadar", "ücretsiz kargo limiti nedir"], 0.1),
    ("Sepet değişikliği", 5, ["sepetimden muzu çıkarır mısınız", "sepetteki domatesi 3 kilo yapın", "sepete bir kilo daha ekleyin"], 0.05),
    ("Adres değişikliği", 5, ["adresimi değiştirmek istiyorum", "teslimat adresini güncelleyebilir miyim", "yanlış adres girdim düzeltmek istiyorum"], 0.1),
    ("Ürün fiyatı", 4, ["domatesin kilosu kaç tl", "çilek fiyatı nedir", "elma ne kadar"], 0.05),
    ("Stok sorusu", 3, ["çilek var mı", "mandalina stokta mı", "avokado ne zaman gelir"], 0.1),
    ("Sipariş durumu", 3, ["siparişim ne zaman gelir", "kargom nerede", "siparişim yola çıktı mı"], 0.05),
    ("Kapıda ödeme", 4, ["kapıda ödeme var mı", "teslimatta nakit ödeyebilir miyim", "kapıda kartla ödeme yapılıyor mu"], 0.75),
]
SPIKES = {"Kapıda ödeme": 3.2, "Adres değişikliği": 2.4}   # son haftada çarpan

def questions(rnd):
    r = 1 / 0.15; out = []
    for name, rate, ex, un in CLUSTERS:
        daily = []
        for off in range(70):
            lam = rate / 7 * (SPIKES.get(name, 1.0) if off < 7 else 1.0)
            n = int(rnd.negative_binomial(r, r / (r + lam))) if lam > 0 else 0
            daily.append({"offset": off, "n": n, "unanswered": int(rnd.binomial(n, un)) if n else 0})
        out.append({"name": name, "examples": ex, "daily": daily})
    return out

def reviews(rs):
    rows = []
    prods = [(101, "Domates"), (102, "Muz"), (103, "Çilek"), (104, "Elma"), (105, "Salatalık"), (106, "Portakal")]
    for off in range(60):
        for _ in range(int(rs.poisson(3))):
            pid, name = prods[rs.integers(len(prods))]
            recent = off < 30
            r = md.make(random.Random(int(rs.integers(1 << 30))), False, False)
            if recent and pid in (101, 102) and rs.random() < 0.55:      # bilinçli artan olumsuz tazelik/ezik şikâyeti
                topic = "tazelik_olgunluk" if pid == 102 else "ezik_hasar"
                pool = md.P[(topic, "-")][:6]
                r["text"] = random.Random(int(rs.integers(1 << 30))).choice(pool).replace("{p}", name.lower())
            else:
                r["text"] = r["text"].replace(r["product"], name.lower())
            rows.append({"product_id": pid, "product": name, "text": r["text"], "offset": off, "rating": int(rs.integers(1, 6))})
    returns = {"101": [4, 1], "102": [5, 1], "103": [0, 0], "104": [1, 1], "105": [0, 1], "106": [0, 0]}  # [son 30 gün, önceki 30 gün] çürük/ezik iade
    return rows, returns

def sales():
    cat = g.load_catalog(); data = g.generate(seed=7, catalog=cat)
    d1 = date.fromisoformat(data["end"]) - timedelta(days=1); d0 = d1 - timedelta(days=119)
    order_day = {o["order_id"]: datetime.fromisoformat(o["created_at"]).date() for o in data["orders"]}
    by = {}
    for it in data["items"]:
        d = order_day[it["order_id"]]
        if d0 <= d <= d1: by.setdefault(it["sku"], {}).setdefault(d.isoformat(), 0); by[it["sku"]][d.isoformat()] += it["qty"]
    keep = sorted(by, key=lambda s: -sum(by[s].values()))[:11] + ["kudret-nari"]
    products = []
    for s in keep:
        p = next(x for x in cat if x["sku"] == s)
        daily = [by.get(s, {}).get((d0 + timedelta(days=i)).isoformat(), 0) for i in range(120)]
        products.append({"sku": s, "name": f'{p["name"]} ({p["unit"]})', "unit": p["unit"], "stock": int(p["stock"]) if s not in ("domates",) else 60, "daily": daily})
    return {"origin": d1.isoformat(), "start": d0.isoformat(), "products": products}

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    rs = np.random.default_rng(11)
    rev, ret = reviews(rs)
    out = {"note": "SENTETİK örnek veri (ml/insights/make_sample.py); gerçek mağaza verisi değildir.", "questions": questions(rs), "reviews": rev, "damaged_returns": ret, "sales": sales()}
    (Path(__file__).parent / "sample.json").write_text(json.dumps(out, ensure_ascii=False), encoding="utf-8")
    print({k: (len(v) if isinstance(v, (list, dict)) else v) for k, v in out.items()}, "yorum:", len(rev))

if __name__ == "__main__":
    main()
