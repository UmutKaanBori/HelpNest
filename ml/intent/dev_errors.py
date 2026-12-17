"""Hata analizi yalnızca eval dev bölümüyle: yanlış sınıflanan mesajlar ve karışan niyet çiftleri."""
import json
import sys
from collections import Counter

sys.path.insert(0, __file__.rsplit("\\", 1)[0].rsplit("/", 1)[0])
from common import load_eval  # noqa: E402
from train import export_predict  # noqa: E402
from train import MODEL_FILE  # noqa: E402

model = json.loads(MODEL_FILE.read_text(encoding="utf-8"))
rows = load_eval("dev")
probs = export_predict(model, [r["text"] for r in rows])
classes = model["classes"]
pairs = Counter()
for r, p in zip(rows, probs):
    top = classes[int(p.argmax())]
    if top != r["intent"]:
        pairs[(r["intent"], top)] += 1
        print(f"{r['intent']:>20} -> {top:<20} {p.max():.2f}  {r['text']}")
print()
for (a, b), n in pairs.most_common(15):
    print(f"{n:3d}  {a} -> {b}")
