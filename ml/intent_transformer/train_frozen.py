"""Yaklaşım C (yerel): dondurulmuş multilingual-e5-small kodlayıcı + lojistik regresyon başı.

İnce ayarlı transformer (dbmdz/bert-base-turkish-cased) GPU ister; betiği `train_colab_finetune.py`. Bu dosya CPU'da
çalışan, aynı ONNX kodlayıcıyı kullanan ölçülebilir bir C sürümüdür. Eğitim verisi, çapraz uydurma, kalibrasyon ve eşik
seçimi Prompt 03 ile aynıdır (ml/intent/train.py yardımcıları).

    python ml/intent_transformer/train_frozen.py
Çıktı: model/intent/intent-e5-v1.json, model/registry.json ("intent-e5"), ml/intent_transformer/metrics.json, data/parity.jsonl
"""
from __future__ import annotations

import hashlib
import json
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
import onnxruntime as ort
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import accuracy_score, f1_score
from tokenizers import Tokenizer

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml" / "intent"))
sys.path.insert(0, str(ROOT / "ml"))
import generate_data  # noqa: E402
import registry  # noqa: E402
from common import ACTION_INTENTS, INTENTS, normalize  # noqa: E402
from train import decision_cost, ece, fit_temperature, softmax  # noqa: E402

HERE = Path(__file__).resolve().parent
EMB = ROOT / "model" / "embedding" / "multilingual-e5-small"
OUT = ROOT / "model" / "intent" / "intent-e5-v1.json"


class Encoder:
    def __init__(self) -> None:
        self.tok = Tokenizer.from_file(str(EMB / "tokenizer.json"))
        self.sess = ort.InferenceSession(str(EMB / "model_int8.onnx"))

    def __call__(self, texts: list[str], batch: int = 64) -> np.ndarray:
        out = []
        for i in range(0, len(texts), batch):
            enc = [self.tok.encode("query: " + t).ids[:256] for t in texts[i:i + batch]]
            L = max(len(e) for e in enc)
            ids = np.ones((len(enc), L), dtype=np.int64)
            mask = np.zeros((len(enc), L), dtype=np.int64)
            for j, e in enumerate(enc):
                ids[j, :len(e)] = e
                mask[j, :len(e)] = 1
            h = self.sess.run(None, {"input_ids": ids, "attention_mask": mask, "token_type_ids": np.zeros_like(ids)})[0]
            v = (h * mask[..., None]).sum(1) / mask.sum(1, keepdims=True)
            out.append(v / np.linalg.norm(v, axis=1, keepdims=True))
        return np.vstack(out)


def read(p: Path) -> list[dict]:
    return [json.loads(l) for l in p.read_text(encoding="utf-8").splitlines() if l.strip()]


def main() -> None:
    data = ROOT / "ml" / "intent" / "data" / "v1"
    train, val = read(data / "train.jsonl"), read(data / "val.jsonl")
    enc = Encoder()
    t0 = time.perf_counter()
    Xtr = enc([r["text"] for r in train])
    Xv = enc([r["text"] for r in val])
    print(f"kodlama: {len(train) + len(val)} metin, {time.perf_counter() - t0:.0f} s")
    y, yv = [r["intent"] for r in train], [r["intent"] for r in val]

    # Çapraz uydurma: dev mesajı ve yakın kopyaları kendi katında eğitimden çıkar (ml/intent/train.py ile aynı kural).
    keys = sorted({normalize(r["text"]) for r in val})
    fold_of = {k: i % 5 for i, k in enumerate(sorted(keys, key=lambda k: hashlib.sha1(k.encode()).hexdigest()))}
    vfold = np.array([fold_of[normalize(r["text"])] for r in val])
    def folds(r):
        n = normalize(r["text"])
        s = {fold_of[k] for k in keys if k == n or generate_data.near(n, k)}
        if r.get("dev_key") in fold_of:
            s.add(fold_of[r["dev_key"]])
        return s
    tr_folds = [folds(r) for r in train]

    grid, cache = {}, {}
    for c in (1.0, 10.0, 100.0, 300.0, 1000.0):
        logits = np.zeros((len(val), len(INTENTS)))
        for k in range(5):
            idx = [i for i, f in enumerate(tr_folds) if k not in f]
            m = LogisticRegression(C=c, max_iter=3000).fit(Xtr[idx], [y[i] for i in idx])
            te = np.where(vfold == k)[0]
            logits[te] = m.decision_function(Xv[te])
        classes = list(m.classes_)
        pred = [classes[i] for i in logits.argmax(1)]
        grid[c] = float(f1_score(yv, pred, average="macro"))
        cache[c] = logits
        print(f"C={c}: çapraz uydurma dev makro F1 {grid[c]:.3f}")
    c_best = max(grid, key=grid.get)
    final = LogisticRegression(C=c_best, max_iter=3000).fit(Xtr, y)
    classes = list(final.classes_)
    assert sorted(classes) == sorted(INTENTS)
    logits = cache[c_best]
    yidx = np.array([classes.index(t) for t in yv])
    temp = fit_temperature(logits, yidx)
    cal = softmax(logits / temp)
    (HERE / "oof_dev.json").write_text(json.dumps({"classes": classes, "labels": yv, "probs": cal.round(6).tolist()}), encoding="utf-8")
    best = (float("inf"), 0.5, 0.5, 0.1, {})
    for a in np.arange(0.30, 0.96, 0.05):
        for i in np.arange(0.20, 0.96, 0.05):
            for b in np.arange(0.05, min(a, i), 0.05):
                cst, cnt = decision_cost(cal, yidx, classes, a, i, b)
                if cst < best[0] - 1e-9:
                    best = (cst, round(float(a), 2), round(float(i), 2), round(float(b), 2), cnt)
    cost, t1, tinfo, t2, counts = best
    pred = [classes[i] for i in cal.argmax(1)]
    model = {"name": "intent-e5", "version": "1.0.0", "classes": classes, "encoder": "embedding-e5-small", "prefix": "query: ",
             "coef": [[float(f"{v:.7g}") for v in row] for row in final.coef_], "intercept": [float(f"{v:.7g}") for v in final.intercept_],
             "temperature": temp, "thresholds": {"clarify_action": t1, "clarify_info": tinfo, "escalate": t2},
             "trained_at": datetime.now(timezone.utc).isoformat(timespec="seconds")}
    OUT.write_text(json.dumps(model, separators=(",", ":")), encoding="utf-8")
    # Eşitlik referansı: Python kodlayıcı vektörü + dışa aktarılan ağırlıklar (C# vektörü int8 çekirdek farkıyla ~%0,3 sapar).
    W, bvec = np.array(model["coef"]), np.array(model["intercept"])
    probs = softmax((Xv[:50] @ W.T + bvec) / temp)
    (HERE / "data").mkdir(exist_ok=True)
    with (HERE / "data" / "parity.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for r, p in zip(val[:50], probs):
            f.write(json.dumps({"text": r["text"], "label": classes[int(p.argmax())], "probs": [float(x) for x in p]}, ensure_ascii=False) + "\n")
    metrics = {"C": c_best, "grid_oof_dev_f1": grid, "dev_accuracy": float(accuracy_score(yv, pred)), "dev_macro_f1": float(f1_score(yv, pred, average="macro")),
               "temperature": temp, "ece_before": ece(softmax(logits), yidx), "ece_after": ece(cal, yidx),
               "thresholds": {"clarify_action": t1, "clarify_info": tinfo, "escalate": t2, "dev_mean_cost": cost, "dev_decisions": counts},
               "size_bytes": OUT.stat().st_size, "encoder_size_bytes": (EMB / "model_int8.onnx").stat().st_size}
    (HERE / "metrics.json").write_text(json.dumps(metrics, indent=2), encoding="utf-8")
    registry.upsert({"name": "intent-e5", "version": "1.0.0", "task": "intent", "status": "shadow", "file": str(OUT.relative_to(ROOT)).replace("\\", "/"),
                     "input": "Türkçe metin → embedding-e5-small", "classes": classes,
                     "calibration": {"method": "temperature", "temperature": temp, "ece_before": metrics["ece_before"], "ece_after": metrics["ece_after"]},
                     "thresholds": model["thresholds"], "metrics": {"oof_dev_macro_f1": grid[c_best]},
                     "data_card": "ml/intent/DATA_CARD.md", "model_card": "docs/deney-raporu.md", "created_at": model["trained_at"]})
    print(f"seçilen C={c_best}  T={temp}  eşikler işlem={t1} bilgi={tinfo} devret={t2}  {counts}")


if __name__ == "__main__":
    main()
