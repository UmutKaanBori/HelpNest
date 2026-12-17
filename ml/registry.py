"""model/registry.json okuma/güncelleme. C# karşılığı: HelpNest/ModelRegistry.cs.

Her kayıt: name, version, task, file, sha256, size_bytes, input, classes, calibration, metrics, data_card, model_card,
created_at, status (active | shadow | retired).
"""
from __future__ import annotations

import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
REGISTRY = ROOT / "model" / "registry.json"


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def load() -> dict:
    if REGISTRY.exists():
        return json.loads(REGISTRY.read_text(encoding="utf-8"))
    return {"schema": 1, "models": []}


def upsert(entry: dict) -> dict:
    """Aynı ad + sürüm varsa günceller, yoksa ekler. Dosya özetini ve boyutunu kendisi hesaplar."""
    reg = load()
    f = ROOT / entry["file"]
    entry = {**entry, "sha256": sha256(f), "size_bytes": f.stat().st_size,
             "created_at": entry.get("created_at") or datetime.now(timezone.utc).isoformat(timespec="seconds")}
    reg["models"] = [m for m in reg["models"] if not (m["name"] == entry["name"] and m["version"] == entry["version"])]
    if entry.get("status") == "active":
        for m in reg["models"]:
            if m["name"] == entry["name"] and m.get("status") == "active":
                m["status"] = "retired"
    reg["models"].append(entry)
    reg["models"].sort(key=lambda m: (m["name"], m["version"]))
    REGISTRY.parent.mkdir(parents=True, exist_ok=True)
    REGISTRY.write_text(json.dumps(reg, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return entry
