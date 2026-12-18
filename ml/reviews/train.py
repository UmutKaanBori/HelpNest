"""Ürün yorumu analizi (eklenti seti Prompt 07): duygu (olumlu/olumsuz/nötr) ve konu (çoklu etiket, 7 konu). SENTETİK veri (make_data.py).

Modeller: (1) sözlük tabanı (olumsuz/olumlu kelime listesi + konu anahtar kelimeleri; eğitim verisinden öğrenilmez),
(2) TF-IDF (5 harf kökü, kelime 1–2 gram, sublinear tf) + LR, (3) e5 embedding + LR.
Seçim DEV sonucuna göre (duygu makro F1 ve konu mikro F1 ortalaması); TEST'te raporlanır. Konu eşikleri dev'de etiket başına F1'e göre seçilir.
Çıktı: model/reviews/*.json (C# çalışma zamanı), model/registry.json kaydı, ml/reviews/results.json, ml/reviews/parity.json.
Kullanım: python ml/reviews/train.py
"""
from __future__ import annotations
import json, math, re, sys
from collections import Counter
from datetime import datetime
from pathlib import Path
import numpy as np
import onnxruntime as ort
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import f1_score
from tokenizers import Tokenizer

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml" / "common"))
HERE = Path(__file__).parent
TOPICS = ["tazelik_olgunluk", "ezik_hasar", "lezzet", "miktar_gramaj", "paketleme", "kargo_teslimat", "fiyat"]
SENT = ["olumsuz", "nötr", "olumlu"]
MAP = str.maketrans({"ç": "c", "ğ": "g", "ı": "i", "ö": "o", "ş": "s", "ü": "u", "â": "a", "î": "i", "û": "u"})

def normalize(text: str) -> str:
    """HelpNest/IntentModel.Normalize ile aynı: İ→i, I→ı→i, küçük harf, Türkçe harfleri ASCII'ye, harf/rakam dışı → boşluk."""
    out = []
    for ch in text:
        ch = "i" if ch == "İ" else "ı" if ch == "I" else ch.lower()
        ch = ch.translate(MAP) if len(ch) == 1 else ch
        out.append(ch if ("a" <= ch <= "z" or "0" <= ch <= "9") else " ")
    return " ".join("".join(out).split())

def stems(text: str) -> list[str]:
    return [w[:5] for w in normalize(text).split() if len(w) >= 2]

def grams(text: str) -> list[str]:
    s = stems(text)
    return s + [a + "_" + b for a, b in zip(s, s[1:])]

# ---------------- Sözlük tabanı ----------------
NEG = ["tatsiz", "kotu", "berbat", "bayat", "curuk", "ezik", "eksik", "gec", "pahali", "yavan", "bozuk", "hasarli", "yirtik", "memnun kalmadim", "tavsiye etmem", "gecikti", "ulasilamadi", "fahis", "acimsi", "kucuk", "solmus", "lekeli", "kufl", "ham", "sizinti", "dagilmis", "ozensiz", "gelmedi", "az"]
POS = ["lezzetli", "harika", "taze", "guzel", "mukemmel", "memnun", "tavsiye ederim", "hizli", "uygun", "ucuz", "saglam", "temiz", "super", "sevdi", "begen", "enfes", "tertemiz", "zamaninda", "nazik", "ozenli", "bol", "tam"]
TOPIC_KW = {"tazelik_olgunluk": ["taze", "olgun", "bayat", "tazelik", "yesil", "solmus", "ham"], "ezik_hasar": ["ezik", "curuk", "hasar", "bozuk", "sagla", "leke", "kufl", "zarar"],
            "lezzet": ["lezzet", "tat", "aroma", "yavan", "tatli", "acı", "aci", "eksi", "enfes"], "miktar_gramaj": ["gram", "kilo", "miktar", "eksik", "tarti", "porsiyon", "agirlik"],
            "paketleme": ["paket", "ambalaj", "kutu", "koli", "poset", "torba", "sarilmis"], "kargo_teslimat": ["kargo", "kurye", "teslimat", "gec", "zamaninda", "teslim", "geldi", "bekle"],
            "fiyat": ["fiyat", "pahali", "ucuz", "para", "ucret", "indirim", "fahis", "tl"]}

def lex_sentiment(text: str) -> str:
    n = " " + normalize(text) + " "
    neg = sum(n.count(w) for w in NEG); pos = sum(n.count(w) for w in POS)
    return "olumsuz" if neg > pos else "olumlu" if pos > neg else "nötr"

def lex_topics(text: str) -> list[str]:
    n = normalize(text)
    return [t for t, kws in TOPIC_KW.items() if any(k in n for k in kws)]

# ---------------- Özellikler ----------------
class Tfidf:
    def fit(self, texts, min_df=2):
        df = Counter(); 
        for t in texts: df.update(set(grams(t)))
        self.vocab = {g: i for i, g in enumerate(sorted(g for g, c in df.items() if c >= min_df))}
        n = len(texts)
        self.idf = np.array([math.log((1 + n) / (1 + df[g])) + 1 for g in sorted(self.vocab, key=self.vocab.get)])
        return self
    def transform(self, texts):
        X = np.zeros((len(texts), len(self.vocab)))
        for i, t in enumerate(texts):
            for g, c in Counter(grams(t)).items():
                j = self.vocab.get(g)
                if j is not None: X[i, j] = (1 + math.log(c)) * self.idf[j]
            nrm = np.linalg.norm(X[i]); X[i] /= nrm if nrm else 1
        return X

class E5:
    def __init__(self):
        d = ROOT / "model" / "embedding" / "multilingual-e5-small"
        self.tok = Tokenizer.from_file(str(d / "tokenizer.json")); self.sess = ort.InferenceSession(str(d / "model_int8.onnx"))
    def __call__(self, texts, batch=64):
        out = []
        for i in range(0, len(texts), batch):
            enc = [self.tok.encode("query: " + t).ids[:256] for t in texts[i:i + batch]]
            L = max(len(e) for e in enc); ids = np.ones((len(enc), L), dtype=np.int64); mask = np.zeros((len(enc), L), dtype=np.int64)
            for j, e in enumerate(enc): ids[j, :len(e)] = e; mask[j, :len(e)] = 1
            h = self.sess.run(None, {"input_ids": ids, "attention_mask": mask, "token_type_ids": np.zeros_like(ids)})[0]
            v = (h * mask[..., None]).sum(1) / mask.sum(1, keepdims=True)
            out.append(v / np.linalg.norm(v, axis=1, keepdims=True))
        return np.vstack(out)

def read(name): return [json.loads(l) for l in (HERE / "data" / f"{name}.jsonl").read_text(encoding="utf-8").splitlines() if l.strip()]

def topic_matrix(rows): return np.array([[t in r["topics"] for t in TOPICS] for r in rows], dtype=int)

def evaluate(sent_pred, topic_pred, rows):
    ys = [r["sentiment"] for r in rows]; yt = topic_matrix(rows)
    per = {t: round(float(f1_score(yt[:, i], topic_pred[:, i], zero_division=0)), 4) for i, t in enumerate(TOPICS)}
    return {"sentiment_macro_f1": round(float(f1_score(ys, sent_pred, labels=SENT, average="macro", zero_division=0)), 4),
            "sentiment_accuracy": round(float(np.mean([a == b for a, b in zip(ys, sent_pred)])), 4),
            "topic_micro_f1": round(float(f1_score(yt, topic_pred, average="micro", zero_division=0)), 4), "topic_macro_f1": round(float(f1_score(yt, topic_pred, average="macro", zero_division=0)), 4),
            "topic_f1": per}

def fit_lr(Xtr, rtr, Xdev, rdev):
    """Duygu: çok sınıflı LR (C dev'de). Konu: etiket başına LR + dev'de F1'e göre eşik."""
    best = max((C for C in (0.3, 1, 3, 10, 30)), key=lambda C: f1_score([r["sentiment"] for r in rdev], LogisticRegression(C=C, max_iter=2000).fit(Xtr, [r["sentiment"] for r in rtr]).predict(Xdev), average="macro"))
    sent = LogisticRegression(C=best, max_iter=2000).fit(Xtr, [r["sentiment"] for r in rtr])
    Ytr, Ydev = topic_matrix(rtr), topic_matrix(rdev); tops, thr = [], []
    for i in range(len(TOPICS)):
        m = LogisticRegression(C=best, max_iter=2000).fit(Xtr, Ytr[:, i]); p = m.predict_proba(Xdev)[:, 1]
        t = max(np.arange(0.2, 0.81, 0.05), key=lambda t: f1_score(Ydev[:, i], p >= t, zero_division=0)); tops.append(m); thr.append(round(float(t), 2))
    return sent, tops, thr, best

def predict_lr(sent, tops, thr, X):
    ps = sent.predict_proba(X); order = list(sent.classes_)
    sp = [order[i] for i in ps.argmax(1)]
    tp = np.column_stack([(m.predict_proba(X)[:, 1] >= t).astype(int) for m, t in zip(tops, thr)])
    return sp, tp

def export(kind, extra, sent, tops, thr, C):
    order = list(sent.classes_); idx = [order.index(c) for c in SENT]
    return {"type": kind, **extra, "sentiment_classes": SENT, "sentiment_coef": sent.coef_[idx].tolist(), "sentiment_intercept": sent.intercept_[idx].tolist(),
            "topics": TOPICS, "topic_coef": [m.coef_[0].tolist() for m in tops], "topic_intercept": [float(m.intercept_[0]) for m in tops], "topic_thresholds": thr, "C": C, "synthetic": True}

def main():
    sys.stdout.reconfigure(encoding="utf-8")
    tr, dev, te = read("train"), read("dev"), read("test")
    res = {"note": "SENTETİK yorumlar (ml/reviews/make_data.py). Cümle kalıpları elle yazıldığı için gerçek yorumlardan çok daha temizdir; test yorumlarının yarısı eğitimde görülmeyen kalıplar içerir. Etiketleyiciler arası uyum (Cohen kappa) ölçülemedi: bağımsız etiketleyici yok (beklemede).",
           "sizes": {"train": len(tr), "dev": len(dev), "test": len(te)}}
    def base(rows): return [lex_sentiment(r["text"]) for r in rows], np.array([[t in lex_topics(r["text"]) for t in TOPICS] for r in rows], dtype=int)
    res["sozluk"] = {"dev": evaluate(*base(dev), dev), "test": evaluate(*base(te), te)}
    tf = Tfidf().fit([r["text"] for r in tr])
    Xtr, Xd, Xt = (tf.transform([r["text"] for r in rows]) for rows in (tr, dev, te))
    s, tp, th, C = fit_lr(Xtr, tr, Xd, dev); res["tfidf_lr"] = {"C": C, "dev": evaluate(*predict_lr(s, tp, th, Xd), dev), "test": evaluate(*predict_lr(s, tp, th, Xt), te)}
    tf_model = export("tfidf", {"vocab": tf.vocab, "idf": tf.idf.tolist()}, s, tp, th, C)
    enc = E5(); Etr, Ed, Et = (enc([r["text"] for r in rows]) for rows in (tr, dev, te))
    s2, tp2, th2, C2 = fit_lr(Etr, tr, Ed, dev); res["e5_lr"] = {"C": C2, "dev": evaluate(*predict_lr(s2, tp2, th2, Ed), dev), "test": evaluate(*predict_lr(s2, tp2, th2, Et), te)}
    e5_model = export("e5", {"dim": int(Etr.shape[1])}, s2, tp2, th2, C2)
    score = lambda m: (res[m]["dev"]["sentiment_macro_f1"] + res[m]["dev"]["topic_micro_f1"]) / 2
    best = max(("tfidf_lr", "e5_lr"), key=score)
    res["selected"] = {"model": best, "rule": "dev: (duygu makro F1 + konu mikro F1) / 2", "dev_score": {m: round(score(m), 4) for m in ("sozluk", "tfidf_lr", "e5_lr") if m != "sozluk"}}
    # Test'te zor alt küme: eğitimde görülmeyen kalıplar. (Test'in ikinci yarısı; make_data held_out rastgele, işaretlenmediği için tüm test raporlanır.)
    (ROOT / "model" / "reviews").mkdir(parents=True, exist_ok=True)
    chosen = tf_model if best == "tfidf_lr" else e5_model
    mpath = ROOT / "model" / "reviews" / "review-model.json"
    chosen["version"] = datetime.now().strftime("%Y.%m.%d"); chosen["trained_on"] = {"synthetic_reviews": len(tr)}
    mpath.write_text(json.dumps(chosen, ensure_ascii=False), encoding="utf-8")
    # C# paritesi
    sample = [r["text"] for r in te[:12]] + ["Domates çok tazeydi ama kurye geç getirdi.", "paket yırtıktı, 2 kilo ama 1 kilo çıktı", "fiyatı uygun"]
    X = tf.transform(sample) if best == "tfidf_lr" else enc(sample)
    ss, tt, thh = (s, tp, th) if best == "tfidf_lr" else (s2, tp2, th2)
    probs = ss.predict_proba(X); order = list(ss.classes_)
    par = [{"text": t, "sentiment_proba": {c: float(probs[i][order.index(c)]) for c in SENT}, "topic_proba": {TOPICS[j]: float(m.predict_proba(X[i:i + 1])[0, 1]) for j, m in enumerate(tt)}} for i, t in enumerate(sample)]
    (HERE / "parity.json").write_text(json.dumps({"model": best, "cases": par}, ensure_ascii=False), encoding="utf-8")
    (HERE / "results.json").write_text(json.dumps(res, ensure_ascii=False, indent=1), encoding="utf-8")
    from registry import register
    register("review-model", chosen["version"], "review-analysis", mpath, "yorum metni → duygu (3 sınıf) + konu (7 etiket)", {"selected": best, "test": res[best]["test"], "baseline_test": res["sozluk"]["test"], "synthetic": True},
             "ml/reviews/make_data.py", "ml/reviews/RAPOR.md", classes=SENT)
    for m in ("sozluk", "tfidf_lr", "e5_lr"):
        t = res[m]["test"]; print(f"{m:9s} TEST duygu makro F1 {t['sentiment_macro_f1']}  konu mikro {t['topic_micro_f1']} makro {t['topic_macro_f1']}   (dev {res[m]['dev']['sentiment_macro_f1']}/{res[m]['dev']['topic_micro_f1']})")
    print("seçilen:", best)

if __name__ == "__main__":
    main()
