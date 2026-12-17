"""Cevaplanabilirlik sınıflandırıcısı: "ilk sıradaki cümle soruyu gerçekten cevaplıyor mu?"

Girdi: eval/kb/features.jsonl (C# KbEval üretir; yalnızca dev satırları eğitime girer).
Etiket: ilk cümle altın cevaplardan biri mi (cevaplanamaz sorularda her zaman 0).
Model: standartlaştırılmış öznitelikler + lojistik regresyon. İki değişken: "full" (embedding'li) ve "bm25".
Eşik: dev'de 5 katlı çapraz tahminlerle, cevaplanamaz soruya cevap verme oranı ≤ %3 iken gereksiz devretmeyi en aza indiren en düşük eşik.
Çıktı: model/answerability/answerability-lr-v1.json + model/registry.json + ml/retrieval/data/answerability_parity.jsonl

    dotnet run --project tests/Eval -- --kb && python ml/retrieval/train_answerability.py && dotnet run --project tests/Eval -- --kb
"""
from __future__ import annotations

import json
import sys
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
from sklearn.linear_model import LogisticRegression
from sklearn.model_selection import StratifiedKFold

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml"))
import registry  # noqa: E402

OUT = ROOT / "model" / "answerability" / "answerability-lr-v1.json"
FEATURES = {
    "full": ["bm25", "cos", "coverage", "q_number", "q_yesno", "s_number", "number_match", "margin", "cos_margin",
             "doc_oov", "max_coverage3", "agreement"],
    "bm25": ["bm25", "coverage", "q_number", "q_yesno", "s_number", "number_match", "margin", "doc_oov", "max_coverage3"],
}
MAX_UNANSWERABLE_ANSWERED = 0.03


def fit(X, y):
    mean, scale = X.mean(axis=0), X.std(axis=0) + 1e-9
    m = LogisticRegression(C=1.0, max_iter=2000).fit((X - mean) / scale, y)
    return m, mean, scale


def prob(m, mean, scale, X):
    return m.predict_proba((X - mean) / scale)[:, 1]


def choose_threshold(p, label, answerable):
    best = None
    for t in np.arange(0.05, 0.99, 0.01):
        ans = p >= t
        un_rate = (ans & ~answerable).sum() / max(1, (~answerable).sum())
        esc = (~ans & answerable).sum() / max(1, answerable.sum())
        wrong = (ans & answerable & (label == 0)).sum() / max(1, answerable.sum())
        if un_rate <= MAX_UNANSWERABLE_ANSWERED and (best is None or esc < best[1] - 1e-12):
            best = (round(float(t), 2), float(esc), float(un_rate), float(wrong))
    return best


def main() -> None:
    rows = [json.loads(l) for l in (ROOT / "eval" / "kb" / "features.jsonl").read_text(encoding="utf-8").splitlines() if l.strip()]
    kb = json.loads((ROOT / "eval" / "kb" / "results.json").read_text(encoding="utf-8"))
    model = {"name": "answerability-lr", "version": "1.0.0", "fusion": kb["fusion"],
             "trained_at": datetime.now(timezone.utc).isoformat(timespec="seconds")}
    report, parity = {}, []
    for variant, feats in FEATURES.items():
        dev = [r for r in rows if r["variant"] == variant and r["split"] == "dev"]
        if not dev:
            print(f"{variant}: öznitelik yok (embedding kapalı mı?)")
            continue
        X = np.array([[r["features"][f] for f in feats] for r in dev])
        y = np.array([r["label"] for r in dev])
        answerable = np.array([r["answerable"] for r in dev])
        # Eşik çapraz tahminlerle seçilir (aynı veride eğitip eşik seçmek iyimser olurdu).
        oof = np.zeros(len(dev))
        for tr, te in StratifiedKFold(5, shuffle=True, random_state=0).split(X, y):
            m, mu, sc = fit(X[tr], y[tr])
            oof[te] = prob(m, mu, sc, X[te])
        t, esc, un, wrong = choose_threshold(oof, y, answerable)
        # İkinci çalışma noktası ("veto"): gereksiz devretme ≤ %15 iken cevaplanamaz soruya cevabı en aza indiren eşik.
        veto = None
        for tv in np.arange(0.01, 0.99, 0.01):
            ans = oof >= tv
            e = (~ans & answerable).sum() / max(1, answerable.sum())
            u = (ans & ~answerable).sum() / max(1, (~answerable).sum())
            if e <= 0.15 and (veto is None or u < veto[2] - 1e-12):
                veto = (round(float(tv), 2), float(e), float(u))
        print(f"{variant}: veto eşiği {veto[0]}  dev (çapraz) gereksiz devretme {veto[1]:.1%}, cevaplanamaza cevap {veto[2]:.1%}")
        m, mu, sc = fit(X, y)
        model[variant] = {"features": feats, "weights": [float(w) for w in m.coef_[0]], "bias": float(m.intercept_[0]),
                          "mean": [float(v) for v in mu], "scale": [float(v) for v in sc], "threshold": t, "veto": veto[0]}
        report[variant] = {"threshold": t, "veto": veto[0], "dev_oof_veto_needless_escalation": veto[1],
                           "dev_oof_veto_unanswerable_answered": veto[2], "dev_oof_needless_escalation": esc, "dev_oof_unanswerable_answered": un,
                           "dev_oof_wrong_sentence": wrong, "n_dev": len(dev),
                           "weights": dict(zip(feats, [round(float(w), 3) for w in m.coef_[0]]))}
        for r, p in zip(dev[:30], prob(m, mu, sc, X[:30])):
            parity.append({"variant": variant, "features": r["features"], "prob": float(p)})
        print(f"{variant}: eşik {t}  dev (çapraz) gereksiz devretme {esc:.1%}, cevaplanamaza cevap {un:.1%}, yanlış cümle {wrong:.1%}")
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(json.dumps(model, ensure_ascii=False, indent=1), encoding="utf-8")
    pdir = ROOT / "ml" / "retrieval" / "data"
    pdir.mkdir(parents=True, exist_ok=True)
    with (pdir / "answerability_parity.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for p in parity:
            f.write(json.dumps(p) + "\n")
    (ROOT / "ml" / "retrieval" / "answerability_metrics.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    registry.upsert({"name": "answerability-lr", "version": "1.0.0", "task": "answerability", "status": "active",
                     "file": "model/answerability/answerability-lr-v1.json", "input": "arama öznitelikleri", "classes": ["no", "yes"],
                     "thresholds": {v: report[v]["threshold"] for v in report}, "metrics": report,
                     "data_card": "ml/retrieval/MODEL_CARD.md", "model_card": "ml/retrieval/MODEL_CARD.md", "created_at": model["trained_at"]})
    print(f"model: {OUT}")


if __name__ == "__main__":
    main()
