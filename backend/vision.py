from pathlib import Path

from ultralytics import YOLO


PROJECT_ROOT = Path(__file__).resolve().parents[1]
MODEL_PATH = PROJECT_ROOT / "model" / "best.pt"

# Model process boyunca yalnızca bir kez yüklenir. Bu modül hem API'nin hem de
# test_model.py'nin aynı tahmin yolunu kullanmasını sağlar.
model = YOLO(str(MODEL_PATH))


def tahmin_et(gorsel_yolu: str | Path) -> tuple[str, float]:
    """Tek bir görsel için sınıf adı ve güven oranını döndürür."""
    sonuc = model.predict(str(gorsel_yolu), verbose=False)[0]
    if sonuc.probs is None:
        raise ValueError("Model sınıflandırma olasılığı üretmedi.")

    sinif_id = sonuc.probs.top1
    return model.names[sinif_id], float(sonuc.probs.top1conf.item())
