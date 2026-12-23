# Modeller ve ölçümler

Küçük modeller Python ile eğitilir, `model/` klasörüne yazılır ve C# sunucusu tarafından çalıştırılır. Eğitim betikleri, veriler ve ölçüm sonuçları her modelin kendi klasöründedir. HelpNest'i kullanmak için bunları çalıştırmak gerekmez.

| Klasör | Ne yapar | Eğitim / ölçüm betiği | Sonuç |
| --- | --- | --- | --- |
| [`intent/`](intent/) | Mesajın niyetini seçer (TF-IDF + lojistik regresyon) | `train.py` | [Model kartı](intent/MODEL_CARD.md) |
| [`intent_transformer/`](intent_transformer/) | Karşılaştırma için e5 tabanlı niyet modeli | `train_frozen.py` | `metrics.json` |
| [`retrieval/`](retrieval/) | Politika araması (BM25 + e5) ve cevaplanabilirlik | `train_answerability.py` | [Model kartı](retrieval/MODEL_CARD.md) |
| [`vision/`](vision/) | Üründe bozulma tespiti (YOLO, ONNX) | `augment_train.py`, `export_model.py`, `evaluate.py` | [Model kartı](vision/MODEL_CARD.md) |
| [`nestlm/`](nestlm/) | Yerel dil modelinin ölçümü (eğitimi [`llm_training/`](../llm_training/README.md)) | `tests/Eval` | [Ölçüm](nestlm/rephrase-results.json) |
| [`forecast/`](forecast/) | Talep tahmini | `forecast.py` | [Ölçüm](forecast/results.json) |
| [`recommend/`](recommend/) | Birlikte alınan ürün önerisi | `train.py` | Panel → Modeller |
| [`fraud/`](fraud/) | Tekrar kullanılan iade fotoğrafı ve olağandışı iade oranı | `hash_eval.py`, `rate_eval.py` | [Ölçüm](fraud/hash_results.json) |
| [`product_search/`](product_search/) | Ürün araması | `tests/ProductEval.cs` | [Ölçüm](product_search/results.json) |
| [`site/`](site/) | Mağaza sayfalarından cevaplama | `tests/SiteEval.cs` | [Ölçüm](site/results.json) |
| [`reviews/`](reviews/) | Ürün yorumu analizi | `train.py` | [Ölçüm](reviews/results.json) |
| [`trends/`](trends/) | Soru eğilimleri | `eval.py`, `assign_eval.py` | [Ölçüm](trends/results.json) |
| [`experiments/`](experiments/) | Niyet yaklaşımlarının karşılaştırması | `compare.py`, `cascade_curve.py` | [Deney raporu](../docs/deney-raporu.md) |

**Sınırlar:** Verilerin çoğu sentetiktir. Görüntü modelinin bağımsız bir test kümesi yoktur. Yorumlarda duygu analizi zayıftır (makro F1 0,62).
