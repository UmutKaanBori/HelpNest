# Model kartı: görsel iade sınıflandırıcısı (vision-produce 1.0.0)

## Amaç
İade fotoğrafındaki ürünü ve çürük olup olmadığını tahmin etmek. **Para kuralı modelden bağımsızdır.** Otomatik onay için iadenin açık olması, sürenin dolmamış olması, ödemenin yapılmış olması, tahminin "çürük + sipariş edilen ürün" olması ve kalibre güvenin mağaza eşiğini geçmesi gerekir (`StoreApi /iade`). Bunlardan biri sağlanmazsa iade temsilciye gider.

## Yapı ve hat
| Parça | Durum |
| --- | --- |
| Model | Ultralytics YOLO sınıflandırma, ONNX, 224×224, 24 sınıf, 6,3 MB |
| Kayıt defteri | `model/registry.json` "vision-produce": SHA-256, sınıflar, sıcaklık. Özet uyuşmazsa model yüklenmez, iade temsilciye gider (test var). Yüz modelleri de kayıtlı. |
| Kalibrasyon | C# `softmax(log p / T)` uygular. **T = 1,0 (kalibrasyonsuz)**, çünkü doğrulama kümesi yok. `ml/vision/evaluate.py --write-registry` T'yi seçip yazar. |
| Kapsam dışı | Fotoğraf kalitesi (parlaklık < 55 veya > 225, kontrast < 18, Laplace varyansı < 40, kısa kenar < 160 px) veya en yüksek olasılık < 0,50 veya normalize entropi > 0,70 → güven 0. Otomatik karar verilmez, iade temsilciye gider, müşteriye "fotoğrafı daha net çekin" denir. |
| Mağaza eşiği önerisi | `GET /api/ml/vision/threshold-suggestion?costRatio=5`: temsilci onay/ret kararlarından en düşük maliyetli eşik. 30 karardan azsa öneri gösterilmez. Öneri **uygulanmaz**; sahip onaylar. |
| Gölge mod | Kayıtta `shadow` durumundaki aday her analizde arka planda tahmin yapar (`vision_shadow_predictions`); kararı etkilemez. `GET /api/ml/vision/shadow` uyum ve temsilci kararına göre doğruluğu verir. `POST /api/ml/vision/promote` adayı etkinleştirir; önceki model `retired` olur. |
| Aktif öğrenme | Eşiğe ±0,10 yakın veya kapsam dışı fotoğraflar `vision_label_queue`'ya düşer; `export_labels.py` yeniden eğitim verisine çevirir. |

## Metrikler
| Ölçüt | Değer |
| --- | --- |
| Doğruluk, sınıf bazında kesinlik/duyarlılık | **Ölçülmedi**: bağımsız test kümesi yok |
| Çürük için hatalı onay / hatalı ret oranı | **Ölçülmedi** |
| ECE önce / sonra | **Ölçülmedi**; T = 1 |
| Kapsam dışı yanlış kabul | Bağımsız 50 alakasız fotoğrafla **ölçülmedi**. Sentetik testte düz gri, çok karanlık ve rastgele gürültü fotoğrafları kapsam dışı sayıldı (`tests/VisionTests.cs`). |

Bu metriklerin hepsi `python ml/vision/evaluate.py --data <klasör> --write-registry` ile tek komutta üretilir. Güvenilirlik diyagramı `docs/img/vision-reliability.png` olarak çıkar.

## Sınırlar
- Eğitim verisinin kaynağı ve lisansı bilinmiyor (`DATA_CARD.md`); ticari kullanım için önce bu netleşmeli.
- Kapsam dışı eşikleri (0,50 / 0,70) gerçek veriyle seçilmedi; ilk bağımsız değerlendirmede güncellenmeli.
- Eğitim dosyası `model/best.pt` Git'te izleniyor. `.gitignore` bundan sonraki `.pt` dosyalarını dışarıda tutar. Mevcut dosyanın Git LFS'e mi taşınacağı yoksa sürüm (release) dosyası mı olacağı kullanıcı kararı; geçmiş yeniden yazılmadı.
