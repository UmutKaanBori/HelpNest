# Veri kartı: görsel iade modeli (vision-produce 1.0.0, `model/best.onnx`)

| Alan | Bilinen |
| --- | --- |
| Eğitim verisinin kaynağı | **Bilinmiyor.** Depoda veri seti, indirme bağlantısı veya lisans yok. |
| Lisans | **Bilinmiyor.** |
| Eğitimi kim, nasıl yaptı | Kısmen biliniyor. `best.pt` ve `best.onnx` ilk kez 9–10 Aralık 2026'da `UmutKaanBori` hesabından eklendi (commit `17d9849`, `0f57eb6`). `export_model.py`: Ultralytics YOLO sınıflandırma modeli, 224×224, ONNX opset 17. `augment_train.py`: eğitim kümesine ±5° döndürme ve ±%5 parlaklık varyantı. Kullanılan YOLO sürümü, epoch sayısı ve doğrulama sonuçları kayıtlı değil. |
| Sınıflar | 24: 12 ürün × {taze, çürük} (`model/best_classes.json`): elma, muz, dolmalık biber, kudret narı, havuç, salatalık, mango, bamya, portakal, patates, çilek, domates |
| Bağımsız test kümesi | **Yok.** Model metrikleri ve kalibrasyon ölçülmedi. |
| Kişisel veri | Bilinmiyor (kaynak bilinmediği için). |

Sınıf adları ve 12 × 2 yapı, açık "fresh and rotten fruits/vegetables" veri setlerine benziyor. Ancak hangisi olduğu doğrulanmadığı için kaynak olarak yazılmadı.

## Kullanıcıdan beklenen bilgi
1. Veri setinin adı ve bağlantısı, lisansı, eğitimi kimin hangi ayarlarla yaptığı.
2. Bağımsız test için izinli fotoğraf klasörü (100–200 gerçek telefon fotoğrafı, farklı ışık; `ml/vision/evaluate.py` klasör yapısında). İsterseniz lisansı uygun bir açık veri seti seçilir; indirmeden önce dosya adı, kaynak ve boyut size sorulur.

## Üretimden gelen yeni veri (aktif öğrenme)
- `vision_label_queue` tablosu: güveni mağaza eşiğine ±0,10 yakın olan veya kapsam dışı işaretlenen iade fotoğrafları. Temsilci gerçek sınıfı etiketler (`POST /api/ml/vision/label-queue/{id}`).
- `ml/vision/export_labels.py` etiketli fotoğrafları yeniden eğitim klasörüne kopyalar.
- **KVKK:** Fotoğraflar müşteriden **iade amacıyla** alınır. Model eğitiminde kullanmak ayrı bir amaçtır; aydınlatma metni ve gerekirse açık rıza gerekir. Bu not Prompt 11'in KVKK belgelerine taşınacak. Rıza alınana kadar dışa aktarma betiği yalnızca rızası olan mağazada çalıştırılmalıdır.
