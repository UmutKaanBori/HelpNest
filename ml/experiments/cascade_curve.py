"""Kademeli yönlendirici τ eğrisi (yalnız dev, katdışı olasılıklar) ve deney grafikleri.

B: ml/intent/oof_dev.json (TF-IDF + LR), C: ml/intent_transformer/oof_dev.json (e5 + LR).
Kademe: B güveni ≥ τ ise B, değilse C. Beklenen gecikme = B + (C'ye düşen oran × C), süreler eval/results/bench.json'dan.
τ seçimi: en yüksek dev doğruluğu; eşitlikte en düşük beklenen gecikme.
Çıktılar: docs/img/cascade-tau.png, docs/img/accuracy-latency.png, ml/experiments/cascade_curve.json

    python ml/experiments/cascade_curve.py
"""
from __future__ import annotations

import json
from pathlib import Path

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402
import numpy as np  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]


def main() -> None:
    b = json.loads((ROOT / "ml" / "intent" / "oof_dev.json").read_text(encoding="utf-8"))
    c = json.loads((ROOT / "ml" / "intent_transformer" / "oof_dev.json").read_text(encoding="utf-8"))
    bench = json.loads((ROOT / "eval" / "results" / "bench.json").read_text(encoding="utf-8"))
    assert b["classes"] == c["classes"] and b["labels"] == c["labels"]
    classes, y = b["classes"], np.array([b["classes"].index(t) for t in b["labels"]])
    pb, pc = np.array(b["probs"]), np.array(c["probs"])
    lat_b, lat_c = bench["lr"]["mean_ms"], bench["e5"]["mean_ms"]
    acc_b, acc_c = float((pb.argmax(1) == y).mean()), float((pc.argmax(1) == y).mean())
    rows = []
    for tau in [0.0] + [round(x, 2) for x in np.arange(0.3, 1.0, 0.05)] + [0.99, 1.01]:
        use_b = pb.max(1) >= tau
        pred = np.where(use_b, pb.argmax(1), pc.argmax(1))
        share_c = float((~use_b).mean())
        rows.append({"tau": tau, "accuracy": float((pred == y).mean()), "share_c": share_c, "expected_ms": lat_b + share_c * lat_c})
    chosen = max(rows, key=lambda r: (round(r["accuracy"], 6), -r["expected_ms"]))
    out = {"acc_b": acc_b, "acc_c": acc_c, "lat_b_ms": lat_b, "lat_c_ms": lat_c, "curve": rows, "chosen": chosen}
    (ROOT / "ml" / "experiments" / "cascade_curve.json").write_text(json.dumps(out, indent=2), encoding="utf-8")
    print(f"B doğruluk {acc_b:.3f}, C doğruluk {acc_c:.3f}; seçilen τ={chosen['tau']} doğruluk {chosen['accuracy']:.3f}, C'ye düşen %{100 * chosen['share_c']:.1f}, beklenen {chosen['expected_ms']:.2f} ms")

    img = ROOT / "docs" / "img"
    img.mkdir(parents=True, exist_ok=True)
    fig, ax = plt.subplots(figsize=(6, 4))
    ax.plot([r["expected_ms"] for r in rows], [r["accuracy"] for r in rows], "o-", label="Kademeli (B → C), τ değişken")
    for r in rows:
        if r["tau"] in (0.0, 0.5, 0.8, 0.9, 0.95, 1.01) or r is chosen:
            ax.annotate(f"τ={r['tau']}", (r["expected_ms"], r["accuracy"]), fontsize=7, xytext=(4, -10), textcoords="offset points")
    ax.scatter([lat_b], [acc_b], marker="s", s=60, label="B: TF-IDF + LR", zorder=3)
    ax.scatter([lat_c], [acc_c], marker="^", s=60, label="C: e5 + LR", zorder=3)
    ax.scatter([chosen["expected_ms"]], [chosen["accuracy"]], marker="*", s=160, c="k", label=f"Seçilen τ={chosen['tau']}", zorder=4)
    ax.set_xlabel("Mesaj başına beklenen sınıflandırma süresi (ms, CPU)")
    ax.set_ylabel("Niyet doğruluğu (dev, katdışı)")
    ax.set_title("Doğruluk – gecikme (dev)")
    ax.grid(alpha=0.3)
    ax.legend(fontsize=7, loc="lower right")
    fig.tight_layout()
    fig.savefig(img / "cascade-tau.png", dpi=150)
    print(f"grafik: {img / 'cascade-tau.png'}")


if __name__ == "__main__":
    main()
