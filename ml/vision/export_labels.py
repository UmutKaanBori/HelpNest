"""Aktif öğrenme kuyruğundaki temsilci etiketlerini yeniden eğitim klasörüne kopyalar.

    python ml/vision/export_labels.py --db manav_v2.db --uploads uploads --out ml/vision/data/labeled

Çıktı: <out>/<sınıf>/<iade_id>.jpg ve manifest.csv. "out_of_scope" etiketliler <out>/ood/ altına gider.
UYARI: Fotoğraflar müşteriden iade amacıyla alındı. Model eğitiminde kullanmak için aydınlatma metni ve gerekirse açık rıza
gerekir (DATA_CARD.md, docs/kvkk). Bu betik yalnızca rızası olan mağazalarda çalıştırılmalıdır.
"""
import argparse
import csv
import shutil
import sqlite3
from pathlib import Path


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", required=True)
    ap.add_argument("--uploads", required=True)
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    con = sqlite3.connect(f"file:{a.db}?mode=ro", uri=True)
    rows = con.execute("""SELECT q.iade_id, q.label, i.foto_yolu, q.model_label, q.model_confidence FROM vision_label_queue q
                          JOIN iadeler i ON i.id=q.iade_id WHERE q.label IS NOT NULL""").fetchall()
    out = Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    written = 0
    with (out / "manifest.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["iade_id", "label", "model_label", "model_confidence", "file"])
        for rid, label, photo, mlabel, mconf in rows:
            src = Path(a.uploads) / photo
            if not src.exists():
                continue
            dest = out / ("ood" if label == "out_of_scope" else label) / f"{rid}.jpg"
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dest)
            w.writerow([rid, label, mlabel, mconf, dest.relative_to(out)])
            written += 1
    print(f"{len(rows)} etiket, {written} fotoğraf kopyalandı -> {out}")


if __name__ == "__main__":
    main()
