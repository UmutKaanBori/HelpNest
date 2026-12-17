"""HelpNest SQLite yedekleme ve geri yükleme denemesi (Prompt 09).

Kullanım:
  python scripts/yedek.py yedekle  --db manav_v2.db --db helpnest.db --hedef yedekler/
  python scripts/yedek.py dogrula  --db manav_v2.db --yedek yedekler/manav_v2-20260101T000000Z.db

`yedekle` çalışan uygulamayı durdurmadan `VACUUM INTO` ile tutarlı bir kopya alır ve SHA-256 yazar.
`dogrula` yedeği geçici bir klasöre geri yükler, `PRAGMA integrity_check` çalıştırır ve
her tablonun satır sayısını kaynakla karşılaştırır. Kaynak veritabanına yazmaz.
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import shutil
import sqlite3
import sys
import tempfile
from pathlib import Path


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def counts(path: Path) -> dict[str, int]:
    con = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    try:
        tables = [r[0] for r in con.execute("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name")]
        return {t: con.execute(f'SELECT count(*) FROM "{t}"').fetchone()[0] for t in tables}
    finally:
        con.close()


def backup(db: Path, target_dir: Path) -> Path:
    target_dir.mkdir(parents=True, exist_ok=True)
    stamp = dt.datetime.now(dt.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    out = target_dir / f"{db.stem}-{stamp}.db"
    con = sqlite3.connect(db, timeout=30)
    try:
        con.execute("PRAGMA busy_timeout=30000")
        con.execute("VACUUM INTO ?", (str(out),))
    finally:
        con.close()
    (out.with_suffix(".db.sha256")).write_text(f"{sha256(out)}  {out.name}\n", encoding="utf-8")
    return out


def verify(db: Path, backup_file: Path) -> dict:
    expected = backup_file.with_suffix(".db.sha256")
    hash_ok = None
    if expected.exists():
        hash_ok = expected.read_text(encoding="utf-8").split()[0] == sha256(backup_file)
    with tempfile.TemporaryDirectory() as tmp:
        restored = Path(tmp) / db.name
        shutil.copyfile(backup_file, restored)
        con = sqlite3.connect(restored)
        integrity = con.execute("PRAGMA integrity_check").fetchone()[0]
        con.close()
        src, dst = counts(db), counts(restored)
    diff = {t: (src.get(t), dst.get(t)) for t in sorted(set(src) | set(dst)) if src.get(t) != dst.get(t)}
    return {"db": db.name, "backup": backup_file.name, "sha256_ok": hash_ok, "integrity": integrity,
            "tables": len(dst), "rows": sum(dst.values()), "differences": diff,
            "ok": integrity == "ok" and not diff and hash_ok is not False}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("komut", choices=["yedekle", "dogrula", "deneme"])
    ap.add_argument("--db", action="append", required=True, type=Path)
    ap.add_argument("--hedef", type=Path, default=Path("yedekler"))
    ap.add_argument("--yedek", type=Path)
    a = ap.parse_args()
    results = []
    for db in a.db:
        if a.komut == "dogrula":
            results.append(verify(db, a.yedek))
            continue
        out = backup(db, a.hedef)
        results.append(verify(db, out) if a.komut == "deneme" else {"db": db.name, "backup": str(out)})
    print(json.dumps(results, ensure_ascii=False, indent=2))
    return 0 if all(r.get("ok", True) for r in results) else 1


if __name__ == "__main__":
    sys.exit(main())
