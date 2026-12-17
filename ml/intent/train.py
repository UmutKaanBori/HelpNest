"""Türkçe niyet sınıflandırıcısını eğitir ve C# için dışa aktarır.

Model: karakter n-gram (2–5, kelime sınırlı) TF-IDF + kelime 1–2 gram TF-IDF + çok sınıflı lojistik regresyon.
Hiperparametre: eğitim verisinde 5 katlı tabakalı çapraz doğrulama (makro F1).
Kalibrasyon: doğrulama kümesinde (eval dev) sıcaklık ölçekleme; ECE önce/sonra.
Karar eşikleri (θ1 netleştirme, θ2 devretme): doğrulama kümesinde maliyet duyarlı seçim.
Çıktılar:
  model/intent/intent-lr-v1.json     (C# çıkarımı; HelpNest/IntentModel.cs)
  ml/intent/data/v1/parity.jsonl     (Python ↔ C# eşitlik testi, 200 mesaj)
  ml/intent/metrics.json             (model kartı sayıları)

    python ml/intent/generate_data.py && python ml/intent/train.py
"""
from __future__ import annotations

import hashlib
import json
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
from scipy.sparse import hstack
from sklearn.feature_extraction.text import TfidfVectorizer
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import accuracy_score, confusion_matrix, f1_score
from sklearn.model_selection import StratifiedKFold, cross_val_score
from sklearn.pipeline import FeatureUnion, Pipeline

import generate_data
from common import ACTION_INTENTS, INTENTS, ROOT, analyze_char, analyze_word, load_eval, normalize

HERE = Path(__file__).resolve().parent
DATA = HERE / "data" / "v1"
MODEL_DIR = ROOT / "model" / "intent"
MODEL_FILE = MODEL_DIR / "intent-lr-v1.json"
VERSION = "1.0.0"

# Maliyetler (dev kümesinde eşik seçimi). Yanlış işlem başlatmak, gereksiz soru sormaktan çok pahalıdır.
COST_WRONG_ACTION = 20.0   # işlem niyeti yanlış tahmin edilip akış açılırsa
COST_WRONG_ANSWER = 4.0    # işlem dışı yanlış cevap
COST_CLARIFY = 1.0         # netleştirme sorusu (doğru niyet ilk ikideyse)
COST_CLARIFY_MISS = 2.0    # netleştirme, ama doğru niyet seçeneklerde yok
COST_ESCALATE = 2.5        # gereksiz temsilci aktarımı
ESCALATE_INTENTS = {"human_request", "account_delete", "incident", "out_of_scope"}


def read(path: Path) -> list[dict]:
    return [json.loads(l) for l in path.read_text(encoding="utf-8").splitlines() if l.strip()]


def make_pipeline(c: float, min_df: int = 2) -> Pipeline:
    feats = FeatureUnion([
        ("char", TfidfVectorizer(analyzer=analyze_char, min_df=min_df, sublinear_tf=True, dtype=np.float64)),
        ("word", TfidfVectorizer(analyzer=analyze_word, min_df=min_df, sublinear_tf=True, dtype=np.float64)),
    ])
    return Pipeline([("feats", feats), ("lr", LogisticRegression(C=c, max_iter=3000))])


def softmax(z: np.ndarray) -> np.ndarray:
    z = z - z.max(axis=1, keepdims=True)
    e = np.exp(z)
    return e / e.sum(axis=1, keepdims=True)


def ece(probs: np.ndarray, y: np.ndarray, bins: int = 10) -> float:
    conf = probs.max(axis=1)
    pred = probs.argmax(axis=1)
    total = 0.0
    for lo in np.linspace(0, 1, bins + 1)[:-1]:
        m = (conf > lo) & (conf <= lo + 1 / bins)
        if m.any():
            total += m.mean() * abs((pred[m] == y[m]).mean() - conf[m].mean())
    return float(total)


def fit_temperature(logits: np.ndarray, y: np.ndarray) -> float:
    best_t, best_nll = 1.0, float("inf")
    for t in np.arange(0.2, 5.001, 0.02):
        p = softmax(logits / t)
        nll = -np.log(p[np.arange(len(y)), y] + 1e-12).mean()
        if nll < best_nll:
            best_t, best_nll = float(t), nll
    return round(best_t, 2)


def decision_cost(probs: np.ndarray, y: np.ndarray, classes: list[str], t_action: float, t_info: float, t2: float) -> tuple[float, dict]:
    """İşlem niyeti için t_action, bilgi niyeti için t_info güveni gerekir; altında netleştirme, t2 altında devretme."""
    cost, counts = 0.0, {"auto": 0, "clarify": 0, "escalate": 0, "wrong_action": 0, "wrong_answer": 0}
    for p, yi in zip(probs, y):
        order = np.argsort(-p)
        top, conf, truth = classes[order[0]], p[order[0]], classes[yi]
        t1 = t_action if top in ACTION_INTENTS else t_info
        if conf >= t1:
            counts["auto"] += 1
            if top != truth:
                if top in ACTION_INTENTS:
                    cost += COST_WRONG_ACTION; counts["wrong_action"] += 1
                else:
                    cost += COST_WRONG_ANSWER; counts["wrong_answer"] += 1
        elif conf >= t2:
            counts["clarify"] += 1
            cost += COST_CLARIFY if truth in (classes[order[0]], classes[order[1]]) else COST_CLARIFY_MISS
        else:
            counts["escalate"] += 1
            cost += 0.0 if truth in ESCALATE_INTENTS else COST_ESCALATE
    return cost / len(y), counts


def tag_accuracy(rows: list[dict], pred: list[str], tag: str) -> tuple[int, float | None]:
    idx = [i for i, r in enumerate(rows) if tag in r.get("tags", [])]
    if not idx:
        return 0, None
    return len(idx), float(np.mean([pred[i] == rows[i]["intent"] for i in idx]))


def main() -> None:
    train, val = read(DATA / "train.jsonl"), read(DATA / "val.jsonl")
    dev_rows = load_eval("dev")
    X, y = [r["text"] for r in train], [r["intent"] for r in train]
    Xv, yv = [r["text"] for r in val], [r["intent"] for r in val]

    # 1) Çapraz uydurma (cross-fitting): eval dev mesajları eğitimde de var. Dev'i 5 kata böl; her kat için o katın dev
    #    mesajları (ve artırılmış kopyaları) hariç eğit, o katı tahmin et. Böylece kalibrasyon, eşik ve hiperparametre seçimi
    #    modelin görmediği mesajlarla yapılır. Son model tüm veriyle eğitilir.
    keys = sorted({normalize(t) for t in Xv})
    fold_of = {k: i % 5 for i, k in enumerate(sorted(keys, key=lambda k: hashlib.sha1(k.encode()).hexdigest()))}
    val_fold = np.array([fold_of.get(normalize(t), -1) for t in Xv])
    # Bir eğitim satırı, bir dev mesajına eşit/yakınsa (şablon kopyası, yazım hatalı türevi) o dev mesajının katında dışarıda kalır.
    by_len: dict[int, list[str]] = {}
    for k in keys:
        by_len.setdefault(len(k), []).append(k)
    near_cache: dict[str, frozenset[int]] = {}

    def folds_near(text: str) -> frozenset[int]:
        n = normalize(text)
        if n not in near_cache:
            hits = set()
            for L in range(len(n) - 2, len(n) + 3):
                for k in by_len.get(L, []):
                    if k == n or generate_data.near(n, k):
                        hits.add(fold_of[k])
            near_cache[n] = frozenset(hits)
        return near_cache[n]

    for r in train:
        r["_folds"] = folds_near(r["text"]) | ({fold_of[r["dev_key"]]} if r.get("dev_key") in fold_of else frozenset())
    print("dev katlarına yakın eğitim satırı:", sum(1 for r in train if r["_folds"]))

    def oof_logits(c: float, min_df: int, data: list[dict] | None = None) -> tuple[np.ndarray, list[str]]:
        data = train if data is None else data
        out, classes_ = np.zeros((len(Xv), len(INTENTS))), None
        for k in range(5):
            tr = [r for r in data if k not in r.setdefault("_folds", folds_near(r["text"]) | (
                {fold_of[r["dev_key"]]} if r.get("dev_key") in fold_of else frozenset()))]
            p = make_pipeline(c, min_df).fit([r["text"] for r in tr], [r["intent"] for r in tr])
            classes_ = list(p.named_steps["lr"].classes_)
            idx = np.where(val_fold == k)[0]
            if len(idx):
                out[idx] = p.decision_function([Xv[i] for i in idx])
        rest = np.where(val_fold == -1)[0]
        if len(rest):
            p = make_pipeline(c, min_df).fit(X, y)
            out[rest] = p.decision_function([Xv[i] for i in rest])
        return out, classes_

    grid = {}
    fast = "--fast" in sys.argv  # CI: ızgara araması yerine son seçilen ayar
    oof_cache = {}
    for c in ((30.0,) if fast else (3.0, 10.0, 30.0)):
        for min_df in ((2,) if fast else (1, 2)):
            lg, cls = oof_logits(c, min_df)
            pred = [cls[i] for i in lg.argmax(axis=1)]
            f1 = f1_score(yv, pred, average="macro")
            grid[f"C={c},min_df={min_df}"] = {"oof_dev_f1": float(f1), "oof_dev_acc": float(accuracy_score(yv, pred))}
            oof_cache[(c, min_df)] = (lg, cls)
            print(f"C={c:<5} min_df={min_df}  çapraz uydurma dev makro F1 {f1:.3f}")
    best = max(grid, key=lambda k: grid[k]["oof_dev_f1"])
    c_best, mindf_best = float(best.split(",")[0][2:]), int(best.split("=")[2])
    print("seçilen:", best)

    pipe = make_pipeline(c_best, mindf_best).fit(X, y)
    classes = list(pipe.named_steps["lr"].classes_)
    assert sorted(classes) == sorted(INTENTS), classes
    logits_v, oof_classes = oof_cache[(c_best, mindf_best)]
    assert oof_classes == classes
    yv_idx = np.array([classes.index(t) for t in yv])

    # 2) Kalibrasyon
    raw = softmax(logits_v)
    temp = fit_temperature(logits_v, yv_idx)
    cal = softmax(logits_v / temp)
    ece_before, ece_after = ece(raw, yv_idx), ece(cal, yv_idx)
    print(f"sıcaklık T={temp}  ECE {ece_before:.3f} -> {ece_after:.3f}")

    # Katdışı dev olasılıkları (Prompt 05 kademeli yönlendirici τ eğrisi için)
    (HERE / "oof_dev.json").write_text(json.dumps({"classes": classes, "labels": yv, "texts": Xv, "probs": cal.round(6).tolist()}, ensure_ascii=False), encoding="utf-8")

    # 3) Eşikler (maliyet duyarlı, dev)
    best_cost, t1, t_info, t2, best_counts = float("inf"), 0.5, 0.5, 0.2, {}
    for a in np.arange(0.30, 0.96, 0.05):
        for i in np.arange(0.20, 0.96, 0.05):
            for b in np.arange(0.05, min(a, i), 0.05):
                cst, cnt = decision_cost(cal, yv_idx, classes, a, i, b)
                if cst < best_cost - 1e-9:
                    best_cost, t1, t_info, t2, best_counts = cst, round(float(a), 2), round(float(i), 2), round(float(b), 2), cnt
    print(f"eşikler işlem={t1} bilgi={t_info} devret={t2}  ortalama maliyet {best_cost:.3f}  {best_counts}")

    # 4) Ölçümler (dev = doğrulama). Test bölümü burada kullanılmaz; test skoru tests/Eval ile alınır.
    pred_v = [classes[i] for i in cal.argmax(axis=1)]
    dev_pred = pred_v  # çapraz uydurma tahminleri (dev satırları val ile aynı sırada)
    tags = {t: tag_accuracy(dev_rows, list(dev_pred), t) for t in ("typo", "suffix", "slang", "no_diacritics", "injection", "conditional")}

    # 5) Artırmanın etkisi: aynı ayarla artırmasız veriyle eğit, dev'de karşılaştır.
    noaug, _, noaug_stats = generate_data.build(False) if not fast else (train[:50], None, {"train": 0})
    lg_noaug, cls_noaug = oof_logits(c_best, mindf_best, noaug) if not fast else (logits_v, classes)
    noaug_pred = [cls_noaug[i] for i in lg_noaug.argmax(axis=1)]
    aug_effect = {
        "with_augmentation": {"train_size": len(train), "dev_macro_f1": float(f1_score(yv, pred_v, average="macro")),
                              "dev_typo_acc": tags["typo"][1]},
        "without_augmentation": {"train_size": noaug_stats["train"],
                                 "dev_macro_f1": float(f1_score([r["intent"] for r in dev_rows], noaug_pred, average="macro")),
                                 "dev_typo_acc": tag_accuracy(dev_rows, noaug_pred, "typo")[1]},
    }
    print("artırma etkisi:", json.dumps(aug_effect, ensure_ascii=False))

    # 6) Gecikme (Python, referans)
    t0 = time.perf_counter()
    for txt in Xv:
        pipe.decision_function([txt])
    py_ms = (time.perf_counter() - t0) * 1000 / len(Xv)

    # 7) Dışa aktarım (float32 hassasiyetinde metin)
    char_vec = pipe.named_steps["feats"].transformer_list[0][1]
    word_vec = pipe.named_steps["feats"].transformer_list[1][1]
    lr = pipe.named_steps["lr"]
    r7 = lambda v: float(f"{v:.7g}")
    model = {
        "name": "intent-lr", "version": VERSION, "classes": classes,
        "preprocess": "normalize: tr lower + ascii fold + [a-z0-9] + 'qq' for '?'; char_wb 2-5; word 1-2; sublinear tf; smooth idf; l2 per block",
        "char": {"vocab": {k: int(v) for k, v in char_vec.vocabulary_.items()}, "idf": [r7(v) for v in char_vec.idf_]},
        "word": {"vocab": {k: int(v) for k, v in word_vec.vocabulary_.items()}, "idf": [r7(v) for v in word_vec.idf_]},
        "coef": [[r7(v) for v in row] for row in lr.coef_],
        "intercept": [r7(v) for v in lr.intercept_],
        "temperature": temp, "thresholds": {"clarify_action": t1, "clarify_info": t_info, "escalate": t2},
        "trained_at": datetime.now(timezone.utc).isoformat(timespec="seconds"),
    }
    MODEL_DIR.mkdir(parents=True, exist_ok=True)
    MODEL_FILE.write_text(json.dumps(model, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    sha = hashlib.sha256(MODEL_FILE.read_bytes()).hexdigest()

    # 8) Eşitlik referansı: dışa aktarılan (yuvarlanmış) parametrelerle numpy çıkarımı + sklearn farkı
    parity_msgs = (Xv + X)[:200]
    ref = export_predict(model, parity_msgs)
    sk = softmax(pipe.decision_function(parity_msgs) / temp)
    sk_diff = float(np.abs(ref - sk).max())
    with (DATA / "parity.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for msg, p in zip(parity_msgs, ref):
            f.write(json.dumps({"text": msg, "label": classes[int(p.argmax())], "probs": [float(x) for x in p]}, ensure_ascii=False) + "\n")
    print(f"sklearn ↔ dışa aktarılan model en büyük olasılık farkı: {sk_diff:.2e}")

    cm = confusion_matrix(yv, pred_v, labels=classes)
    metrics = {
        "version": VERSION, "model_file": str(MODEL_FILE.relative_to(ROOT)).replace("\\", "/"), "sha256": sha,
        "size_bytes": MODEL_FILE.stat().st_size, "features": {"char": len(char_vec.vocabulary_), "word": len(word_vec.vocabulary_)},
        "hyperparameters": {"C": c_best, "min_df": mindf_best}, "grid": grid,
        "train_size": len(train), "val_size": len(val), "per_intent_train": generate_data.Counter(y),
        "dev": {"accuracy": float(accuracy_score(yv, pred_v)), "macro_f1": float(f1_score(yv, pred_v, average="macro")),
                "tags": {k: {"n": v[0], "accuracy": v[1]} for k, v in tags.items()}},
        "calibration": {"temperature": temp, "ece_before": ece_before, "ece_after": ece_after, "bins": 10},
        "thresholds": {"clarify_action": t1, "clarify_info": t_info, "escalate": t2, "dev_mean_cost": best_cost, "dev_decisions": best_counts,
                       "costs": {"wrong_action": COST_WRONG_ACTION, "wrong_answer": COST_WRONG_ANSWER, "clarify": COST_CLARIFY,
                                 "clarify_miss": COST_CLARIFY_MISS, "escalate": COST_ESCALATE}},
        "augmentation_effect": aug_effect, "python_ms_per_message": py_ms, "sklearn_export_max_prob_diff": sk_diff,
        "dev_confusion": {"labels": classes, "matrix": cm.tolist()},
    }
    (HERE / "metrics.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2, default=dict), encoding="utf-8")
    sys.path.insert(0, str(ROOT / "ml"))
    import registry
    registry.upsert({
        "name": "intent-lr", "version": VERSION, "task": "intent", "status": "active",
        "file": metrics["model_file"], "input": "Türkçe metin (≤ 4000 karakter)", "classes": classes,
        "calibration": {"method": "temperature", "temperature": temp, "ece_before": ece_before, "ece_after": ece_after},
        "thresholds": {"clarify_action": t1, "clarify_info": t_info, "escalate": t2},
        "metrics": {"dev_macro_f1": metrics["dev"]["macro_f1"], "dev_accuracy": metrics["dev"]["accuracy"],
                    "oof_dev_macro_f1": grid[best]["oof_dev_f1"]},
        "data_card": "ml/intent/DATA_CARD.md", "model_card": "ml/intent/MODEL_CARD.md",
        "created_at": model["trained_at"],
    })
    print(f"model: {MODEL_FILE} ({MODEL_FILE.stat().st_size / 1e6:.2f} MB) sha256={sha[:12]}… (model/registry.json güncellendi)")


def export_predict(model: dict, texts: list[str]) -> np.ndarray:
    """C# IntentModel.Predict'in Python karşılığı; yalnızca dışa aktarılan JSON'u kullanır."""
    from collections import Counter
    from common import char_ngrams, word_ngrams

    def block(grams, spec):
        counts = Counter(g for g in grams if g in spec["vocab"])
        vec = {spec["vocab"][g]: (1 + np.log(c)) * spec["idf"][spec["vocab"][g]] for g, c in counts.items()}
        norm = np.sqrt(sum(v * v for v in vec.values())) or 1.0
        return {k: v / norm for k, v in vec.items()}

    coef = np.array(model["coef"]); b = np.array(model["intercept"]); off = len(model["char"]["idf"])
    out = []
    for t in texts:
        n = normalize(t)
        x = np.zeros(coef.shape[1])
        for k, v in block(char_ngrams(n), model["char"]).items():
            x[k] = v
        for k, v in block(word_ngrams(n), model["word"]).items():
            x[off + k] = v
        out.append(coef @ x + b)
    return softmax(np.array(out) / model["temperature"])


if __name__ == "__main__":
    main()
