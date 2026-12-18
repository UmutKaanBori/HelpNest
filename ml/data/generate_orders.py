"""Ortak SENTETİK sipariş geçmişi üreteci (eklenti seti Prompt 06; 04 ve 07 de kullanır). Bütün desenler BİLEREK konuldu: ml/data/DATA_CARD.md.

Kullanım:
  python ml/data/generate_orders.py [--seed 7] [--start 2025-01-01] [--months 12] [--customers 900] [--out ml/data/out]
  python ml/data/generate_orders.py --woo-json ml/data/out/woo-orders.json --woo-limit 300   (WooCommerce'e aktarım için; wp-kur.php import-orders)
  python ml/data/generate_orders.py --sample-products adapters/woocommerce-plugin/sample-products.csv   (katalogdan WooCommerce içe aktarma CSV'si)
Aynı tohum aynı veriyi üretir (test: tests/... ve DATA_CARD.md'deki özet sayılar).
"""
from __future__ import annotations
import argparse, csv, hashlib, json, math, random
from datetime import date, datetime, timedelta
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

def load_catalog(path: Path = ROOT / "ml" / "data" / "catalog.csv") -> list[dict]:
    rows = list(csv.DictReader(path.open(encoding="utf-8")))
    for r in rows:
        r["price_kurus"] = round(float(r["price"]) * 100)
        r["months"] = list(range(1, 13)) if r["season"] == "all" else [int(m) for m in r["season"].split(";")]
        r["tags"] = [t.strip() for t in r["tags"].split(";") if t.strip()]
    return rows

# Sepet türleri: ürün → seçilme olasılığı (mevsim dışı ürün seçilmez). BİLEREK konulan birliktelikler.
BASKETS = {
    "salata": {"domates": .9, "salatalik": .85, "marul": .5, "maydanoz": .6, "limon": .45, "yesil-sogan": .35, "roka": .3, "dereotu": .15, "nar": .2, "sogan": .3},
    "kahvaltilik": {"domates": .7, "salatalik": .65, "zeytin": .55, "bal": .25, "sivri-biber": .35, "maydanoz": .25, "avokado": .2, "ceviz": .2, "yesil-sogan": .3},
    "meyve": {"elma": .6, "muz": .6, "portakal": .5, "mandalina": .5, "cilek": .45, "uzum": .4, "armut": .35, "kivi": .3, "seftali": .35, "karpuz": .35, "kiraz": .3, "mango": .15, "nar": .2},
    "corbalik": {"mercimek": .75, "sogan": .7, "havuc": .7, "patates": .55, "limon": .4, "pirasa": .3, "domates": .3, "brokoli": .2},
    "haftalik": {"domates": .7, "patates": .65, "sogan": .65, "salatalik": .5, "elma": .45, "muz": .45, "havuc": .35, "biber": 0, "dolmalik-biber": .35, "limon": .35,
                 "pirinc": .25, "bulgur": .25, "mantar": .2, "kabak": .25, "patlican": .25, "ispanak": .2, "sarimsak": .3, "maydanoz": .3, "mandalina": .3, "portakal": .3,
                 "brokoli": .15, "karnabahar": .15, "bamya": .1, "kudret-nari": .02, "greyfurt": .1, "kayisi": .08, "nane": .1, "dereotu": .1},
}
PROFILES = {"haftalik_duzenli": .35, "ara_sira": .45, "tek_seferlik": .20}
WEEKDAY = [0.85, 0.85, 0.9, 1.0, 1.35, 1.45, 0.6]  # pazartesi..pazar (cuma, cumartesi yüksek)
# Türkiye resmi tatil ve bayramları (2025 ve 2026)
HOLIDAYS = {d: n for n, ds in {
    "yilbasi": ["2025-01-01", "2026-01-01"], "23_nisan": ["2025-04-23", "2026-04-23"], "1_mayis": ["2025-05-01", "2026-05-01"], "19_mayis": ["2025-05-19", "2026-05-19"],
    "15_temmuz": ["2025-07-15", "2026-07-15"], "30_agustos": ["2025-08-30", "2026-08-30"], "29_ekim": ["2025-10-29", "2026-10-29"],
    "ramazan_bayrami": ["2025-03-30", "2025-03-31", "2025-04-01", "2026-03-20", "2026-03-21", "2026-03-22"],
    "kurban_bayrami": ["2025-06-06", "2025-06-07", "2025-06-08", "2025-06-09", "2026-05-27", "2026-05-28", "2026-05-29", "2026-05-30"],
}.items() for d in ds}

def h(s: str) -> str:
    return hashlib.sha256(s.encode()).hexdigest()[:16]

def day_factor(d: date, campaigns: set[date]) -> tuple[float, str]:
    iso = d.isoformat()
    f, tag = WEEKDAY[d.weekday()], ""
    if iso in HOLIDAYS:
        f *= 0.45; tag = "tatil:" + HOLIDAYS[iso]
    elif any((d + timedelta(days=k)).isoformat() in HOLIDAYS for k in (1, 2)):
        f *= 1.6; tag = "tatil_oncesi"
    if d in campaigns:
        f *= 1.8; tag = (tag + ";" if tag else "") + "kampanya"
    return f, tag

def generate(seed=7, start="2025-01-01", months=12, customers=900, abuse_share=0.03, catalog=None):
    rnd = random.Random(seed)
    cat = catalog or load_catalog()
    by_sku = {p["sku"]: p for p in cat}
    d0 = date.fromisoformat(start)
    d1 = date(d0.year + (d0.month - 1 + months) // 12, (d0.month - 1 + months) % 12 + 1, 1)
    days = [d0 + timedelta(days=i) for i in range((d1 - d0).days)]
    campaigns = set(rnd.sample(days, max(1, len(days) // 45)))
    custs = []
    for i in range(customers):
        prof = rnd.choices(list(PROFILES), weights=list(PROFILES.values()))[0]
        pref = {k: rnd.random() ** 2 for k in BASKETS}
        abuser = rnd.random() < abuse_share
        first = rnd.choice(days[: max(1, len(days) - 14)])
        custs.append({"hash": h(f"{seed}:musteri:{i}"), "profile": prof, "pref": pref, "abuser": abuser, "first": first,
                      "return_p": rnd.betavariate(6, 9) if abuser else rnd.betavariate(1, 24)})
    orders, items, returns = [], [], []
    oid = 1000
    photo_group = 0
    for c in custs:
        # Sipariş günleri: profile göre döngü; gün etkisi ve tatil/kampanya ile kabul-ret örneklemesi
        dates = []
        if c["profile"] == "tek_seferlik":
            dates = [c["first"]]
        else:
            gap = 7 if c["profile"] == "haftalik_duzenli" else 30
            d = c["first"]
            while d < d1:
                dates.append(d)
                d += timedelta(days=max(1, round(rnd.gauss(gap, gap * 0.25))))
                if c["profile"] == "haftalik_duzenli" and rnd.random() < 0.01: break  # kayıp müşteri
        for d in dates:
            f, tag = day_factor(d, campaigns)
            if rnd.random() > min(1.0, f / 1.45 * 0.9): continue
            btype = rnd.choices(list(BASKETS), weights=[c["pref"][k] + .05 for k in BASKETS])[0]
            lines = []
            for sku, p in BASKETS[btype].items():
                prod = by_sku.get(sku)
                if not prod or p <= 0 or d.month not in prod["months"]: continue
                # mevsimsellik: sezonun ortasında olasılık daha yüksek
                if rnd.random() < p:
                    unit = prod["unit"]
                    qty = 1 if unit in ("adet", "demet", "kutu", "paket", "file", "kavanoz") else rnd.choice([1, 1, 1, 2, 2, 3])
                    if unit in ("adet", "demet") and rnd.random() < 0.3: qty = 2
                    lines.append((sku, qty))
            if not lines: continue
            oid += 1
            t = datetime(d.year, d.month, d.day, rnd.choice(range(8, 23)), rnd.randrange(60))
            total = 0
            for sku, q in lines:
                price = by_sku[sku]["price_kurus"]
                if "kampanya" in tag: price = round(price * 0.9)
                items.append({"order_id": oid, "sku": sku, "qty": q, "unit_price_kurus": price})
                total += price * q
            orders.append({"order_id": oid, "customer_hash": c["hash"], "created_at": t.isoformat(), "basket": btype, "day_tag": tag, "total_kurus": total,
                           "synthetic": 1})
            if rnd.random() < c["return_p"]:
                sku = rnd.choice(lines)[0]
                if c["abuser"] and rnd.random() < 0.5 and photo_group:
                    pg = photo_group  # aynı fotoğrafın tekrar kullanılması (Prompt 04)
                else:
                    photo_group += 1; pg = photo_group
                quick = c["abuser"] and rnd.random() < 0.5
                returns.append({"order_id": oid, "customer_hash": c["hash"], "sku": sku, "photo_group": pg,
                                "minutes_after_delivery": rnd.randint(2, 25) if quick else rnd.randint(60, 2800), "abuser": int(c["abuser"])})
    customers_out = [{"customer_hash": c["hash"], "profile": c["profile"], "abuser": int(c["abuser"])} for c in custs]
    return {"orders": orders, "items": items, "returns": returns, "customers": customers_out,
            "campaigns": sorted(d.isoformat() for d in campaigns), "seed": seed, "start": d0.isoformat(), "end": d1.isoformat()}

def write_csv(path: Path, rows: list[dict]):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="") as f:
        if not rows: return
        w = csv.DictWriter(f, fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)

def sample_products_csv(path: Path, catalog):
    unit_tr = {"kg": "(kg)", "adet": "(adet)", "demet": "(demet)", "kutu": "(250 g)", "paket": "(paket)", "file": "(file)", "kavanoz": "(kavanoz)"}
    with path.open("w", encoding="utf-8", newline="") as f:
        w = csv.writer(f)
        w.writerow(["Type", "SKU", "Name", "Published", "Is featured?", "Visibility in catalog", "Short description", "Description", "Tax status", "In stock?", "Stock", "Regular price", "Categories", "Tags"])
        for p in catalog:
            w.writerow(["simple", "HN-" + p["sku"].upper(), f'{p["name"]} {unit_tr[p["unit"]]}', 1, 0, "visible", p["short"], p["description"], "taxable", 1, p["stock"], p["price"], p["category"], ", ".join(p["tags"])])

def main():
    import sys; sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("--seed", type=int, default=7); ap.add_argument("--start", default="2025-01-01"); ap.add_argument("--months", type=int, default=12)
    ap.add_argument("--customers", type=int, default=900); ap.add_argument("--out", default=str(ROOT / "ml" / "data" / "out"))
    ap.add_argument("--woo-json"); ap.add_argument("--woo-limit", type=int, default=300); ap.add_argument("--sample-products")
    a = ap.parse_args()
    cat = load_catalog()
    if a.sample_products:
        sample_products_csv(Path(a.sample_products), cat); print("yazıldı:", a.sample_products); return
    data = generate(a.seed, a.start, a.months, a.customers, catalog=cat)
    out = Path(a.out)
    for k in ("orders", "items", "returns", "customers"): write_csv(out / f"{k}.csv", data[k])
    (out / "meta.json").write_text(json.dumps({k: data[k] for k in ("seed", "start", "end", "campaigns")} | {"orders": len(data["orders"]), "items": len(data["items"]),
        "returns": len(data["returns"]), "note": "SENTETİK veri; gerçek mağaza verisi değildir."}, ensure_ascii=False, indent=2), encoding="utf-8")
    if a.woo_json:
        # Son N sipariş (müşteri özetiyle, kişisel bilgi yok). Her siparişte _helpnest_synthetic meta etiketi bulunur.
        last = data["orders"][-a.woo_limit:] if a.woo_limit else data["orders"]
        ids = {o["order_id"] for o in last}
        lines = {}
        for it in data["items"]:
            if it["order_id"] in ids: lines.setdefault(it["order_id"], []).append({"sku": "HN-" + it["sku"].upper(), "qty": it["qty"]})
        Path(a.woo_json).write_text(json.dumps([{"ref": o["order_id"], "customer_hash": o["customer_hash"], "created_at": o["created_at"], "lines": lines[o["order_id"]]} for o in last],
                                               ensure_ascii=False), encoding="utf-8")
    print(f"SENTETİK: {len(data['orders'])} sipariş, {len(data['items'])} kalem, {len(data['returns'])} iade, {len(data['customers'])} müşteri -> {out}")

if __name__ == "__main__":
    main()
