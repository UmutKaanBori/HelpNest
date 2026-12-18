"""Soru eğilimi artış tespiti ölçümü (eklenti seti Prompt 07). SENTETİK 12 haftalık küme-sayım serileri.

Haftalık sayımlar aşırı yayılımlı (negatif binom, α = 0,15) üretilir; 8 küme, taban oranları var olan değerlendirme mesajlarının konu dağılımından
(ml/trends/rates.json: eval/conversations.jsonl niyet sayımları → haftalık oran). 9–12. haftalara bilinen büyüklükte artışlar enjekte edilir
(1,5×, 2×, 3×, 5×; bir hafta sürenler ve 3 hafta boyunca basamak basamak büyüyen "yükselen" artışlar).
Yöntem: son 8 haftalık tabana göre NB/Poisson üst kuyruk olasılığı < eşik ve sayım ≥ 5. Taban: sayım ≥ 2 × geçen haftanın sayımı ve ≥ 5.
Eşik DEV simülasyonlarında (tohum 0–99) seçilir: haftalık yanlış alarm ≤ 1 koşuluyla en yüksek yakalama. TEST: tohum 100–299.
Çıktı: ml/trends/results.json ve C# paritesi için ml/trends/parity.json.
"""
from __future__ import annotations
import json, sys
from pathlib import Path
import numpy as np
from scipy import stats

ROOT = Path(__file__).resolve().parents[2]
ALPHA_TRUE = 0.15
ALPHA_PRIOR = 0.15
MIN_COUNT = 5

def nb_sf(x: int, mu: float, alpha: float) -> float:
    """P(X ≥ x). α = 0 → Poisson."""
    if x <= 0: return 1.0
    if alpha < 1e-9: return float(stats.poisson.sf(x - 1, mu))
    r = 1 / alpha; p = r / (r + mu)
    return float(stats.nbinom.sf(x - 1, r, p))

def baseline(hist: list[int], mode: str):
    m = max(float(np.mean(hist)), 0.5)
    if mode == "poisson": return m, 0.0
    v = float(np.var(hist, ddof=1)) if len(hist) > 1 else m
    a_hat = max(0.0, (v - m) / (m * m))
    return m, float(np.clip((len(hist) * a_hat + len(hist) * ALPHA_PRIOR) / (2 * len(hist)), 0.0, 2.0))  # kuramsal α'ya doğru küçültme

def detect(hist: list[int], x: int, p_thr: float, mode: str) -> tuple[bool, float, float, float]:
    m, a = baseline(hist, mode)
    p = nb_sf(x, m, a)
    return (p < p_thr and x >= MIN_COUNT and x >= 1.5 * m), p, m, a

def rule2x(prev: int, x: int) -> bool:
    return x >= 2 * prev and x >= MIN_COUNT

def simulate(seed: int, rates, weeks=12, n_spikes=5):
    rng = np.random.default_rng(seed)
    K = len(rates)
    r = 1 / ALPHA_TRUE
    counts = np.array([[rng.negative_binomial(r, r / (r + rates[k])) for _ in range(weeks)] for k in range(K)])
    spikes = []  # (küme, başlangıç haftası, büyüklük, tür)
    used = set()
    for _ in range(n_spikes):
        for _try in range(50):
            k = int(rng.integers(K)); w0 = int(rng.integers(8, weeks - 2)); kind = rng.choice(["tek", "yukselen"])
            span = [w0] if kind == "tek" else [w0, w0 + 1, w0 + 2]
            if any((k, w) in used or (k, w - 1) in used or (k, w + 1) in used for w in span): continue
            mag = float(rng.choice([1.5, 2.0, 3.0, 5.0]))
            for i, w in enumerate(span):
                f = mag if kind == "tek" else 1 + (mag - 1) * (i + 1) / 3   # yükselen: üç haftada tam büyüklüğe
                counts[k, w] = rng.negative_binomial(r, r / (r + rates[k] * f)); used.add((k, w))
            spikes.append((k, w0, mag, str(kind)))
            break
    return counts, spikes

def run(seeds, rates, p_thr, mode):
    """Dönüş: yakalama (büyüklüğe göre), haftalık yanlış alarm, gecikme (hafta) — yöntem ve 2× kural için."""
    res = {"model": {"hit": {}, "n": {}, "fa": 0, "weeks": 0, "delay": []}, "rule2x": {"hit": {}, "n": {}, "fa": 0, "weeks": 0, "delay": []}}
    for sd in seeds:
        counts, spikes = simulate(sd, rates)
        K, W = counts.shape
        spike_cells = set()
        for k, w0, mag, kind in spikes:
            for w in ([w0] if kind == "tek" else [w0, w0 + 1, w0 + 2]): spike_cells.add((k, w))
        alerts = {"model": set(), "rule2x": set()}
        for k in range(K):
            for w in range(8, W):
                hist = [int(c) for c in counts[k, w - 8:w]]; x = int(counts[k, w])
                if detect(hist, x, p_thr, mode)[0]: alerts["model"].add((k, w))
                if rule2x(int(counts[k, w - 1]), x): alerts["rule2x"].add((k, w))
        for name in alerts:
            R = res[name]
            R["weeks"] += W - 8
            R["fa"] += len([c for c in alerts[name] if c not in spike_cells])
            for k, w0, mag, kind in spikes:
                span = [w0] if kind == "tek" else [w0, w0 + 1, w0 + 2]
                first = next((i for i, w in enumerate(span) if (k, w) in alerts[name]), None)
                key = f"{mag}x"
                R["n"][key] = R["n"].get(key, 0) + 1
                if first is not None: R["hit"][key] = R["hit"].get(key, 0) + 1; R["delay"].append(first) if kind == "yukselen" else None
    return res

def summarize(R):
    n = sum(R["n"].values()); hit = sum(R["hit"].values())
    return {"yakalama": round(hit / max(1, n), 4), "yakalama_buyukluge_gore": {k: round(R["hit"].get(k, 0) / v, 3) for k, v in sorted(R["n"].items())},
            "haftalik_yanlis_alarm": round(R["fa"] / R["weeks"], 4), "yukselen_artista_gecikme_hafta": round(float(np.mean(R["delay"])), 3) if R["delay"] else None, "artis_sayisi": n}

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    rates = json.loads((Path(__file__).parent / "rates.json").read_text(encoding="utf-8"))["weekly_rates"]
    dev_seeds, test_seeds = range(0, 100), range(100, 300)
    grid = []
    for mode in ("poisson", "nb"):
        for p_thr in (0.3, 0.2, 0.15, 0.1, 0.07, 0.05, 0.02, 0.01, 0.005, 0.001):
            R = run(dev_seeds, rates, p_thr, mode)["model"]
            grid.append({"mode": mode, "p": p_thr, **summarize(R)})
    rule_dev = summarize(run(dev_seeds, rates, 0.05, "poisson")["rule2x"])
    budget = rule_dev["haftalik_yanlis_alarm"]   # adil karşılaştırma: 2× kuralının dev yanlış alarm bütçesi
    ok = [g for g in grid if g["haftalik_yanlis_alarm"] <= budget]
    best = max(ok, key=lambda g: (g["yakalama"], -g["haftalik_yanlis_alarm"])) if ok else min(grid, key=lambda g: g["haftalik_yanlis_alarm"])
    test = run(test_seeds, rates, best["p"], best["mode"])
    # 2× kural, aynı yanlış alarm bütçesinde adil karşılaştırma için: kural tek ayarlı olduğundan olduğu gibi raporlanır
    out = {"note": "SENTETİK sayım serileri; aşırı yayılım ve artışlar üreteçte bilerek konuldu.", "setup": {"clusters": len(rates), "weekly_rates": rates, "weeks": 12, "baseline_weeks": 8, "min_count": MIN_COUNT,
           "alpha_true": ALPHA_TRUE, "alpha_prior": ALPHA_PRIOR, "dev_seeds": "0-99", "test_seeds": "100-299", "spikes_per_series": 5, "selection": "dev: 2× kuralının dev yanlış alarm bütçesini (haftalık %.4f) aşmadan en yüksek yakalama" % budget},
           "selected": {"mode": best["mode"], "p_threshold": best["p"]}, "dev_rule2x": rule_dev, "dev_grid": grid, "test": {"model": summarize(test["model"]), "kural_2x": summarize(test["rule2x"])}}
    (Path(__file__).parent / "results.json").write_text(json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8")
    # C# paritesi: aynı geçmiş/sayım için p değeri ve karar
    rng = np.random.default_rng(5); cases = []
    for _ in range(40):
        hist = [int(v) for v in rng.negative_binomial(6, 6 / (6 + rng.uniform(1, 15)), size=8)]; x = int(rng.integers(0, 40))
        flag, p, m, a = detect(hist, x, best["p"], best["mode"])
        cases.append({"hist": hist, "x": x, "flag": bool(flag), "p": p, "mean": m, "alpha": a})
    (Path(__file__).parent / "parity.json").write_text(json.dumps({"p_threshold": best["p"], "mode": best["mode"], "alpha_prior": ALPHA_PRIOR, "min_count": MIN_COUNT, "cases": cases}), encoding="utf-8")
    print("seçilen:", best["mode"], best["p"])
    print(json.dumps(out["test"], ensure_ascii=False, indent=1))
    for g in grid: print(g["mode"], g["p"], g["yakalama"], g["haftalik_yanlis_alarm"])

if __name__ == "__main__":
    main()
