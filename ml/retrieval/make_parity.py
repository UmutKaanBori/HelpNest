"""Embedding modelini kayıt defterine işler ve C# eşitlik testi için referans üretir.

Çıktılar
  ml/retrieval/data/tokenizer_parity.jsonl   (200 metin → Python `tokenizers` id dizisi)
  ml/retrieval/data/embedding_parity.jsonl   (20 metin → onnxruntime + ortalama havuzlama vektörü)

    python ml/retrieval/download_model.py && python ml/retrieval/make_parity.py
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

import numpy as np
import onnxruntime as ort
from tokenizers import Tokenizer

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml"))
import registry  # noqa: E402

MODEL_DIR = ROOT / "model" / "embedding" / "multilingual-e5-small"
OUT = Path(__file__).resolve().parent / "data"


def texts() -> list[str]:
    docs = json.loads((ROOT / "eval" / "kb" / "docs.json").read_text(encoding="utf-8"))
    sents = [s["text"] for d in docs.values() for s in d["sentences"]]
    qs = [json.loads(l)["question"] for l in (ROOT / "eval" / "kb" / "questions.jsonl").read_text(encoding="utf-8").splitlines() if l.strip()]
    extra = ["İADE ŞARTLARI", "  çift  boşluk  ", "Ödeme: %10 indirim — 1.000,50 TL!", "naïve café ½ kg", "emoji 🍎 elma", "ﬁyat"]
    pool = [f"passage: {s}" for s in sents] + [f"query: {q}" for q in qs] + extra
    return pool[:194] + extra


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    tok = Tokenizer.from_file(str(MODEL_DIR / "tokenizer.json"))
    sample = texts()
    with (OUT / "tokenizer_parity.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for t in sample:
            f.write(json.dumps({"text": t, "ids": tok.encode(t).ids}, ensure_ascii=False) + "\n")
    sess = ort.InferenceSession(str(MODEL_DIR / "model_int8.onnx"))
    with (OUT / "embedding_parity.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for t in sample[:20]:
            ids = np.array([tok.encode(t).ids], dtype=np.int64)
            mask = np.ones_like(ids)
            h = sess.run(None, {"input_ids": ids, "attention_mask": mask, "token_type_ids": np.zeros_like(ids)})[0][0]
            v = h.mean(axis=0)
            v = v / np.linalg.norm(v)
            f.write(json.dumps({"text": t, "vector": [round(float(x), 6) for x in v]}, ensure_ascii=False) + "\n")
    common = {"version": "1.0.0", "status": "active", "data_card": "ml/retrieval/MODEL_CARD.md", "model_card": "ml/retrieval/MODEL_CARD.md"}
    registry.upsert({**common, "name": "embedding-e5-small", "task": "embedding", "file": "model/embedding/multilingual-e5-small/model_int8.onnx",
                     "input": "query:/passage: önekli metin, ≤ 256 belirteç", "classes": [],
                     "metrics": {"source": "https://huggingface.co/Xenova/multilingual-e5-small", "license": "MIT", "dimension": 384}})
    registry.upsert({**common, "name": "embedding-e5-small-tokenizer", "task": "tokenizer", "file": "model/embedding/multilingual-e5-small/tokenizer.json",
                     "input": "metin", "classes": [], "metrics": {"type": "SentencePiece Unigram (XLM-R)"}})
    print(f"{len(sample)} belirteçleme, 20 vektör referansı yazıldı; kayıt defteri güncellendi")


if __name__ == "__main__":
    main()
