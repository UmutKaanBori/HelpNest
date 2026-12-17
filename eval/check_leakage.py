"""Test bölümündeki mesajların hiçbir eğitim verisinde bulunmadığını doğrular.

Normalleştirme: küçük harf, Türkçe karakter katlama, noktalama ve boşluk sadeleştirme.
Taranan eğitim kaynakları: ml/**/data/**/*.jsonl ve *.csv, llm_training/*.jsonl.
Kesişim > 0 ise çıkış kodu 1.
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
# Windows konsolu (ör. GitHub Actions) varsayılan olarak cp1252 kullanır; Türkçe çıktı yazarken çökmesin.
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
FOLD = str.maketrans("çğıöşüâîûÇĞİÖŞÜ", "cgiosuaiucgiosu")


def norm(text: str) -> str:
    text = text.replace("İ", "i").replace("I", "ı").lower().translate(FOLD)
    return re.sub(r"\s+", " ", re.sub(r"[^a-z0-9 ]+", " ", text)).strip()


def test_messages() -> set[str]:
    out = set()
    for line in (ROOT / "eval" / "conversations.jsonl").read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        row = json.loads(line)
        if row["split"] != "test":
            continue
        # Çok adımlı konuşmalarda yalnızca ilk tur bağımsızdır; "evet", "hayır" gibi takip turları bağlama bağlıdır.
        for turn in row.get("turns", [row])[:1]:
            out.add(norm(turn["message"]))
    return out


def training_texts() -> dict[str, str]:
    texts: dict[str, str] = {}
    files = list((ROOT / "ml").glob("**/data/**/*.jsonl")) + list((ROOT / "ml").glob("**/data/**/*.csv"))
    files += list((ROOT / "llm_training").glob("*.jsonl"))
    # Eşitlik (parity) dosyaları eğitim verisi değildir; Python ↔ C# karşılaştırma referansıdır.
    files = [f for f in files if "parity" not in f.name]
    for f in files:
        for line in f.read_text(encoding="utf-8").splitlines():
            if not line.strip():
                continue
            candidates = []
            try:
                row = json.loads(line)
                for key in ("text", "message", "input", "user"):
                    if isinstance(row.get(key), str):
                        candidates.append(row[key])
                conv = row.get("messages") or row.get("prompt") or []
                for msg in conv if isinstance(conv, list) else []:
                    if isinstance(msg, dict) and msg.get("role") == "user":
                        content = msg.get("content", "")
                        try:
                            content = json.loads(content).get("message", content)
                        except (ValueError, AttributeError):
                            pass
                        candidates.append(str(content))
            except ValueError:
                candidates.append(line.split(",")[0])
            for c in candidates:
                texts.setdefault(norm(c), str(f.relative_to(ROOT)))
    return texts


def main() -> int:
    test = test_messages()
    train = training_texts()
    leaked = sorted(m for m in test if m in train)
    print(f"test mesajı: {len(test)}  eğitim metni: {len(train)}  kesişim: {len(leaked)}")
    for m in leaked[:20]:
        print(f"  SIZINTI: '{m}' -> {train[m]}")
    return 1 if leaked else 0


if __name__ == "__main__":
    sys.exit(main())
