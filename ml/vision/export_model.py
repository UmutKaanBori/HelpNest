"""Training/deployment artifact export only; never imported by the .NET application."""
from pathlib import Path
from ultralytics import YOLO
import json

root = Path(__file__).resolve().parents[2]
model = YOLO(str(root / 'model' / 'best.pt'))
model.export(format='onnx', imgsz=224, dynamic=False, simplify=False, opset=17)
(root / 'model' / 'best_classes.json').write_text(json.dumps(model.names, ensure_ascii=False, indent=2), encoding='utf-8')
