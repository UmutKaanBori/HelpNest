"""Fotoğraf tekrarı ölçümü (eklenti seti Prompt 04). **Tüm görseller SENTETİK.**

Gerçek iade fotoğrafı kümesi yok (Prompt 03, beklemede). Bu yüzden "meyve benzeri" sentetik görseller üretilir:
zemin üzerinde bir ürün elipsi, renk ve leke deseni sınıfa göre (12 sınıf × taze/çürük renk paleti), konum, boyut, leke
dağılımı ve zemin dokusu her kaynak görselde rastgele. Pozitif çiftler: aynı kaynağın dönüştürülmüş kopyaları. Zor negatifler:
aynı sınıftan farklı kaynak görseller (iki farklı "çürük domates"). Kaynaklar dev/test olarak ikiye ayrılır; eşik dev'de
(yanlış alarm oranı ≤ %1) seçilir, test'te raporlanır.

Yöntemler: SHA-256 (taban), dHash, pHash (ayna dahil en küçük uzaklık), model embedding'i (best.onnx'in son katman öncesi
1280 boyutlu çıktısı, kosinüs benzerliği).

Kullanım: python ml/fraud/hash_eval.py [--sources 240] [--seed 7]
Çıktı: ml/fraud/hash_results.json, ml/fraud/parity.json (C# eşitlik testi için), docs/img/fraud-pr.png
"""
from __future__ import annotations

import argparse, hashlib, io, json, sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageEnhance, ImageFilter, ImageOps
from sklearn.metrics import average_precision_score, precision_recall_curve

sys.path.insert(0, str(Path(__file__).resolve().parent))
from hashes import compute, hamming  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
PALETTE = [((200, 30, 30), (120, 60, 20)), ((230, 200, 40), (110, 80, 20)), ((40, 150, 40), (90, 90, 30)), ((60, 140, 60), (70, 60, 30)),
           ((240, 120, 30), (110, 60, 20)), ((50, 130, 60), (90, 100, 40)), ((240, 170, 40), (120, 70, 30)), ((70, 140, 50), (80, 70, 30)),
           ((250, 140, 20), (120, 80, 30)), ((190, 150, 100), (90, 70, 40)), ((220, 30, 50), (100, 40, 30)), ((210, 40, 30), (100, 50, 20))]


def synth(rng: np.random.Generator, cls: int) -> Image.Image:
    W, H = 640, 480
    base = rng.integers(170, 235)
    bg = np.full((H, W, 3), base, np.float32) + rng.normal(0, 6, (H, W, 1))
    yy, xx = np.mgrid[0:H, 0:W]
    fresh, rot = PALETTE[cls // 2], cls % 2 == 1
    color = np.array(fresh[0] if not rot else fresh[1], np.float32)
    for _ in range(int(rng.integers(1, 4))):  # 1–3 ürün
        cx, cy = rng.uniform(0.25, 0.75) * W, rng.uniform(0.3, 0.7) * H
        rx, ry = rng.uniform(60, 150), rng.uniform(50, 120)
        mask = ((xx - cx) / rx) ** 2 + ((yy - cy) / ry) ** 2 <= 1
        shade = 1 - 0.35 * np.clip(((xx - cx + rx * 0.4) / rx) ** 2 + ((yy - cy + ry * 0.4) / ry) ** 2, 0, 1)
        bg[mask] = (color * shade[..., None])[mask] + rng.normal(0, 4, (mask.sum(), 3))
        for _ in range(int(rng.integers(3, 25 if rot else 6))):  # lekeler (çürükte daha çok)
            sx, sy, sr = cx + rng.uniform(-rx, rx) * 0.7, cy + rng.uniform(-ry, ry) * 0.7, rng.uniform(4, 22)
            spot = (((xx - sx) ** 2 + (yy - sy) ** 2) <= sr ** 2) & mask
            bg[spot] = bg[spot] * rng.uniform(0.35, 0.7)
    return Image.fromarray(np.clip(bg, 0, 255).astype(np.uint8))


def jpeg(im: Image.Image, q: int) -> Image.Image:
    b = io.BytesIO(); im.save(b, "JPEG", quality=q); b.seek(0); return Image.open(b).convert("RGB")


def transforms(rng: np.random.Generator, im: Image.Image) -> list[tuple[str, Image.Image]]:
    W, H = im.size
    out = []
    s = rng.uniform(0.4, 0.8); out.append(("yeniden_boyut", im.resize((int(W * s), int(H * s)), Image.BILINEAR)))
    c = rng.uniform(0.05, 0.20); dx, dy = int(W * c * rng.uniform(0, 1)), int(H * c * rng.uniform(0, 1))
    out.append(("kirpma", im.crop((dx, dy, W - int(W * c) + dx, H - int(H * c) + dy))))
    out.append(("jpeg", jpeg(im, int(rng.integers(40, 91)))))
    out.append(("parlaklik", ImageEnhance.Brightness(im).enhance(rng.uniform(0.8, 1.2))))
    out.append(("ayna", ImageOps.mirror(im)))
    # Ekrandan telefonla çekilmiş gibi: hafif perspektif, bulanıklık, kontrast/renk kayması, düşük kalite JPEG
    m = rng.uniform(0.02, 0.06)
    coeffs = (1 + rng.uniform(-m, m), rng.uniform(-m, m), rng.uniform(-W * m, W * m), rng.uniform(-m, m), 1 + rng.uniform(-m, m), rng.uniform(-H * m, H * m),
              rng.uniform(-m, m) / W, rng.uniform(-m, m) / H)
    ph = im.transform((W, H), Image.PERSPECTIVE, coeffs, Image.BILINEAR, fillcolor=(30, 30, 30)).filter(ImageFilter.GaussianBlur(rng.uniform(0.8, 1.8)))
    ph = ImageEnhance.Contrast(ImageEnhance.Color(ph).enhance(rng.uniform(0.8, 1.1))).enhance(rng.uniform(0.8, 1.0))
    out.append(("ekran_fotografi", jpeg(ph, int(rng.integers(50, 80)))))
    return out


def embed_session():
    try:
        import onnx, onnxruntime as ort
    except ImportError:
        return None, "onnx paketi yok"
    m = onnx.load(str(ROOT / "model" / "best.onnx"))
    name = "/model.10/Flatten_output_0"
    if not any(name in n.output for n in m.graph.node):
        return None, "ara katman bulunamadı"
    m.graph.output.append(onnx.helper.make_tensor_value_info(name, onnx.TensorProto.FLOAT, None))
    return ort.InferenceSession(m.SerializeToString()), name


def embed(sess, im: Image.Image) -> np.ndarray:
    w, h = im.size; s = 224 / min(w, h)
    im = im.convert("RGB").resize((max(224, round(w * s)), max(224, round(h * s))), Image.BICUBIC)
    w, h = im.size; l, t = (w - 224) // 2, (h - 224) // 2
    x = (np.asarray(im.crop((l, t, l + 224, t + 224)), np.float32) / 255).transpose(2, 0, 1)[None]
    v = sess.run(["/model.10/Flatten_output_0"], {sess.get_inputs()[0].name: x})[0].reshape(-1)
    return v / (np.linalg.norm(v) + 1e-12)


def main():
    ap = argparse.ArgumentParser(); ap.add_argument("--sources", type=int, default=240); ap.add_argument("--seed", type=int, default=7)
    a = ap.parse_args()
    rng = np.random.default_rng(a.seed)
    sess, emb_note = embed_session()
    items = []  # (split, source, cls, kind, image)
    for s in range(a.sources):
        cls = int(rng.integers(0, 24)); split = "dev" if s % 2 == 0 else "test"
        im = jpeg(synth(rng, cls), 92)
        items.append((split, s, cls, "kaynak", im))
        for kind, t in transforms(rng, im):
            items.append((split, s, cls, kind, t))
    feats = []
    for split, s, cls, kind, im in items:
        b = io.BytesIO(); im.save(b, "JPEG", quality=92)
        d, p, dm, pm = compute(im)
        feats.append({"split": split, "src": s, "cls": cls, "kind": kind, "sha": hashlib.sha256(b.getvalue()).hexdigest(), "d": d, "p": p, "dm": dm, "pm": pm,
                      "e": embed(sess, im) if sess else None})
    # Eşitlik dosyası: C# testi aynı üç görselin özetlerini hesaplar
    par_dir = ROOT / "ml" / "fraud" / "parity"; par_dir.mkdir(parents=True, exist_ok=True)
    parity = []
    for i in range(3):
        path = par_dir / f"p{i}.png"; items[i * 7][4].save(path)
        d, p, dm, pm = compute(Image.open(path))
        parity.append({"file": f"ml/fraud/parity/p{i}.png", "dhash": f"{d:016x}", "phash": f"{p:016x}", "dhash_mirror": f"{dm:016x}", "phash_mirror": f"{pm:016x}"})
    (ROOT / "ml" / "fraud" / "parity.json").write_text(json.dumps(parity, indent=2), encoding="utf-8")

    def pairs(split):
        src = [f for f in feats if f["split"] == split and f["kind"] == "kaynak"]
        pos = [(next(x for x in src if x["src"] == f["src"]), f) for f in feats if f["split"] == split and f["kind"] != "kaynak"]
        neg_hard = [(a_, b_) for i, a_ in enumerate(src) for b_ in src[i + 1:] if a_["cls"] == b_["cls"]]
        neg_other = [(a_, b_) for i, a_ in enumerate(src) for b_ in src[i + 1:] if a_["cls"] != b_["cls"]]
        return pos, neg_hard, neg_other

    methods = {
        "sha256": lambda x, y: 1.0 if x["sha"] == y["sha"] else 0.0,
        "dhash": lambda x, y: 64 - min(hamming(x["d"], y["d"]), hamming(x["dm"], y["d"])),
        "phash": lambda x, y: 64 - min(hamming(x["p"], y["p"]), hamming(x["pm"], y["p"])),
    }
    if sess:
        methods["embedding"] = lambda x, y: float(x["e"] @ y["e"])
    report = {"note": "SENTETİK görseller (hash_eval.py içindeki üreteç); gerçek iade fotoğrafı değildir.", "embedding": emb_note, "methods": {}}
    for split in ("dev", "test"):
        pos, nh, no = pairs(split)
        report[f"{split}_pairs"] = {"positive": len(pos), "hard_negative": len(nh), "other_negative": len(no)}
    import matplotlib; matplotlib.use("Agg"); import matplotlib.pyplot as plt
    fig, ax = plt.subplots(figsize=(5, 4))
    for name, f in methods.items():
        res = {}
        scores = {}
        for split in ("dev", "test"):
            pos, nh, no = pairs(split)
            sp = np.array([f(x, y) for x, y in pos]); sh = np.array([f(x, y) for x, y in nh]); so = np.array([f(x, y) for x, y in no])
            scores[split] = (sp, sh, so, [k for _, k in [(None, y["kind"]) for _, y in pos]])
        sp, sh, so, _ = scores["dev"]
        neg = np.concatenate([sh, so])
        # Eşik: dev'de yanlış alarm oranı ≤ %1 olan en düşük eşik (skor ≥ eşik → eşleşme)
        cands = sorted(set(np.concatenate([sp, neg]).tolist()))
        thr = next((c for c in cands if (neg >= c).mean() <= 0.01), cands[-1])
        for split in ("dev", "test"):
            sp, sh, so, kinds = scores[split]
            y = np.r_[np.ones(len(sp)), np.zeros(len(sh) + len(so))]; s = np.r_[sp, sh, so]
            tp = (sp >= thr).sum(); fp = (sh >= thr).sum() + (so >= thr).sum()
            per_kind = {k: float(np.mean([v >= thr for v, kk in zip(sp, kinds) if kk == k])) for k in sorted(set(kinds))}
            res[split] = {"pr_auc": round(float(average_precision_score(y, s)), 4), "recall": round(float(tp / len(sp)), 4),
                          "precision": round(float(tp / max(1, tp + fp)), 4), "false_alarm_rate": round(float(fp / (len(sh) + len(so))), 4),
                          "hard_negative_false_alarm_rate": round(float((sh >= thr).mean()), 4), "recall_by_transform": {k: round(v, 3) for k, v in per_kind.items()}}
            if split == "test":
                pr, rc, _ = precision_recall_curve(y, s); ax.plot(rc, pr, label=f"{name} (AP {res['test']['pr_auc']:.2f})")
        res["threshold"] = thr if name in ("sha256", "embedding") else int(thr)
        if name in ("dhash", "phash"): res["max_hamming"] = int(64 - thr)
        report["methods"][name] = res
    ax.set_xlabel("Duyarlılık"); ax.set_ylabel("Kesinlik"); ax.set_title("Fotoğraf tekrarı, test (sentetik)"); ax.legend(fontsize=8)
    (ROOT / "docs" / "img").mkdir(exist_ok=True); fig.tight_layout(); fig.savefig(ROOT / "docs" / "img" / "fraud-pr.png", dpi=140)
    # Arama süresi: 5.000 kayıtlı özet içinde doğrusal tarama (Python; C# testi ayrıca ölçer)
    import time
    stored = [int(x) for x in rng.integers(0, 2**63, 5000)]; q = feats[0]["p"]; t0 = time.perf_counter()
    for _ in range(20): min(hamming(q, h) for h in stored)
    report["linear_scan_5000_ms_python"] = round((time.perf_counter() - t0) / 20 * 1000, 2)
    (ROOT / "ml" / "fraud" / "hash_results.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({k: (v if k != "methods" else {m: {s: r[s] if s in ("dev", "test") else r[s] for s in r} for m, r in v.items()}) for k, v in report.items()}, ensure_ascii=False, indent=1)[:4000])


if __name__ == "__main__":
    main()
