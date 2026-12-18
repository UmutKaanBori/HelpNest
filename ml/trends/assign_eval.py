"""Sabit küme merkezlerine atama eşiği (kosinüs) ölçümü (eklenti seti Prompt 07).

Alan içi: ml/intent/data/v1/train.jsonl'den 6 konu × 60 mesaj; yarısı merkezleri kurar (k-means, k=6), yarısı "sonraki haftalar" olarak atanır.
Alan dışı: konuyla ilgisiz 40 mesaj (aşağıda). Eşik DEV'de seçilir: alan dışının ≤ %10'u atanacak şekilde, alan içi atanma oranını en yükseğe çıkaran en küçük eşik.
TEST: farklı tohumla ayrı örnek (alan içi) ve alan dışı yarısı (rastgele ikiye bölünür). Çıktı: ml/trends/assign_results.json
"""
import json, random, sys
from pathlib import Path
import numpy as np
from sklearn.cluster import KMeans

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml" / "reviews"))
from train import E5  # noqa: E402

OFF = ["hava bugün nasıl olacak", "futbol maçı kaçta başlıyor", "bana bir şiir yazar mısın", "bitcoin fiyatı ne kadar", "ders çalışmam için tavsiye ver", "en iyi film önerisi var mı",
       "İstanbul'dan Ankara'ya uçak bileti arıyorum", "python ile liste nasıl sıralanır", "yarın sınavım var heyecanlıyım", "kedim hasta veteriner önerir misiniz", "araba lastiği ne zaman değişir",
       "dolar kuru kaç oldu", "bu akşam konsere gitmek istiyorum", "ödevimi yapmama yardım eder misin", "bilgisayarım açılmıyor ne yapmalıyım", "sevgilime ne hediye almalıyım",
       "Mars'ta yaşam var mı", "iyi bir telefon önerir misin", "saç kesimi için randevu almak istiyorum", "tatilde nereye gitmeliyim", "yoga yapmaya yeni başladım", "diş ağrım var",
       "kitap okumayı nasıl sevdirebilirim", "yeni bir dil öğrenmek istiyorum", "gitar çalmayı öğrenmek zor mu", "kira artışı ne kadar olabilir", "balkon bahçesi nasıl yapılır",
       "bu şarkının sözleri ne", "müzik listesi hazırlar mısın", "evimin boyasını kendim yapabilir miyim", "motosiklet ehliyeti nasıl alınır", "maraton için antrenman programı",
       "kahve makinesi tavsiye eder misiniz", "doğum günü partisi fikirleri", "bulmaca çözmek için ipucu", "hangi burçla uyumluyum", "çocuğuma masal anlat", "tiyatro oyunu önerir misin",
       "mutfak dolabı kurulumu", "futbol tahminleri"]

def read(n): return [json.loads(l) for l in (ROOT / "ml" / "intent" / "data" / "v1" / "train.jsonl").read_text(encoding="utf-8").splitlines()]

def sample(seed):
    rows = [r for r in read(0) if r["intent"] in ("create_order", "cancel_order", "policy_question", "change_address", "product_price", "create_return") and len(r["text"]) >= 12]
    rnd = random.Random(seed); by = {}
    for r in rows: by.setdefault(r["intent"], set()).add(r["text"])
    out = []
    for k, v in sorted(by.items()):
        v = sorted(v); rnd.shuffle(v); out += [(t, k) for t in v[:60]]
    return out

def assign_rates(enc, seed, taus):
    items = sample(seed); rnd = random.Random(seed); rnd.shuffle(items)
    half = len(items) // 2; build, later = items[:half], items[half:]
    Xb = enc([t for t, _ in build]); Xl = enc([t for t, _ in later])
    km = KMeans(n_clusters=6, n_init=5, random_state=seed).fit(Xb); C = km.cluster_centers_ / np.linalg.norm(km.cluster_centers_, axis=1, keepdims=True)
    off = list(OFF); rnd.shuffle(off); Xo = enc(off)
    cin = (Xl @ C.T).max(1); cof = (Xo @ C.T).max(1)
    return {t: {"in_domain_assigned": float((cin >= t).mean()), "off_topic_assigned": float((cof >= t).mean())} for t in taus}, cin, cof

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    enc = E5(); taus = [round(x, 3) for x in np.arange(0.74, 0.95, 0.01)]
    dev = [assign_rates(enc, s, taus)[0] for s in (1, 2, 3)]
    mean = {t: {k: float(np.mean([d[t][k] for d in dev])) for k in ("in_domain_assigned", "off_topic_assigned")} for t in taus}
    ok = [t for t in taus if mean[t]["off_topic_assigned"] <= 0.10]
    best = min(ok, key=lambda t: t) if ok else max(taus)
    test = [assign_rates(enc, s, [best])[0][best] for s in (11, 12, 13, 14, 15)]
    res = {"note": "e5 kosinüs değerleri genellikle yüksektir (alakasız metinlerde bile ~0,75–0,85); eşik bu yüzden ölçülerek seçildi.", "dev_curve": {str(t): {k: round(v, 3) for k, v in mean[t].items()} for t in taus},
           "selected_cosine": best, "rule": "dev: alan dışı atanma ≤ %10 olan en küçük eşik",
           "test": {"in_domain_assigned": round(float(np.mean([r["in_domain_assigned"] for r in test])), 3), "off_topic_assigned": round(float(np.mean([r["off_topic_assigned"] for r in test])), 3), "seeds": 5}}
    (Path(__file__).parent / "assign_results.json").write_text(json.dumps(res, ensure_ascii=False, indent=1), encoding="utf-8")
    for t in (0.80, 0.84, 0.86, 0.88, 0.90, best): print(t, {k: round(v, 3) for k, v in mean[t].items()})
    print("seçilen:", best, "test:", res["test"])

if __name__ == "__main__":
    main()
