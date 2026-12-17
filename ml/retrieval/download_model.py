"""Çok dilli embedding modelini indirir ve SHA-256 ile doğrular. Model dosyaları Git'e girmez (.gitignore).

Kaynak: https://huggingface.co/Xenova/multilingual-e5-small (intfloat/multilingual-e5-small'ın ONNX dışa aktarımı)
Lisans: MIT (intfloat/multilingual-e5-small). int8 nicemlenmiş ONNX, ~118 MB.

    python ml/retrieval/download_model.py
"""
from __future__ import annotations

import hashlib
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEST = ROOT / "model" / "embedding" / "multilingual-e5-small"
BASE = "https://huggingface.co/Xenova/multilingual-e5-small/resolve/main/"
FILES = {
    "onnx/model_int8.onnx": ("model_int8.onnx", "4d24e2bc01a447951524466ef533e52944bf48509e6552810bcee1a2711cb02c"),
    "tokenizer.json": ("tokenizer.json", "0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39"),
}


def sha256(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    DEST.mkdir(parents=True, exist_ok=True)
    for remote, (local, digest) in FILES.items():
        target = DEST / local
        if target.exists() and sha256(target) == digest:
            print(f"hazır: {target.name}")
            continue
        print(f"indiriliyor: {remote}")
        tmp = target.with_suffix(target.suffix + ".part")
        urllib.request.urlretrieve(BASE + remote, tmp)
        if sha256(tmp) != digest:
            tmp.unlink()
            print(f"HATA: {remote} özeti uyuşmuyor", file=sys.stderr)
            return 1
        tmp.replace(target)
        print(f"doğrulandı: {target.name}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
