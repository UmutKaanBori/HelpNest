"""Aktarım riski modeli: görüşmenin ilk mesajından temsilci gerektirme olasılığı (Gelen Kutusu önceliklendirmesi).

Veri: gerçek görüşme verisi henüz yok, bu yüzden **sentetik**: eval/conversations.jsonl ilk mesajları; etiket = beklenen rota "escalate".
Eğitim dev bölümü, AUC test bölümü. Öznitelikler (C# HandoffRiskModel ile aynı): niyet modeli tahmini (one-hot), niyet güveni,
olumsuz duygu sözcüğü sayısı, sipariş/kargo sözcüğü, ünlem/büyük harf, mesaj uzunluğu.
Kural karşılaştırması: projede `urgency_score` adlı bir alan bulunmadı. Karşılaştırma için mevcut kural tabanlı aktarım tetikleyicisi
(olay ve insan isteği anahtar kelimeleri) skor olarak kullanıldı.

    python ml/handoff_risk/train.py
Çıktı: model/handoff/handoff-risk-v1.json, ml/handoff_risk/metrics.json, model/registry.json ("handoff-risk")
"""
from __future__ import annotations

import json
import re
import sys
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import roc_auc_score

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml" / "intent"))
sys.path.insert(0, str(ROOT / "ml"))
import registry  # noqa: E402
from common import INTENTS, normalize  # noqa: E402
from train import MODEL_FILE, export_predict  # noqa: E402

NEGATIVE = ["kotu", "berbat", "rezalet", "sikayet", "gelmedi", "kayip", "kayboldu", "yanlis", "eksik", "hasarli", "kirik", "gecikti",
            "iade", "param", "cekildi", "dolandir", "magdur", "acil", "hala", "sinir", "memnun degil", "yok", "insan", "temsilci"]
ORDER = ["siparis", "kargo", "paket", "kurye", "teslim"]
RULE_CUES = ["temsilci", "canli destek", "insanla", "yanlis urun", "gelmedi", "eksik", "kayboldu", "sikayet", "iki kere", "cekildi",
             "hesabimi sil", "kargoda", "kurye"]


def raw_features(text: str, probs: np.ndarray, classes: list[str]) -> list[float]:
    n = normalize(text)
    onehot = [1.0 if classes[int(probs.argmax())] == c else 0.0 for c in classes]
    return onehot + [float(probs.max()), float(sum(n.count(w) for w in NEGATIVE)), float(any(w in n for w in ORDER)),
                     float("!" in text or sum(ch.isupper() for ch in text) > 0.5 * max(1, sum(ch.isalpha() for ch in text))),
                     min(len(n.split()), 30) / 30.0]


def rule_score(text: str) -> float:
    n = normalize(text)
    return float(sum(c in n for c in RULE_CUES))


def load(split: str):
    rows = []
    for line in (ROOT / "eval" / "conversations.jsonl").read_text(encoding="utf-8").splitlines():
        r = json.loads(line)
        if r["split"] == split:
            t = r["turns"][0] if "turns" in r else r
            rows.append((t["message"], t["expected_route"] == "escalate"))
    return rows


def main() -> None:
    model = json.loads(MODEL_FILE.read_text(encoding="utf-8"))
    classes = model["classes"]
    data = {}
    for split in ("dev", "test"):
        rows = load(split)
        probs = export_predict(model, [t for t, _ in rows])
        data[split] = (np.array([raw_features(t, p, classes) for (t, _), p in zip(rows, probs)]), np.array([y for _, y in rows]),
                       np.array([rule_score(t) for t, _ in rows]))
    X, y, _ = data["dev"]
    mean, scale = X.mean(0), X.std(0) + 1e-9
    lr = LogisticRegression(C=1.0, max_iter=3000).fit((X - mean) / scale, y)
    Xt, yt, rt = data["test"]
    p = lr.predict_proba((Xt - mean) / scale)[:, 1]
    metrics = {"data": "sentetik: eval ilk mesajları, etiket = beklenen rota escalate", "n_train_dev": int(len(y)), "n_test": int(len(yt)),
               "positive_rate_test": float(yt.mean()), "auc_model_test": float(roc_auc_score(yt, p)), "auc_rule_test": float(roc_auc_score(yt, rt)),
               "rule": "olay/insan isteği anahtar kelime sayısı (urgency_score alanı projede yok)"}
    names = [f"intent={c}" for c in classes] + ["confidence", "negative_words", "order_words", "shouting", "length"]
    out = ROOT / "model" / "handoff" / "handoff-risk-v1.json"
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps({"name": "handoff-risk", "version": "1.0.0", "features": names, "negative": NEGATIVE, "order": ORDER,
                               "weights": lr.coef_[0].tolist(), "bias": float(lr.intercept_[0]), "mean": mean.tolist(), "scale": scale.tolist(),
                               "trained_at": datetime.now(timezone.utc).isoformat(timespec="seconds")}, ensure_ascii=False), encoding="utf-8")
    (ROOT / "ml" / "handoff_risk" / "metrics.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2), encoding="utf-8")
    with (ROOT / "ml" / "handoff_risk" / "parity.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        rows = load("test")[:30]
        for (t, _), prob in zip(rows, p[:30]):
            f.write(json.dumps({"text": t, "prob": float(prob)}, ensure_ascii=False) + "\n")
    registry.upsert({"name": "handoff-risk", "version": "1.0.0", "task": "handoff-risk", "status": "active", "file": "model/handoff/handoff-risk-v1.json",
                     "input": "ilk müşteri mesajı + niyet modeli çıktısı", "classes": ["no", "yes"],
                     "metrics": {"auc_model_test": metrics["auc_model_test"], "auc_rule_test": metrics["auc_rule_test"], "data": metrics["data"]},
                     "data_card": "ml/handoff_risk/metrics.json", "model_card": "ml/handoff_risk/metrics.json"})
    print(json.dumps(metrics, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
