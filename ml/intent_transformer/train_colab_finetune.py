"""Yaklaşım C (GPU): dbmdz/bert-base-turkish-cased ince ayarı → ONNX → int8. Colab'da çalıştırılır; bu makinede çalıştırılmadı.

Colab (GPU çalışma zamanı):
    !git clone <depo> /content/HelpNest && cd /content/HelpNest
    !pip install -q transformers datasets onnx onnxruntime optimum[onnxruntime] scikit-learn
    !python ml/intent_transformer/train_colab_finetune.py --out /content/drive/MyDrive/HelpNest-model/intent-berturk
Çıktıları (model_int8.onnx, tokenizer.json, labels.json, metrics.json) yerelde model/intent-berturk/ altına koyun ve
ml/registry.py ile "intent-berturk" adıyla "shadow" durumda kaydedin. C# tarafında bu model için WordPiece belirteçleyici gerekir
(BERTurk WordPiece); E5IntentModel'deki ONNX çağrısı örnek alınabilir. Eğitim verisi ml/intent/data/v1/train.jsonl (test bölümü çıkarılmış).
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--base", default="dbmdz/bert-base-turkish-cased")
    ap.add_argument("--epochs", type=int, default=3)
    a = ap.parse_args()
    import numpy as np
    from datasets import Dataset
    from sklearn.metrics import f1_score
    from transformers import AutoModelForSequenceClassification, AutoTokenizer, Trainer, TrainingArguments

    rows = [json.loads(l) for l in (ROOT / "ml" / "intent" / "data" / "v1" / "train.jsonl").read_text(encoding="utf-8").splitlines() if l.strip()]
    val = [json.loads(l) for l in (ROOT / "ml" / "intent" / "data" / "v1" / "val.jsonl").read_text(encoding="utf-8").splitlines() if l.strip()]
    # Not: train içinde dev mesajları da var; buradaki dev skoru iyimserdir. Asıl ölçüm tests/Eval test bölümüyle yapılır.
    labels = sorted({r["intent"] for r in rows})
    lid = {l: i for i, l in enumerate(labels)}
    tok = AutoTokenizer.from_pretrained(a.base)
    enc = lambda b: tok(b["text"], truncation=True, max_length=64)
    tr = Dataset.from_list([{"text": r["text"], "label": lid[r["intent"]]} for r in rows]).map(enc, batched=True)
    va = Dataset.from_list([{"text": r["text"], "label": lid[r["intent"]]} for r in val]).map(enc, batched=True)
    model = AutoModelForSequenceClassification.from_pretrained(a.base, num_labels=len(labels))
    out = Path(a.out)
    args = TrainingArguments(str(out / "ckpt"), num_train_epochs=a.epochs, per_device_train_batch_size=32, learning_rate=3e-5,
                             eval_strategy="epoch", save_strategy="epoch", save_total_limit=1, fp16=True, report_to=[])
    metric = lambda p: {"macro_f1": f1_score(p.label_ids, np.argmax(p.predictions, -1), average="macro")}
    trainer = Trainer(model=model, args=args, train_dataset=tr, eval_dataset=va, tokenizer=tok, compute_metrics=metric)
    trainer.train()
    m = trainer.evaluate()
    model.save_pretrained(out / "hf"); tok.save_pretrained(out / "hf")
    from optimum.onnxruntime import ORTModelForSequenceClassification, ORTQuantizer
    from optimum.onnxruntime.configuration import AutoQuantizationConfig
    ort_model = ORTModelForSequenceClassification.from_pretrained(out / "hf", export=True)
    ort_model.save_pretrained(out / "onnx")
    q = ORTQuantizer.from_pretrained(out / "onnx")
    q.quantize(save_dir=out / "onnx_int8", quantization_config=AutoQuantizationConfig.avx2(is_static=False, per_channel=False))
    (out / "labels.json").write_text(json.dumps(labels), encoding="utf-8")
    (out / "metrics.json").write_text(json.dumps(m, indent=2), encoding="utf-8")
    print("tamam:", out, m)


if __name__ == "__main__":
    main()
