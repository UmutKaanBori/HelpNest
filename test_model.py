from ultralytics import YOLO


model = YOLO("model/best.pt")


results = model.predict("test.jpg")


result = results[0]


class_id = result.probs.top1
class_name = model.names[class_id]
confidence = result.probs.top1conf.item()

print("Tahmin:", class_name)
print(f"Güven oranı: %{confidence * 100:.2f}")