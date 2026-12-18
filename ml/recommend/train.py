"""Birlikte alınanlar (eklenti seti Prompt 06): birliktelik kuralları (destek, güven, lift) ve öğe tabanlı kosinüs.

Zamana göre bölme: son 2 ay test, öncesi eğitim. Eşik ve yöntem dev bölümünde (eğitimin son ayı) seçilir. Biri dışarıda:
test sepetinden bir ürün gizlenir, kalanlardan ilk 3 tahmin edilir. Metrikler Hit@3, MRR@10, katalog kapsama.
Taban: en popüler ürünler; aynı kategoriden rastgele ürün.

Kullanım:
  python ml/recommend/train.py                               # sentetik veri (ml/data/generate_orders.py, tohum 7) → model/recommend/rules.json
  python ml/recommend/train.py --orders x.csv --catalog c.csv --out cand.json --active model/recommend/rules.json
      (yeniden eğitim: x.csv = order_id,created_at,item satırları; gölge karşılaştırma sonucu çıktıda "shadow")
"""
from __future__ import annotations
import argparse, csv, json, math, random, sys
from collections import Counter, defaultdict
from datetime import date, datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml" / "data"))

def month_index(d: date, d0: date) -> int:
    return (d.year - d0.year) * 12 + d.month - d0.month

def fit(baskets, min_count: int, categories: dict[str, str]):
    cnt, co = Counter(), defaultdict(Counter)
    for b in baskets:
        for a in b:
            cnt[a] += 1
            for c in b:
                if c != a: co[a][c] += 1
    n = max(1, len(baskets))
    rules, cos = {}, {}
    for a, row in co.items():
        lst, cl = [], []
        for b, k in row.items():
            conf = k / cnt[a]; lift = conf / (cnt[b] / n)
            if k >= min_count and lift > 1: lst.append((b, round(conf, 4), round(lift, 3), k))
            cl.append((b, round(k / math.sqrt(cnt[a] * cnt[b]), 4), k))
        rules[a] = sorted(lst, key=lambda x: (-x[1], -x[2]))[:10]
        cos[a] = sorted([x for x in cl if x[2] >= min_count], key=lambda x: -x[1])[:10]
    popular = [s for s, _ in cnt.most_common()]
    cat_pop = defaultdict(list)
    for s in popular: cat_pop[categories.get(s, "?")].append(s)
    return {"rules": rules, "cos": cos, "popular": popular, "category_popular": dict(cat_pop), "count": dict(cnt), "n": n}

def table(model, method: str, k=5) -> dict:
    src = model["rules"] if method == "rules" else model["cos"]
    return {a: [[b, s] for b, s, *_ in lst[:k]] for a, lst in src.items()}

def recommend_from_table(tab: dict, pop: list[str], cat_pop: dict, categories: dict, basket: list[str], k=3) -> list[str]:
    score = defaultdict(float)
    for a in basket:
        for b, s in tab.get(a, []):
            if b not in basket: score[b] = max(score[b], s)
    ranked = [b for b, _ in sorted(score.items(), key=lambda x: -x[1])]
    # Soğuk başlangıç: kategori içi popülerlik, sonra genel popülerlik
    for c in dict.fromkeys(categories.get(a, "?") for a in basket):
        ranked += [s for s in cat_pop.get(c, []) if s not in basket and s not in ranked]
    ranked += [s for s in pop if s not in basket and s not in ranked]
    return ranked[:k]

def evaluate(predict, baskets, catalog_size: int, seed=11):
    rnd = random.Random(seed)
    hits = mrr = n = 0
    shown = set()
    for b in baskets:
        if len(b) < 2: continue
        b = sorted(b); hidden = rnd.choice(b); rest = [x for x in b if x != hidden]
        top = predict(rest, 10)
        n += 1
        if hidden in top[:3]: hits += 1
        if hidden in top: mrr += 1 / (top.index(hidden) + 1)
        shown.update(top[:3])
    return {"n": n, "hit_at_3": round(hits / max(1, n), 4), "mrr_at_10": round(mrr / max(1, n), 4), "coverage": round(len(shown) / max(1, catalog_size), 4)}

def load_synthetic(seed=7):
    import generate_orders as g
    cat = g.load_catalog()
    data = g.generate(seed=seed, catalog=cat)
    items = defaultdict(set)
    for it in data["items"]: items[it["order_id"]].add(it["sku"])
    baskets = [(datetime.fromisoformat(o["created_at"]).date(), sorted(items[o["order_id"]])) for o in data["orders"]]
    return baskets, {p["sku"]: p["category"] for p in cat}, {"source": "sentetik (ml/data/generate_orders.py, tohum %d)" % seed, "synthetic": True}

def load_csv(orders_csv: str, catalog_csv: str | None):
    items = defaultdict(set); dates = {}
    for r in csv.DictReader(open(orders_csv, encoding="utf-8")):
        items[r["order_id"]].add(r["item"]); dates[r["order_id"]] = datetime.fromisoformat(r["created_at"].replace("Z", "")).date()
    cats = {r["item"]: r.get("category", "?") for r in csv.DictReader(open(catalog_csv, encoding="utf-8"))} if catalog_csv else {}
    return [(dates[k], sorted(v)) for k, v in items.items()], cats, {"source": "mağaza siparişleri (müşteri özetsiz, yalnızca ürün kimlikleri)", "synthetic": False}

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("--orders"); ap.add_argument("--catalog"); ap.add_argument("--out", default=str(ROOT / "model" / "recommend" / "rules.json"))
    ap.add_argument("--active", help="etkin model (gölge karşılaştırma)"); ap.add_argument("--register", action="store_true"); ap.add_argument("--seed", type=int, default=7)
    a = ap.parse_args()
    baskets, cats, source = load_csv(a.orders, a.catalog) if a.orders else load_synthetic(a.seed)
    baskets.sort()
    d0 = baskets[0][0]; last = month_index(baskets[-1][0], d0)
    test_from = last - 1                      # son 2 ay test
    train = [b for d, b in baskets if month_index(d, d0) < test_from]
    test = [b for d, b in baskets if month_index(d, d0) >= test_from]
    dev_tr = [b for d, b in baskets if month_index(d, d0) < test_from - 1]
    dev = [b for d, b in baskets if month_index(d, d0) == test_from - 1]
    universe = sorted({s for _, b in baskets for s in b} | set(cats))
    n_cat = len(universe)

    # Dev: yöntem ve en az birlikte görülme sayısı
    grid = []
    for mc in (1, 2, 3, 5, 10, 20, 40):
        m = fit(dev_tr, mc, cats)
        for method in ("rules", "itemcf"):
            tab = table(m, "rules" if method == "rules" else "cos")
            r = evaluate(lambda bs, k: recommend_from_table(tab, m["popular"], m["category_popular"], cats, bs, k), dev, n_cat)
            grid.append({"method": method, "min_count": mc, **r})
    MIN_EVAL = 30  # değerlendirme sepeti alt sınırı: daha azıyla Hit@3 anlamsız; model etkinleşmez
    dev_ok = bool(grid) and max(r["n"] for r in grid) >= MIN_EVAL
    best = max(grid, key=lambda r: (r["hit_at_3"], r["coverage"])) if dev_ok else {"method": "rules", "min_count": 2, "hit_at_3": None}

    # Test: eğitim (ilk 10 ay) → test (son 2 ay)
    m = fit(train, best["min_count"], cats)
    tab = table(m, "rules" if best["method"] == "rules" else "cos")
    res = {"model": evaluate(lambda bs, k: recommend_from_table(tab, m["popular"], m["category_popular"], cats, bs, k), test, n_cat)}
    res["popular"] = evaluate(lambda bs, k: [s for s in m["popular"] if s not in bs][:k], test, n_cat)
    rr = random.Random(3)
    def rand_cat(bs, k):
        pool = [s for s in universe if cats.get(s) in {cats.get(x) for x in bs} and s not in bs]
        rr.shuffle(pool); return pool[:k]
    res["random_same_category"] = evaluate(rand_cat, test, n_cat)
    other = "itemcf" if best["method"] == "rules" else "rules"
    tab2 = table(m, "rules" if other == "rules" else "cos")
    res[other] = evaluate(lambda bs, k: recommend_from_table(tab2, m["popular"], m["category_popular"], cats, bs, k), test, n_cat)

    # Gölge karşılaştırma: etkin model aynı test bölümünde
    shadow = None
    if a.active and Path(a.active).exists():
        act = json.loads(Path(a.active).read_text(encoding="utf-8"))
        act_res = evaluate(lambda bs, k: recommend_from_table(act["table"], act["popular"], act["category_popular"], cats, bs, k), test, n_cat)
        shadow = {"active": act_res, "candidate": res["model"], "promote": res["model"]["hit_at_3"] >= act_res["hit_at_3"]}

    # Etkinleştirme kararı: yeterli değerlendirme verisi ve (gölge varsa) etkin modelden kötü olmama, yoksa popülerlik tabanını geçme
    enough = dev_ok and res["model"]["n"] >= MIN_EVAL
    if not enough: reason = f"yetersiz değerlendirme verisi (dev sepeti {'yeterli' if dev_ok else 'yetersiz'}, test sepeti {res['model']['n']} < {MIN_EVAL})"
    elif shadow: reason = "aday etkin modelden kötü değil" if shadow["promote"] else "aday etkin modelden kötü"
    else: reason = "popülerlik tabanını geçti" if res["model"]["hit_at_3"] > res["popular"]["hit_at_3"] else "popülerlik tabanını geçemedi"
    promote = enough and (shadow["promote"] if shadow else res["model"]["hit_at_3"] > res["popular"]["hit_at_3"])
    if shadow: shadow["promote"] = promote

    # Çalışma zamanı tablosu: değerlendirmeden sonra bütün veriyle
    full = fit([b for _, b in baskets], best["min_count"], cats)
    out = {
        "name": "recommend-assoc", "version": datetime.now().strftime("%Y.%m.%d-%H%M"), "method": best["method"], "min_count": best["min_count"],
        "trained_on": {**source, "baskets": len(baskets), "start": baskets[0][0].isoformat(), "end": baskets[-1][0].isoformat()},
        "split": {"train_baskets": len(train), "test_baskets": len(test), "dev_baskets": len(dev), "rule": "zamana göre: son 2 ay test, ondan önceki ay dev"},
        "dev_grid": grid, "test": res, "shadow": shadow, "promote": promote, "promote_reason": reason,
        "table": table(full, "rules" if best["method"] == "rules" else "cos"), "popular": full["popular"][:20], "category_popular": {k: v[:10] for k, v in full["category_popular"].items()},
        "note": "SENTETİK veride bulunan birliktelikler üreteçte bilerek konuldu (ml/data/DATA_CARD.md); başarı değil beklenen sonuçtur." if source["synthetic"] else "",
    }
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    Path(a.out).write_text(json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8")
    if a.register:
        import hashlib
        reg_path = ROOT / "model" / "registry.json"
        reg = json.loads(reg_path.read_text(encoding="utf-8"))
        raw = Path(a.out).read_bytes()
        entry = {"name": "recommend-assoc", "version": out["version"], "task": "recommendation", "status": "active",
                 "file": Path(a.out).resolve().relative_to(ROOT).as_posix(), "input": "sepetteki ürün anahtarları (sku)", "classes": [],
                 "metrics": {"test": res, "method": best["method"], "min_count": best["min_count"], "synthetic": source["synthetic"]},
                 "data_card": "ml/data/DATA_CARD.md", "model_card": "ml/recommend/RAPOR.md", "created_at": datetime.now().astimezone().isoformat(timespec="seconds"),
                 "sha256": hashlib.sha256(raw).hexdigest(), "size_bytes": len(raw)}
        # Kayıt defterinin geri kalanı olduğu gibi kalsın: yalnızca bu girdinin metni değiştirilir/eklenir.
        raw_text = reg_path.read_bytes().decode("utf-8"); crlf = "\r\n" in raw_text; text = raw_text.replace("\r\n", "\n")
        block = json.dumps(entry, ensure_ascii=False, indent=2).replace("\n", "\n    ")
        import re
        m = re.search(r',?\n    \{\n      "name": "recommend-assoc".*?\n    \}(?=,?\n)', text, re.S)
        if m:
            text = text[:m.start()] + ("," if m.group(0).startswith(",") else "") + "\n    " + block + text[m.end():]
        else:
            end = text.rindex("\n  ]")
            text = text[:end] + ",\n    " + block + text[end:]
        json.loads(text)
        reg_path.write_bytes((text.replace("\n", "\r\n") if crlf else text).encode("utf-8"))
        print("kayıt defterine yazıldı:", entry["version"])
    print(f"seçilen: {best['method']} min_count={best['min_count']} (dev hit@3 {best['hit_at_3']}); etkinleştirme: {promote} ({reason})")
    for k, v in res.items(): print(f"  test {k:22s} hit@3 {v['hit_at_3']:.3f}  mrr@10 {v['mrr_at_10']:.3f}  kapsama {v['coverage']:.3f}  (n={v['n']})")
    if shadow: print("gölge:", json.dumps(shadow))

if __name__ == "__main__":
    main()
