"""Eklenti zip'i: adapters/woocommerce-plugin/helpnest → dist/helpnest-<sürüm>.zip (zip içinde klasör adı 'helpnest/')."""
import re, sys, zipfile
from pathlib import Path

src = Path(__file__).resolve().parents[2] / "adapters" / "woocommerce-plugin" / "helpnest"
version = re.search(r"^\s*\*\s*Version:\s*(\S+)", (src / "helpnest.php").read_text(encoding="utf-8"), re.M).group(1)
out = Path(sys.argv[1] if len(sys.argv) > 1 else "dist"); out.mkdir(parents=True, exist_ok=True)
target = out / f"helpnest-{version}.zip"
with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
    for f in sorted(src.rglob("*")):
        if f.is_file() and "__pycache__" not in f.parts:
            z.write(f, Path("helpnest") / f.relative_to(src))
print(target)
