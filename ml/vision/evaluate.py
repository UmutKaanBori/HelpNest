"""Görsel iade modelinin bağımsız değerlendirmesi ve kalibrasyonu.

Klasör yapısı (her sınıf bir klasör, adlar model/best_classes.json ile aynı):
    <veri>/val/<sınıf>/*.jpg     kalibrasyon (sıcaklık) için
    <veri>/test/<sınıf>/*.jpg    raporlanan metrikler için (eğitimde ve kalibrasyonda kullanılmaz)
    <veri>/ood/*.jpg             meyve/sebze olmayan, bulanık, karanlık fotoğraflar (kapsam dışı testi)

    python ml/vision/evaluate.py --data <veri> [--write-registry]

Ölçülenler: doğruluk, makro F1, hatalı "çürük" / "taze" öneri oranları, sınıf bazında kesinlik/duyarlılık, karışıklık matrisi, "çürük" için hatalı onay oranı (para kaybı:
taze ürüne çürük dendi ve güven ≥ eşik) ve hatalı ret oranı (çürük ürün eşiğin altında kaldı), ECE önce/sonra, güvenilirlik
diyagramı (docs/img/vision-reliability.png), kapsam dışı örneklerde yanlış kabul oranı. Ön işleme C# VisionService ile aynıdır.
Sıcaklık yalnızca val kümesinde seçilir; --write-registry ile model/registry.json'a yazılır (C# softmax(log p / T) uygular).
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

import numpy as np
import onnxruntime as ort
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml"))
import registry  # noqa: E402

CLASSES = list(json.loads((ROOT / "model" / "best_classes.json").read_text(encoding="utf-8")).values())
MIN_TOP, MAX_ENTROPY = 0.50, 0.70  # HelpNest/VisionMlOps.cs ile aynı


def preprocess(path: Path) -> np.ndarray:
    im = Image.open(path).convert("RGB")
    w, h = im.size
    s = 224 / min(w, h)
    im = im.resize((max(224, round(w * s)), max(224, round(h * s))), Image.BICUBIC)
    w, h = im.size
    left, top = (w - 224) // 2, (h - 224) // 2
    im = im.crop((left, top, left + 224, top + 224))
    return (np.asarray(im, dtype=np.float32) / 255.0).transpose(2, 0, 1)


def predict(sess, files: list[Path]) -> np.ndarray:
    name = sess.get_inputs()[0].name
    return np.vstack([sess.run(None, {name: preprocess(f)[None]})[0].reshape(1, -1) for f in files])


def temp(p: np.ndarray, t: float) -> np.ndarray:
    z = np.log(np.clip(p, 1e-12, 1)) / t
    z -= z.max(1, keepdims=True)
    e = np.exp(z)
    return e / e.sum(1, keepdims=True)


def ece(p: np.ndarray, y: np.ndarray, bins: int = 10):
    conf, pred = p.max(1), p.argmax(1)
    total, curve = 0.0, []
    for lo in np.linspace(0, 1, bins + 1)[:-1]:
        m = (conf > lo) & (conf <= lo + 1 / bins)
        if m.any():
            acc, c = float((pred[m] == y[m]).mean()), float(conf[m].mean())
            total += m.mean() * abs(acc - c)
            curve.append((c, acc, int(m.sum())))
    return float(total), curve


def dhash(path: Path, size: int = 8) -> int:
    """Algısal fark özeti (dHash, 64 bit): küçük ölçek/sıkıştırma farklarına dayanıklı; sızıntı kontrolü için."""
    im = Image.open(path).convert("L").resize((size + 1, size), Image.BILINEAR)
    a = np.asarray(im, dtype=np.int16)
    bits = (a[:, 1:] > a[:, :-1]).flatten()
    return int("".join("1" if b else "0" for b in bits), 2)


def leakage_filter(files: list[Path], y: np.ndarray, train_dir: Path | None, max_distance: int):
    """Eğitim kümesindeki bir görsele dHash Hamming uzaklığı ≤ max_distance olan test görsellerini eler."""
    if train_dir is None or not train_dir.exists():
        return files, y, {"checked": False, "reason": "eğitim kümesi elde yok; sızıntı denetlenemedi (risk)"}
    train = [dhash(f) for f in train_dir.rglob("*") if f.suffix.lower() in (".jpg", ".jpeg", ".png")]
    keep = [i for i, f in enumerate(files) if not any(bin(dhash(f) ^ h).count("1") <= max_distance for h in train)]
    return [files[i] for i in keep], y[keep], {"checked": True, "train_images": len(train), "removed": len(files) - len(keep), "max_distance": max_distance}


def load(split_dir: Path):
    files, y = [], []
    for i, c in enumerate(CLASSES):
        for f in sorted((split_dir / c).glob("*")) if (split_dir / c).exists() else []:
            if f.suffix.lower() in (".jpg", ".jpeg", ".png"):
                files.append(f); y.append(i)
    return files, np.array(y)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--threshold", type=float, default=0.8, help="mağaza otomatik onay eşiği")
    ap.add_argument("--write-registry", action="store_true")
    ap.add_argument("--train-dir", help="modelin eğitim kümesi (varsa): test görselleri dHash ile buna karşı elenir")
    ap.add_argument("--max-hamming", type=int, default=6)
    a = ap.parse_args()
    data = Path(a.data)
    sess = ort.InferenceSession(str(ROOT / "model" / "best.onnx"))
    report = {}
    vf, vy = load(data / "val")
    T = 1.0
    if len(vf):
        pv = predict(sess, vf)
        best = min(np.arange(0.3, 5.0, 0.02), key=lambda t: -np.log(temp(pv, t)[np.arange(len(vy)), vy] + 1e-12).mean())
        T = round(float(best), 2)
        report["val"] = {"n": len(vf), "ece_before": ece(pv, vy)[0], "ece_after": ece(temp(pv, T), vy)[0], "temperature": T}
    tf, ty = load(data / "test")
    tf, ty, leak = leakage_filter(tf, ty, Path(a.train_dir) if a.train_dir else None, a.max_hamming)
    report["leakage"] = leak
    if not len(tf):
        print("test klasörü boş: metrik üretilemedi"); return
    raw = predict(sess, tf)
    p = temp(raw, T)
    pred = p.argmax(1)
    rotten = np.array([c.startswith("rotten") for c in CLASSES])
    auto = rotten[pred] & (p.max(1) >= a.threshold)
    report["test"] = {
        "n": len(tf), "accuracy": float((pred == ty).mean()),
        "per_class": {c: {"precision": float(((pred == i) & (ty == i)).sum() / max(1, (pred == i).sum())),
                          "recall": float(((pred == i) & (ty == i)).sum() / max(1, (ty == i).sum())), "support": int((ty == i).sum())}
                      for i, c in enumerate(CLASSES)},
        "macro_f1": float(np.mean([2 * pr * rc / (pr + rc) if pr + rc else 0.0 for pr, rc in (
            (((pred == i) & (ty == i)).sum() / max(1, (pred == i).sum()), ((pred == i) & (ty == i)).sum() / max(1, (ty == i).sum()))
            for i in range(len(CLASSES)) if (ty == i).any())])),
        # WooCommerce öneri hataları (eşik yok; öneri = en olası sınıfın taze/çürük tarafı):
        "false_rotten_suggestion_rate": float((rotten[pred] & ~rotten[ty]).sum() / max(1, (~rotten[ty]).sum())),  # mağazanın para kaybı riski
        "false_fresh_suggestion_rate": float((~rotten[pred] & rotten[ty]).sum() / max(1, rotten[ty].sum())),    # müşteri memnuniyetsizliği
        "false_approval_rate": float((auto & ~rotten[ty]).sum() / max(1, (~rotten[ty]).sum())),
        "false_rejection_rate": float((~auto & rotten[ty]).sum() / max(1, rotten[ty].sum())),
        "ece_before": ece(raw, ty)[0], "ece_after": ece(p, ty)[0], "temperature": T,
        "confusion": [[int(((ty == i) & (pred == j)).sum()) for j in range(len(CLASSES))] for i in range(len(CLASSES))],
    }
    of = [f for f in sorted((data / "ood").glob("*")) if f.suffix.lower() in (".jpg", ".jpeg", ".png")] if (data / "ood").exists() else []
    if of:
        po = temp(predict(sess, of), T)
        ent = -(po * np.log(np.clip(po, 1e-12, 1))).sum(1) / np.log(po.shape[1])
        accepted = (po.max(1) >= MIN_TOP) & (ent <= MAX_ENTROPY)
        report["ood"] = {"n": len(of), "false_accept_rate": float(accepted.mean()),
                         "note": "C# tarafında ek olarak fotoğraf kalitesi (parlaklık, kontrast, bulanıklık) kontrol edilir"}
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    fig, ax = plt.subplots(figsize=(4.5, 4.5))
    for probs, lab in ((raw, "önce (T=1)"), (p, f"sonra (T={T})")):
        _, curve = ece(probs, ty)
        ax.plot([c for c, _, _ in curve], [acc for _, acc, _ in curve], "o-", label=lab)
    ax.plot([0, 1], [0, 1], "k--", lw=0.8)
    ax.set_xlabel("Ortalama güven"); ax.set_ylabel("Doğruluk"); ax.set_title("Güvenilirlik diyagramı (test)"); ax.legend()
    (ROOT / "docs" / "img").mkdir(parents=True, exist_ok=True)
    fig.savefig(ROOT / "docs" / "img" / "vision-reliability.png", dpi=150)
    (ROOT / "ml" / "vision" / "evaluation.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps({k: {kk: vv for kk, vv in v.items() if kk not in ("per_class", "confusion")} for k, v in report.items()}, indent=2))
    if a.write_registry:
        entry = next(m for m in registry.load()["models"] if m["name"] == "vision-produce" and m["status"] == "active")
        entry["calibration"] = {"method": "temperature", "temperature": T, "ece_before": report["test"]["ece_before"], "ece_after": report["test"]["ece_after"]}
        entry["metrics"] = {k: report["test"][k] for k in ("n", "accuracy", "macro_f1", "false_rotten_suggestion_rate", "false_fresh_suggestion_rate", "false_approval_rate", "false_rejection_rate")} | ({"ood_false_accept": report["ood"]["false_accept_rate"]} if "ood" in report else {})
        registry.upsert(entry)
        print("kayıt defteri güncellendi")


if __name__ == "__main__":
    main()
