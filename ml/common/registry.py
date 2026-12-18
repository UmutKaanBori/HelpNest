"""model/registry.json'a girdi ekler/değiştirir. Dosyanın geri kalanına, satır sonlarına ve girintisine dokunmaz."""
from __future__ import annotations
import hashlib, json, re
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

def register(name: str, version: str, task: str, file: Path, input_desc: str, metrics: dict, data_card: str, model_card: str,
             status: str = "active", classes: list | None = None, extra: dict | None = None) -> dict:
    reg_path = ROOT / "model" / "registry.json"
    raw = file.read_bytes()
    entry = {"name": name, "version": version, "task": task, "status": status, "file": file.resolve().relative_to(ROOT).as_posix(), "input": input_desc,
             "classes": classes or [], "metrics": metrics, "data_card": data_card, "model_card": model_card,
             "created_at": datetime.now().astimezone().isoformat(timespec="seconds"), "sha256": hashlib.sha256(raw).hexdigest(), "size_bytes": len(raw)}
    entry.update(extra or {})
    raw_text = reg_path.read_bytes().decode("utf-8")
    crlf = "\r\n" in raw_text
    text = raw_text.replace("\r\n", "\n")
    block = json.dumps(entry, ensure_ascii=False, indent=2).replace("\n", "\n    ")
    m = re.search(r',?\n    \{\n      "name": "' + re.escape(name) + r'".*?\n    \}(?=,?\n)', text, re.S)
    if m:
        text = text[:m.start()] + ("," if m.group(0).startswith(",") else "") + "\n    " + block + text[m.end():]
    else:
        end = text.rindex("\n  ]")
        text = text[:end] + ",\n    " + block + text[end:]
    json.loads(text)
    reg_path.write_bytes((text.replace("\n", "\r\n") if crlf else text).encode("utf-8"))
    return entry
