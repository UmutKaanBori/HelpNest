"""Talep tahmini (eklenti seti Prompt 07). SENTETİK sipariş geçmişi (ml/data/generate_orders.py, tohum 7) üzerinde ürün başına günlük satış miktarı.

Hedef: ürün başına gün sonu satış miktarı, ufuk 1–7 gün. Kayan başlangıçlı geri test: son 12 hafta, her hafta başında yeniden eğitim.
En eski 4 hafta DEV (aşırı yayılım katsayısı ve ürün başına model/taban seçimi), son 8 hafta TEST (rapor).
Taban: mevsimsel naif (geçen haftanın aynı günü) ve 4 haftalık aynı gün ortalaması.
Modeller: Poisson GLM ve gradyan artırma (HistGradientBoosting, Poisson kaybı; ONNX'e aktarılır). İkisinde de belirsizlik negatif binomdan:
ortalama tahmin μ, aşırı yayılım α (Var = μ + αμ²) dev'de hacim gruplarına göre kestirilir, P10/P90 NB nicelleri.
Kullanım: python ml/forecast/forecast.py [--export]
"""
from __future__ import annotations
import argparse, json, math, sys, warnings
from collections import defaultdict
from datetime import date, datetime, timedelta
from pathlib import Path
import numpy as np
from scipy import stats
from sklearn.ensemble import HistGradientBoostingRegressor
from sklearn.linear_model import PoissonRegressor

warnings.filterwarnings("ignore")
ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml" / "data"))
import generate_orders as g  # noqa: E402

FEATURES = ["h", "dow", "month", "holiday", "pre_holiday", "campaign", "last", "ma7", "ma28", "same_dow_1", "same_dow_mean4", "same_dow_2"]
MU_BUCKETS = [0.5, 2.0]   # μ < 0.5 | 0.5–2 | ≥ 2 için ayrı α
MARGIN = 0.95              # az satılan üründe HGB, en iyi tabandan dev WAPE'de en az %5 iyi değilse taban kullanılır
LOW_DAILY = 2.0           # dev'de günlük ortalama satış bunun altındaysa "az satılan"

def daily_series(seed=7):
    cat = g.load_catalog()
    data = g.generate(seed=seed, catalog=cat)
    d0 = date.fromisoformat(data["start"]); d1 = date.fromisoformat(data["end"])
    days = [d0 + timedelta(days=i) for i in range((d1 - d0).days)]
    idx = {d: i for i, d in enumerate(days)}
    skus = [p["sku"] for p in cat]
    y = {s: np.zeros(len(days)) for s in skus}
    order_day = {o["order_id"]: datetime.fromisoformat(o["created_at"]).date() for o in data["orders"]}
    for it in data["items"]:
        y[it["sku"]][idx[order_day[it["order_id"]]]] += it["qty"]
    camp_set = set(data["campaigns"])
    hol = np.array([1.0 if d.isoformat() in g.HOLIDAYS else 0.0 for d in days])
    pre = np.array([1.0 if any((d + timedelta(days=k)).isoformat() in g.HOLIDAYS for k in (1, 2)) and d.isoformat() not in g.HOLIDAYS else 0.0 for d in days])
    camp = np.array([1.0 if d.isoformat() in camp_set else 0.0 for d in days])
    return days, skus, y, hol, pre, camp, cat

def features(y: np.ndarray, o: int, h: int, days, hol, pre, camp) -> list[float]:
    """Çıkış anı o (dahil) itibarıyla bilinenlerle, hedef gün t = o + h için öznitelikler. Gelecek değer kullanılmaz (C# aynı tanımı kullanır)."""
    t = o + h
    k = math.ceil(h / 7)
    s1 = y[t - 7 * k] if t - 7 * k >= 0 else 0.0
    s2 = y[t - 7 * (k + 1)] if t - 7 * (k + 1) >= 0 else 0.0
    m4 = np.mean([y[t - 7 * (k + j)] for j in range(4) if t - 7 * (k + j) >= 0] or [0.0])
    return [h, days[t].weekday(), days[t].month, hol[t], pre[t], camp[t], y[o], y[max(0, o - 6):o + 1].mean(), y[max(0, o - 27):o + 1].mean(), s1, m4, s2]

def build(y, origins, days, hol, pre, camp):
    X, Y, meta = [], [], []
    for o in origins:
        for h in range(1, 8):
            if o + h >= len(days): continue
            X.append(features(y, o, h, days, hol, pre, camp)); Y.append(y[o + h]); meta.append((o, h))
    return np.array(X, float), np.array(Y, float), meta

def glm_matrix(X):
    oh = np.eye(7)[X[:, 1].astype(int)]
    return np.column_stack([oh, np.sin(2 * np.pi * X[:, 2] / 12), np.cos(2 * np.pi * X[:, 2] / 12), X[:, 3], X[:, 4], X[:, 5], X[:, 0] / 7,
                            *[np.log1p(X[:, i]) for i in range(6, 12)]])

def fit_models(Xtr, Ytr, seed=0):
    return {"glm": PoissonRegressor(alpha=1e-3, max_iter=500).fit(glm_matrix(Xtr), Ytr),
            "hgb": HistGradientBoostingRegressor(loss="poisson", max_iter=200, learning_rate=0.06, max_leaf_nodes=15, min_samples_leaf=40, random_state=seed).fit(Xtr, Ytr)}

def mu_all(ms, X):
    return {"naif": X[:, 9], "ort4": X[:, 10], "glm": ms["glm"].predict(glm_matrix(X)), "hgb": np.maximum(ms["hgb"].predict(X), 1e-6)}

def bucket(mu): return 0 if mu < MU_BUCKETS[0] else 1 if mu < MU_BUCKETS[1] else 2

def fit_alpha(mus, ys):
    """Aşırı yayılım α, hacim grubu başına moment kestirimi: Σ((y−μ)²−μ)/Σμ². Üst/alt sınırlı."""
    out = []
    for b in range(3):
        sel = [(m, v) for m, v in zip(mus, ys) if bucket(m) == b]
        if len(sel) < 30: out.append(0.5); continue
        m = np.array([s[0] for s in sel]); v = np.array([s[1] for s in sel])
        out.append(float(np.clip(np.sum((v - m) ** 2 - m) / np.sum(m ** 2), 0.02, 5.0)))
    return out

def interval(mu: float, alphas, qs=(0.1, 0.9)):
    a = alphas[bucket(mu)]; r = 1 / a; p = r / (r + max(mu, 1e-6))
    return [float(stats.nbinom.ppf(q, r, p)) for q in qs]

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(); ap.add_argument("--export", action="store_true"); ap.add_argument("--seed", type=int, default=7)
    a = ap.parse_args()
    days, skus, y, hol, pre, camp, cat = daily_series(a.seed)
    n = len(days); weeks = 12
    origins_w = [n - 1 - 7 * weeks + 7 * w for w in range(weeks)]
    methods = ["naif", "ort4", "glm", "hgb"]
    rows = []  # (hafta, sku, h, gerçek, {yöntem: μ})
    for w, o in enumerate(origins_w):
        tro = range(35, o - 7 + 1)
        Xtr = np.vstack([build(y[s], tro, days, hol, pre, camp)[0] for s in skus]); Ytr = np.concatenate([build(y[s], tro, days, hol, pre, camp)[1] for s in skus])
        ms = fit_models(Xtr, Ytr)
        for s in skus:
            X, Y, meta = build(y[s], [o], days, hol, pre, camp)
            mu = mu_all(ms, X)
            for i, (_, h) in enumerate(meta): rows.append((w, s, h, Y[i], {m: float(mu[m][i]) for m in methods}))
        print(f"hafta {w + 1}/{weeks} tamam", flush=True)
    dev = [r for r in rows if r[0] < 4]; test = [r for r in rows if r[0] >= 4]

    alphas = {m: fit_alpha([r[4][m] for r in dev], [r[3] for r in dev]) for m in ("glm", "hgb")}

    def metrics(sel, m):
        yy = np.array([r[3] for r in sel]); mu = np.array([r[4][m] for r in sel]); nv = np.array([r[4]["naif"] for r in sel])
        res = {"wape": round(float(np.abs(yy - mu).sum() / max(1e-9, yy.sum())), 4), "mase_vs_naif": round(float(np.abs(yy - mu).mean() / max(1e-9, np.abs(yy - nv).mean())), 4), "n": len(sel)}
        if m in alphas:
            iv = [interval(x, alphas[m]) for x in mu]
            res["coverage_p10_p90"] = round(float(np.mean([lo <= v <= hi for v, (lo, hi) in zip(yy, iv)])), 4)
            res["mean_interval_width"] = round(float(np.mean([hi - lo for lo, hi in iv])), 3)
        return res

    # Ürün başına seçim (dev): HGB yalnızca en iyi tabandan belirgin iyiyse (WAPE ≤ %95), değilse taban
    sel_model = {}
    for s in skus:
        sel = [r for r in dev if r[1] == s]
        w = {m: metrics(sel, m)["wape"] for m in methods}
        base = min(("naif", "ort4"), key=lambda m: w[m])
        daily = float(sum(r[3] for r in sel) / max(1, len(sel)))   # satır = ürün × gün × ufuk; ortalama günlük satış
        pick = "hgb" if (daily >= LOW_DAILY or w["hgb"] <= MARGIN * w[base]) else base   # yalnızca az satılan üründe tabana dönülebilir
        sel_model[s] = {"model": pick, "base": base, "dev_volume": float(sum(r[3] for r in sel)), "dev_wape": w}

    rep = {m: metrics(test, m) for m in methods}
    chosen = lambda r: r[4][sel_model[r[1]]["model"]]
    yy = np.array([r[3] for r in test]); mu_sel = np.array([chosen(r) for r in test]); nv = np.array([r[4]["naif"] for r in test])
    ivs = [interval(chosen(r), alphas["hgb"]) if sel_model[r[1]]["model"] == "hgb" else None for r in test]
    rep["secili_urun_basina"] = {"wape": round(float(np.abs(yy - mu_sel).sum() / yy.sum()), 4), "mase_vs_naif": round(float(np.abs(yy - mu_sel).mean() / np.abs(yy - nv).mean()), 4), "n": len(test),
                                 "hgb_urun": sum(1 for v in sel_model.values() if v["model"] == "hgb"), "tabanli_urun": sum(1 for v in sel_model.values() if v["model"] != "hgb"),
                                 "hgb_secilenlerde_kapsama": round(float(np.mean([lo <= v <= hi for v, iv in zip(yy, ivs) if iv for lo, hi in [iv]])), 4)}
    vol = {s: sum(r[3] for r in test if r[1] == s) for s in skus}
    cut = sorted(vol.values())[len(skus) // 3]
    seg = {}
    for name, sel in (("az_satilan", [r for r in test if vol[r[1]] <= cut]), ("cok_satilan", [r for r in test if vol[r[1]] > cut])):
        seg[name] = {m: metrics(sel, m) for m in methods}
        ys = np.array([r[3] for r in sel]); ms_ = np.array([chosen(r) for r in sel]); nv_ = np.array([r[4]["naif"] for r in sel])
        seg[name]["secili"] = {"wape": round(float(np.abs(ys - ms_).sum() / max(1e-9, ys.sum())), 4), "mase_vs_naif": round(float(np.abs(ys - ms_).mean() / max(1e-9, np.abs(ys - nv_).mean())), 4)}
        seg[name]["urun"] = len({r[1] for r in sel}); seg[name]["gunluk_ortalama"] = round(float(ys.mean()), 2)
    by_h = {h: {m: metrics([r for r in test if r[2] == h], m)["wape"] for m in methods} for h in range(1, 8)}
    result = {
        "note": "SENTETİK veri (ml/data/generate_orders.py, tohum 7). Haftanın günü, tatil ve kampanya desenleri üreteçte bilerek konuldu; başarı kısmen beklenen sonuçtur.",
        "setup": {"products": len(skus), "days": n, "backtest_weeks": weeks, "dev_weeks": 4, "test_weeks": 8, "horizon_days": "1-7", "retrain": "her hafta başında", "mu_buckets": MU_BUCKETS, "margin": MARGIN, "low_daily": LOW_DAILY},
        "alpha_from_dev": alphas, "test": rep, "segments": seg, "wape_by_horizon": by_h, "per_product_selection": sel_model,
    }
    out_dir = ROOT / "ml" / "forecast"
    (out_dir / "results.json").write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
    print(json.dumps({"alpha": alphas, "test": rep}, ensure_ascii=False, indent=1))
    print(json.dumps({k: {m: v[m] for m in ("naif", "ort4", "glm", "hgb", "secili")} | {"urun": v["urun"], "ort": v["gunluk_ortalama"]} for k, v in seg.items()}, ensure_ascii=False))
    print("seçim:", {m: sum(1 for v in sel_model.values() if v["model"] == m) for m in ("hgb", "naif", "ort4")})
    if a.export: export(days, skus, y, hol, pre, camp, sel_model, alphas, out_dir)

def export(days, skus, y, hol, pre, camp, sel_model, alphas, out_dir):
    """Nihai model: son çıkış anına kadar bütün veriyle eğit; HGB → ONNX; seçim tablosu, α ve takvim → meta.json; parite örnekleri."""
    from skl2onnx import to_onnx
    n = len(days); o_last = n - 8
    origins = range(35, o_last + 1)
    Xtr = np.vstack([build(y[s], origins, days, hol, pre, camp)[0] for s in skus]); Ytr = np.concatenate([build(y[s], origins, days, hol, pre, camp)[1] for s in skus])
    ms = fit_models(Xtr, Ytr)
    mdir = ROOT / "model" / "forecast"; mdir.mkdir(parents=True, exist_ok=True)
    onx = to_onnx(ms["hgb"], Xtr[:1].astype(np.float32), target_opset={"": 17, "ai.onnx.ml": 3})
    (mdir / "hgb-poisson.onnx").write_bytes(onx.SerializeToString())
    sample = []
    for s in ("domates", "elma", "kudret-nari"):
        X, Y, meta = build(y[s], [n - 15], days, hol, pre, camp)
        sample.append({"sku": s, "origin_index": n - 15, "history": y[s][: n - 14].tolist(), "x": X.tolist(), "mu": ms["hgb"].predict(X).tolist(),
                       "p10_p90": [interval(float(m), alphas["hgb"]) for m in ms["hgb"].predict(X)]})
    (mdir / "parity.json").write_text(json.dumps({"features": FEATURES, "start": days[0].isoformat(), "samples": sample}), encoding="utf-8")
    meta = {"name": "forecast-hgb", "features": FEATURES, "alpha": alphas["hgb"], "mu_buckets": MU_BUCKETS, "margin": MARGIN, "low_daily": LOW_DAILY,
            "selection": {s: {"model": v["model"], "base": v["base"]} for s, v in sel_model.items()}, "trained_until": days[o_last].isoformat(), "synthetic": True,
            "calendar": {"holidays": sorted(g.HOLIDAYS), "note": "Türkiye resmî tatil ve bayramları (2025–2026), dosyadan. Kampanya günleri mağazadan gelir."}}
    (mdir / "meta.json").write_text(json.dumps(meta, ensure_ascii=False, indent=1), encoding="utf-8")
    sys.path.insert(0, str(ROOT / "ml" / "common"))
    from registry import register
    res = json.loads((out_dir / "results.json").read_text(encoding="utf-8"))
    register("forecast-hgb", datetime.now().strftime("%Y.%m.%d"), "forecast", mdir / "hgb-poisson.onnx", "12 öznitelik (ml/forecast/forecast.py FEATURES)", {"test": res["test"], "synthetic": True, "horizon_days": "1-7"},
             "ml/data/DATA_CARD.md", "ml/forecast/RAPOR.md")
    print("dışa aktarıldı:", mdir)

if __name__ == "__main__":
    main()
