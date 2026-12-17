"""Görsel modelleri kayıt defterine işler (SHA-256, sınıflar, sıcaklık). Kalibrasyon evaluate.py ile güncellenir.

    python ml/vision/register.py
"""
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "ml"))
import registry  # noqa: E402

classes = list(json.loads((ROOT / "model" / "best_classes.json").read_text(encoding="utf-8")).values())
existing = {(m["name"], m["version"]): m for m in registry.load()["models"]}
prev = existing.get(("vision-produce", "1.0.0"), {})
registry.upsert({
    "name": "vision-produce", "version": "1.0.0", "task": "image-classification", "status": "active", "file": "model/best.onnx",
    "input": "RGB 224×224, [0,1], merkez kırpma", "classes": classes,
    "calibration": prev.get("calibration") or {"method": "temperature", "temperature": 1.0, "ece_before": None, "ece_after": None,
                                               "note": "bağımsız doğrulama kümesi yok; T=1 (kalibrasyonsuz)"},
    "metrics": prev.get("metrics") or {"status": "ölçülmedi: bağımsız test kümesi yok"},
    "data_card": "ml/vision/DATA_CARD.md", "model_card": "ml/vision/MODEL_CARD.md", "created_at": "2026-12-09T00:00:00+00:00",
})
for name, file, desc in (("vision-face-detect", "model/face_detection_yunet_2023mar.onnx", "YuNet 2023mar (OpenCV Zoo)"),
                         ("vision-face-embed", "model/face_recognition_sface_2021dec.onnx", "SFace 2021dec (OpenCV Zoo)")):
    registry.upsert({"name": name, "version": "1.0.0", "task": "face", "status": "active", "file": file, "input": desc, "classes": [],
                     "metrics": {"note": "KVKK: biyometrik veri; Prompt 11 kararı bekleniyor"}, "data_card": "", "model_card": "ml/vision/MODEL_CARD.md",
                     "created_at": "2026-12-09T00:00:00+00:00"})
print("kayıt defteri güncellendi")
