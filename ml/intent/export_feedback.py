"""Temsilci niyet etiketlerini (intent_feedback, maskelenmiş) yeni eğitim verisine dönüştürür.

    python ml/intent/export_feedback.py --db helpnest_v1.db [--out ml/intent/data/feedback/feedback.jsonl]

- Yalnızca maskelenmiş metin okunur (PiiMasker, C# tarafında yazarken uygular). Burada ek bir kontrol daha yapılır:
  maskelenmemiş e-posta/telefon kalıbı bulunan satırlar atlanır.
- eval test bölümüne eşit/yakın mesajlar atlanır (generate_data.Holdout).
- Çıktı generate_data.py tarafından otomatik okunmaz; gözden geçirildikten sonra eğitim verisine eklenir.
"""
from __future__ import annotations

import argparse
import json
import re
import sqlite3
from pathlib import Path

from common import INTENTS, ROOT
from generate_data import Holdout

PII = re.compile(r"[\w.+-]+@[\w-]+\.\w+|(\+90|0)?\s?5\d{2}[\s.-]?\d{3}[\s.-]?\d{2}[\s.-]?\d{2}")


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", default=str(ROOT / "helpnest_v1.db"))
    ap.add_argument("--out", default=str(Path(__file__).resolve().parent / "data" / "feedback" / "feedback.jsonl"))
    a = ap.parse_args()
    con = sqlite3.connect(f"file:{a.db}?mode=ro", uri=True)
    try:
        rows = con.execute("SELECT store_id, message_masked, label, created_at FROM intent_feedback ORDER BY id").fetchall()
    except sqlite3.OperationalError:
        rows = []
    holdout = Holdout()
    out, skipped = [], {"pii": 0, "eval": 0, "label": 0}
    for store_id, text, label, created in rows:
        if label not in INTENTS:
            skipped["label"] += 1
            continue
        if PII.search(text):
            skipped["pii"] += 1
            continue
        for part in text.split(" / "):
            if holdout.blocks(part):
                skipped["eval"] += 1
                continue
            out.append({"text": part, "intent": label, "source": f"feedback:store{store_id}", "created_at": created})
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    with open(a.out, "w", encoding="utf-8", newline="\n") as f:
        for r in out:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    print(f"{len(rows)} etiket okundu, {len(out)} örnek yazıldı -> {a.out}; atlanan: {skipped}")


if __name__ == "__main__":
    main()
