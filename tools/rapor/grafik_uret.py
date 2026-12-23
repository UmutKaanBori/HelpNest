"""Final rapor grafikleri (eklenti seti Prompt 10). Bütün sayılar ölçüm dosyalarından okunur; elle sayı yazılmaz.
Çalıştırma: .venv\\Scripts\\python.exe tools\\rapor\\grafik_uret.py   → docs/img/rapor-*.png
Kaynaklar: ml/*/results.json, model/recommend/rules.json, docs/sunum/prova.json, docs/on-sonra-*.json, docs/eklenti-baslangic.md
"""
import json, re
from pathlib import Path
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

R = Path(__file__).resolve().parents[2]
J = lambda p: json.loads((R / p).read_text(encoding="utf-8"))
img = R / "docs" / "img"; img.mkdir(exist_ok=True)
GRI, MAVI = "#9aa5b1", "#2b6cb0"

# 1) Model ve taban yöntem (hepsi test bölümü, SENTETİK veri)
fr = J("ml/fraud/hash_results.json")["methods"]; fr_rate = J("ml/fraud/rate_results.json")
site = J("ml/site/results.json")["results"]; ps = J("ml/product_search/results.json")["test"]
rec = J("model/recommend/rules.json")["test"]; fc = J("ml/forecast/results.json")["test"]
rv = J("ml/reviews/results.json"); tr = J("ml/trends/results.json")["test"]
panels = [
    ("Ürün arama\nRecall@5 (yüksek iyi)", "anahtar kelime", ps["baseline"]["recallAt5"], "BM25+e5", ps["model"]["recallAt5"]),
    ("Birlikte alınan\nHit@3 (yüksek iyi)", "popülerlik", rec["popular"]["hit_at_3"], "birliktelik kuralı", rec["model"]["hit_at_3"]),
    ("Talep tahmini\nWAPE (düşük iyi)", "mevsimsel naif", fc["naif"]["wape"], "gradyan artırma", fc["hgb"]["wape"]),
    ("Site öğrenme\ndoğru cevap oranı", "yalnız PDF", site["Yalnızca PDF"]["test"]["correctRate"], "PDF + site", site["PDF + site"]["test"]["correctRate"]),
    ("Fotoğraf tekrarı\nduyarlılık", "SHA-256", fr["sha256"]["test"]["recall"], "pHash", fr["phash"]["test"]["recall"]),
    ("İade oranı uyarısı\nkesinlik", "ham oran", fr_rate["baseline_raw_rate"]["test"]["precision"], "ampirik Bayes", fr_rate["empirical_bayes"]["test"]["precision"]),
    ("Soru artışı\nyakalama", "2 katı kuralı", tr["kural_2x"]["yakalama"], "Poisson testi", tr["model"]["yakalama"]),
    ("Yorum duygusu\nmakro F1", "sözlük", rv["sozluk"]["test"]["sentiment_macro_f1"], "TF-IDF+LR", rv["tfidf_lr"]["test"]["sentiment_macro_f1"]),
]
fig, axs = plt.subplots(2, 4, figsize=(13, 6.2))
for ax, (t, bl, bv, ml, mv) in zip(axs.flat, panels):
    bars = ax.bar([0, 1], [bv, mv], color=[GRI, MAVI], width=0.6)
    ax.set_xticks([0, 1]); ax.set_xticklabels([bl, ml], fontsize=8); ax.set_title(t, fontsize=9)
    ax.set_ylim(0, max(bv, mv) * 1.25)
    for b, v in zip(bars, (bv, mv)): ax.text(b.get_x() + b.get_width() / 2, v, f"{v:.3f}".replace(".", ","), ha="center", va="bottom", fontsize=9)
    for s in ("top", "right"): ax.spines[s].set_visible(False)
fig.suptitle("Taban yöntem ve seçilen model (test bölümü, SENTETİK veri; gerçek mağaza sonucu değil)", fontsize=11)
fig.tight_layout(rect=(0, 0, 1, 0.95)); fig.savefig(img / "rapor-model-taban.png", dpi=130); plt.close(fig)

# 2) Sunum provası adım süreleri
pv = J("docs/sunum/prova.json")["calistirmalar"]
names = [s["adim"] for s in pv[0]["adimlar"] if not s["adim"].startswith("8b")]
fig, ax = plt.subplots(figsize=(11, 5))
w = 0.27
for k, run in enumerate(pv):
    vals = [s["sure_sn"] for s in run["adimlar"] if not s["adim"].startswith("8b")]
    ax.barh([i + (k - 1) * w for i in range(len(names))], vals, height=w, label=f"{run['calistirma']}. prova ({run['toplam_sn']} sn)")
ax.set_yticks(range(len(names))); ax.set_yticklabels([n[:46] for n in names], fontsize=8); ax.invert_yaxis()
ax.set_xlabel("saniye"); ax.legend(fontsize=8); ax.set_title("Sunum provası: adım süreleri (127.0.0.1 dışına istek: " + str(sum(r["engellenen_dis_istek"] for r in pv)) + ")", fontsize=10)
for s in ("top", "right"): ax.spines[s].set_visible(False)
fig.tight_layout(); fig.savefig(img / "rapor-prova.png", dpi=130); plt.close(fig)

# 3) Başlangıçtaki 10 mesaj: önce / şimdi
md = (R / "docs" / "eklenti-baslangic.md").read_text(encoding="utf-8")
def cls(cell):
    c = cell.replace("*", "").strip().lower()
    return "dogru" if c.startswith("doğru") else "kismen" if c.startswith("kısmen") else "yanlis"
before = [cls(m.group(1)) for m in re.finditer(r"^\| \d+ \| .*? \| .*? \| .*? \| (.*?) \|$", md, re.M)]
after_all = J("docs/on-sonra-degerlendirme.json")["degerlendirme"]; after = [after_all[str(i)][0] for i in range(1, 11)]
assert len(before) == 10, before
fig, ax = plt.subplots(figsize=(6.5, 4))
cats = [("dogru", "doğru", "#2f855a"), ("kismen", "kısmen", "#d69e2e"), ("yanlis", "yanlış / yok", "#c53030")]
for x, data, label in ((0, before, "önce"), (1, after, "şimdi")):
    bottom = 0
    for key, name, col in cats:
        n = data.count(key); ax.bar(x, n, bottom=bottom, color=col, label=name if x == 0 else None, width=0.55)
        if n: ax.text(x, bottom + n / 2, str(n), ha="center", va="center", color="white", fontsize=11)
        bottom += n
ax.set_xticks([0, 1]); ax.set_xticklabels(["önce (eklenti-baslangic.md)", "şimdi (on-sonra-10-mesaj.json)"], fontsize=9)
ax.set_ylabel("mesaj sayısı"); ax.legend(fontsize=8, loc="upper right"); ax.set_title("Başlangıçtaki 10 mesaj (elle değerlendirme, tek kişi)", fontsize=10)
for s in ("top", "right"): ax.spines[s].set_visible(False)
fig.tight_layout(); fig.savefig(img / "rapor-10-mesaj.png", dpi=130); plt.close(fig)
print("onceki:", {k: before.count(k) for k in ("dogru", "kismen", "yanlis")}, "simdi:", {k: after.count(k) for k in ("dogru", "kismen", "yanlis")})
