"""Demo mağaza ürün görselleri: sade, yazısız çizimler (PIL ile bu projede üretilir). Fotoğraf ya da dışarıdan görsel KULLANILMAZ;
lisans/telif sorunu yoktur (bkz. GORSEL-KAYNAKLARI.md). Aynı girdi aynı görseli üretir.
Kullanım: python tools/wp-dev/demo/gorsel_uret.py [--out tools/wp-dev/demo/gorseller]
"""
import argparse, colorsys, csv, hashlib, math, sys
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[3]
# Mağazada yalnızca görsel modelin tanıdığı bu 10 ürün satılır (wp-kur.php demo-urunler ile aynı liste).
KAPSAM = {"elma", "muz", "portakal", "cilek", "mango", "domates", "salatalik", "dolmalik-biber", "havuc", "patates"}
CAT_HUE = {"Meyve": 0.02, "Sebze": 0.30, "Yeşillik": 0.36, "Kuru gıda": 0.09}
SPECIAL = {"muz": (0.14, .85, .95), "limon": (0.16, .9, .95), "portakal": (0.08, .9, .98), "mandalina": (0.07, .9, .98), "greyfurt": (0.02, .55, .98), "domates": (0.0, .85, .85),
           "elma": (0.0, .75, .8), "cilek": (0.98, .8, .85), "salatalik": (0.31, .6, .6), "havuc": (0.07, .9, .95), "patates": (0.1, .35, .78), "nar": (0.99, .85, .6),
           "uzum": (0.75, .5, .55), "karpuz": (0.33, .7, .55), "avokado": (0.25, .6, .45), "kivi": (0.2, .6, .55), "mango": (0.1, .8, .95), "sogan": (0.08, .5, .85), "bal": (0.11, .9, .85)}

def rgb(h, s, v): r, g, b = colorsys.hsv_to_rgb(h % 1, s, v); return (int(r * 255), int(g * 255), int(b * 255))

def draw(sku, cat, size=600):
    h = int(hashlib.sha256(sku.encode()).hexdigest()[:6], 16)
    hue, sat, val = SPECIAL.get(sku, (CAT_HUE.get(cat, 0.3) + (h % 40) / 400, 0.7, 0.8))
    bg = rgb(hue, 0.12, 0.98)
    im = Image.new("RGB", (size, size), bg); d = ImageDraw.Draw(im)
    c = size // 2; main = rgb(hue, sat, val); shade = rgb(hue, min(1, sat + .1), val * .75); light = rgb(hue, max(0, sat - .35), min(1, val + .12)); leaf = rgb(0.3, .7, .55)
    d.ellipse((c - 175, c + 150, c + 175, c + 200), fill=rgb(hue, 0.18, 0.88))      # gölge
    if cat == "Meyve":
        r = 165 + h % 25
        d.ellipse((c - r, c - r + 10, c + r, c + r + 10), fill=shade); d.ellipse((c - r + 8, c - r, c + r - 8, c + r - 12), fill=main)
        d.ellipse((c - r + 45, c - r + 40, c - r + 105, c - r + 100), fill=light)
        d.rectangle((c - 7, c - r - 30, c + 7, c - r + 25), fill=(110, 80, 50)); d.ellipse((c + 5, c - r - 30, c + 85, c - r + 10), fill=leaf)
    elif cat == "Sebze":
        w, hgt = 120 + h % 30, 190 + h % 30
        d.ellipse((c - w, c - hgt, c + w, c + hgt + 20), fill=shade); d.ellipse((c - w + 10, c - hgt + 8, c + w - 10, c + hgt), fill=main)
        d.ellipse((c - w + 40, c - hgt + 40, c - w + 85, c - hgt + 110), fill=light)
        d.polygon([(c, c - hgt - 5), (c - 55, c - hgt - 60), (c - 8, c - hgt - 25), (c + 12, c - hgt - 75), (c + 25, c - hgt - 20), (c + 70, c - hgt - 55)], fill=leaf)
    elif cat == "Yeşillik":
        for i in range(9):
            a = math.radians(-90 + (i - 4) * 17); x, y = c + int(math.cos(a) * 230), c + 110 + int(math.sin(a) * 230)
            d.polygon([(c, c + 160), (x - 28, y + 40), (x, y - 20), (x + 28, y + 40)], fill=rgb(hue, .75, .45 + (i % 3) * .1))
        d.rectangle((c - 50, c + 140, c + 50, c + 190), fill=(190, 160, 90))
    else:  # Kuru gıda: kavanoz
        d.rounded_rectangle((c - 125, c - 120, c + 125, c + 175), 40, fill=rgb(hue, .25, .95), outline=shade, width=8)
        d.rounded_rectangle((c - 125, c - 20, c + 125, c + 175), 40, fill=main); d.rectangle((c - 90, c - 160, c + 90, c - 120), fill=(150, 110, 70))
        for i in range(14): d.ellipse((c - 90 + (i * 53) % 180, c + 20 + (i * 37) % 130, c - 62 + (i * 53) % 180, c + 48 + (i * 37) % 130), fill=shade)
    return im

def main():
    ap = argparse.ArgumentParser(); ap.add_argument("--out", default=str(Path(__file__).parent / "gorseller")); a = ap.parse_args()
    out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
    rows = [r for r in csv.DictReader((ROOT / "ml" / "data" / "catalog.csv").open(encoding="utf-8")) if r["sku"] in KAPSAM]
    for r in rows: draw(r["sku"], r["category"]).save(out / f'{r["sku"]}.png', optimize=True)
    print(len(rows), "görsel ->", out)

if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8"); main()
