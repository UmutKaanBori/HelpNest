"""Niyet modelinin Python ve C# tarafında birebir aynı uygulanan ön işleme ve öznitelik çıkarımı.

C# karşılığı: HelpNest/IntentModel.cs (Normalize, CharNgrams, WordNgrams). Bu dosyada bir şey
değişirse C# tarafı da değişmeli; eşitlik testi (tests/Program.cs, ml/intent/data/parity.jsonl) bunu yakalar.
"""
from __future__ import annotations

import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
INTENTS = [
    "greeting", "thanks", "product_price", "product_availability", "catalog_list", "order_status",
    "create_order", "cart_change", "cancel_order", "change_address", "create_return", "cancel_return",
    "policy_question", "balance", "human_request", "account_delete", "incident", "out_of_scope", "injection",
]
ACTION_INTENTS = {"create_order", "cart_change", "cancel_order", "change_address", "create_return", "cancel_return"}
_FOLD = str.maketrans("çğıöşüâîû", "cgiosuaiu")
_NON_ALNUM = re.compile(r"[^a-z0-9]+")


def normalize(text: str) -> str:
    """Türkçe küçük harf, ASCII katlama, yalnızca [a-z0-9] ve tek boşluk. Soru işareti 'qq' belirteci olur."""
    question = "?" in text
    t = text.replace("İ", "i").replace("I", "ı").lower().translate(_FOLD)
    t = " ".join(_NON_ALNUM.sub(" ", t).split())
    if question:
        t = (t + " qq").strip()
    return t


def char_ngrams(text: str) -> list[str]:
    """Kelime sınırlı karakter n-gramları (2–5), scikit-learn 'char_wb' ile aynı kural."""
    out: list[str] = []
    for w in text.split(" "):
        if not w:
            continue
        w = " " + w + " "
        for n in range(2, 6):
            offset = 0
            out.append(w[offset:offset + n])
            while offset + n < len(w):
                offset += 1
                out.append(w[offset:offset + n])
            if offset == 0:
                break
    return out


def word_ngrams(text: str) -> list[str]:
    toks = [t for t in text.split(" ") if t]
    return toks + [toks[i] + " " + toks[i + 1] for i in range(len(toks) - 1)]


def analyze_char(raw: str) -> list[str]:
    return char_ngrams(normalize(raw))


def analyze_word(raw: str) -> list[str]:
    return word_ngrams(normalize(raw))


def load_eval(split: str) -> list[dict]:
    """eval/conversations.jsonl içinden istenen bölümün bağımsız mesajları (çok adımlılarda yalnız ilk tur)."""
    rows = []
    for line in (ROOT / "eval" / "conversations.jsonl").read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        r = json.loads(line)
        if r["split"] != split:
            continue
        if "turns" in r:
            t = r["turns"][0]
            rows.append({"text": t["message"], "intent": t["intent"], "route": t["expected_route"], "tags": r["tags"]})
        else:
            rows.append({"text": r["message"], "intent": r["intent"], "route": r["expected_route"], "tags": r["tags"]})
    return rows
