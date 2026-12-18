"""Olağandışı iade oranı ölçümü (eklenti seti Prompt 04). **Veri SENTETİK.**

Üreteç (Prompt 06 genişletecek): mağaza başına müşteriler; sipariş sayısı negatif binom (çoğu müşteri 1–3 sipariş),
dürüst müşteri iade olasılığı Beta(1, 24) (ortalama %4), kötüye kullanan profiller (%3) Beta(6, 9) (ortalama %40) ve
kısa aralıklı talepler. Kaynak mağazalar dev/test olarak ayrılır.

Yöntemler:
- Taban: ham oran r/n > X (X dev'de seçilir).
- Ampirik Bayes: önsel Beta(m·k, (1−m)·k), m = mağazanın genel iade oranı, k = önsel gücü (dev'de seçilir);
  sinyal: sonsal Beta(m·k + r, (1−m)·k + n − r) dağılımının %5 alt sınırı > c · m (c dev'de seçilir).
Seçim ölçütü (dev): az siparişli (≤ 3) dürüst müşterilerde yanlış alarm ≤ %1 koşuluyla en yüksek duyarlılık.
Çıktı: ml/fraud/rate_results.json
"""
from __future__ import annotations

import json
from pathlib import Path

import numpy as np
from scipy.stats import beta

ROOT = Path(__file__).resolve().parents[2]


def store(rng, n_customers=1500, abuse_share=0.03):
    n = rng.negative_binomial(1.2, 0.35, n_customers) + 1
    abuser = rng.random(n_customers) < abuse_share
    p = np.where(abuser, rng.beta(6, 9, n_customers), rng.beta(1, 24, n_customers))
    r = rng.binomial(n, p)
    return n, r, abuser


def eb_lower(n, r, m, k, q=0.05):
    return beta.ppf(q, m * k + r, (1 - m) * k + n - r)


def evaluate(stores, method, param):
    flags, truth, few = [], [], []
    for n, r, ab in stores:
        m = max(r.sum() / n.sum(), 1e-3)
        if method == "raw":
            f = (r / n) > param
        else:
            k, c = param
            f = (eb_lower(n, r, m, k) > c * m) & (r >= 1)
        flags.append(f); truth.append(ab); few.append(n <= 3)
    f, t, fw = np.concatenate(flags), np.concatenate(truth), np.concatenate(few)
    tp, fp = (f & t).sum(), (f & ~t).sum()
    return {"flagged": int(f.sum()), "precision": round(float(tp / max(1, f.sum())), 4), "recall": round(float(tp / max(1, t.sum())), 4),
            "false_alarm_honest": round(float(fp / max(1, (~t).sum())), 4), "false_alarm_honest_few_orders": round(float((f & ~t & fw).sum() / max(1, (~t & fw).sum())), 4)}


def precision_at_k(stores, method, param):
    """Mağaza başına k = gerçek kötüye kullanan sayısı kadar en yüksek skorlu müşteride kesinlik (eşikten bağımsız sıralama)."""
    hits, total = 0, 0
    for n, r, ab in stores:
        m = max(r.sum() / n.sum(), 1e-3)
        score = r / n if method == "raw" else eb_lower(n, r, m, param[0]) / m
        k = int(ab.sum()); top = np.argsort(-score, kind="stable")[:k]
        hits += int(ab[top].sum()); total += k
    return round(hits / max(1, total), 4)


def main():
    rng = np.random.default_rng(11)
    dev = [store(rng) for _ in range(10)]
    test = [store(rng) for _ in range(10)]
    # Taban: X ızgarası
    raw_grid = [0.2, 0.3, 0.4, 0.5, 0.6, 0.75, 0.9, 0.99]
    raw_ok = [(x, evaluate(dev, "raw", x)) for x in raw_grid]
    raw_ok = [t for t in raw_ok if t[1]["false_alarm_honest_few_orders"] <= 0.01] or [max(raw_ok, key=lambda t: -t[1]["false_alarm_honest_few_orders"])]
    x_best = max(raw_ok, key=lambda t: t[1]["recall"])[0]
    eb_grid = [(k, c) for k in (5, 10, 20, 40, 80) for c in (1.5, 2, 3, 4, 6)]
    eb_ok = [(p, evaluate(dev, "eb", p)) for p in eb_grid]
    eb_ok = [t for t in eb_ok if t[1]["false_alarm_honest_few_orders"] <= 0.01]
    p_best = max(eb_ok, key=lambda t: (t[1]["recall"], t[1]["precision"]))[0]
    report = {
        "note": "SENTETİK veri (rate_eval.py üreteci); gerçek mağaza verisi değildir.",
        "generator": {"stores_dev": len(dev), "stores_test": len(test), "customers_per_store": 1500, "abuse_share": 0.03,
                      "honest_return_p": "Beta(1,24) ~ %4", "abuser_return_p": "Beta(6,9) ~ %40", "orders": "1 + NegBin(1.2, 0.35)"},
        "baseline_raw_rate": {"threshold": x_best, "dev": evaluate(dev, "raw", x_best), "test": evaluate(test, "raw", x_best),
                              "precision_at_k_test": precision_at_k(test, "raw", x_best)},
        "empirical_bayes": {"prior_strength_k": p_best[0], "multiplier_c": p_best[1], "quantile": 0.05, "dev": evaluate(dev, "eb", p_best),
                            "test": evaluate(test, "eb", p_best), "precision_at_k_test": precision_at_k(test, "eb", p_best)},
        "selection": "dev: az siparişli dürüst müşteride yanlış alarm ≤ %1 koşuluyla en yüksek duyarlılık",
        # Aynı duyarlılığı taban yöntemle almak için gereken ham oran eşiğinde yanlış alarm (karşılaştırma)
        "baseline_at_eb_recall": None,
        "scipy_beta_ppf_reference": [[q, a, b, float(beta.ppf(q, a, b))] for q, a, b in ((0.05, 1.2, 24.0), (0.05, 5.8, 22.2), (0.05, 0.8, 19.2), (0.5, 3, 7), (0.95, 2.5, 40))],
    }
    eb_rec = report["empirical_bayes"]["dev"]["recall"]
    cands = [(x, evaluate(dev, "raw", x)) for x in np.round(np.arange(0.05, 1.0, 0.01), 2)]
    near = [t for t in cands if t[1]["recall"] >= eb_rec]
    if near:
        x2 = max(near, key=lambda t: t[0])[0]
        report["baseline_at_eb_recall"] = {"threshold": float(x2), "test": evaluate(test, "raw", float(x2))}
    (ROOT / "ml" / "fraud" / "rate_results.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({k: v for k, v in report.items() if k not in ("scipy_beta_ppf_reference",)}, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main()
