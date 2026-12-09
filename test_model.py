from backend.vision import PROJECT_ROOT, tahmin_et


for gorsel in sorted((PROJECT_ROOT / "uploads").glob("*")):
    if not gorsel.is_file():
        continue
    sinif, guven = tahmin_et(gorsel)
    print("Tahmin:", sinif)
    print(f"Güven oranı: %{guven * 100:.2f}")
