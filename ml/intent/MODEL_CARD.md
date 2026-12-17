# Model kartı: intent-lr 1.0.0 (Türkçe niyet sınıflandırıcısı)

## Amaç
Widget'a yazılan müşteri mesajını 19 niyetten birine ayırmak (`eval/README.md` listesi) ve kalibre güven vermek. Model **öneri** yapar: sipariş, iptal, iade, adres ve para kararları `ConversationAgent` + `CommerceTools` içindeki C# kurallarındadır ve her araç çağrısında yeniden doğrulanır.

## Yapı
- Ön işleme: Türkçe küçük harf, ASCII katlama, yalnızca `[a-z0-9]`, soru işareti için `qq` belirteci (`ml/intent/common.py` ↔ `HelpNest/IntentModel.cs`).
- Öznitelik: kelime sınırlı karakter 2–5 gram (11.437) + kelime 1–2 gram (3.498), sublinear TF-IDF, blok başına L2.
- Sınıflandırıcı: çok sınıflı lojistik regresyon (scikit-learn, `C=30`, `min_df=2`).
- Çıkarım: C# içinde, ağsız. Seçenek (b) seçildi: sözlük + ağırlıklar JSON'a yazılır, öznitelik çıkarımı C#'ta yeniden uygulanır. Gerekçe: projede zaten `PolicyMlEngine` aynı yaklaşımı kullanıyor; `skl2onnx` özel analizör (Türkçe katlama) fonksiyonlarını dışa aktaramıyor; JSON çıktısı okunabilir ve özet ile doğrulanabilir.
- Dosya: `model/intent/intent-lr-v1.json` (3,7 MB), `model/registry.json` kaydı (SHA-256). Özet uyuşmazsa model yüklenmez ve sistem eski kural akışına düşer.

## Veri
`DATA_CARD.md`. Özet: 5.350 eğitim örneği (şablon + NestLM senaryoları + eval **dev** bölümü + Türkçe artırma), niyet başına en az 200. Değerlendirme **test** bölümü ve ona Levenshtein ≤ 1–2 yakın her metin eğitimden çıkarılır (`eval/check_leakage.py`: kesişim 0).

## Hiperparametre, kalibrasyon ve eşik seçimi
Dev mesajları eğitimde de olduğu için **çapraz uydurma** kullanıldı: dev 5 kata bölündü; her katın mesajları ve o mesajlara yakın tüm eğitim satırları (artırılmış ve sarmalanmış kopyalar dahil) dışarıda bırakılarak eğitildi, o kat tahmin edildi. Aşağıdaki dev sayıları bu katdışı (out-of-fold) tahminlerdir.

| Ölçüt | Değer |
| --- | --- |
| Izgara | C ∈ {3, 10, 30} × min_df ∈ {1, 2}; seçilen C=30, min_df=2 (katdışı dev makro F1 0,913) |
| Dev doğruluk / makro F1 (katdışı) | 0,961 / 0,913 |
| Sıcaklık ölçekleme | T = 0,78 |
| ECE (10 kutu, dev) | 0,048 → 0,035 |
| Eşikler (maliyet duyarlı, dev) | işlem niyeti için güven ≥ 0,90, bilgi niyeti için ≥ 0,60; altında netleştirme sorusu; 0,05 altında devretme |
| Maliyetler | yanlış işlem 20, yanlış cevap 4, gereksiz devretme 2,5, netleştirme 1 (seçenek dışıysa 2) |

Artırmanın etkisi (aynı ayar, katdışı dev): artırmalı makro F1 0,913, artırmasız 0,935; yazım hatalı dev örneklerinde ikisi de 1,00. **Artırma bu dev kümesinde makro F1'i yükseltmedi.** Artırma, test bölümündeki yazım hatalı ve aksansız mesajlara karşı tutuldu; ama bunun faydası ölçülmüş bir iddia değildir. Sonraki sürümde artırma oranı düşürülerek yeniden denenmeli.

## Test sonuçları (`eval/results/2026-12-17-a45c76c-lr-test.json`, LLM kapalı, uçtan uca widget)
| Ölçüt | Baseline (kurallar) | intent-lr |
| --- | --- | --- |
| Niyet doğruluğu | %67,7 | %90,8 |
| Niyet makro F1 | 0,660 | 0,887 |
| Rota doğruluğu | %82,7 | %89,6 |
| Yanlış işlem başlatma | 7 tur | 2 tur |
| Injection örneğinde işlem | 2 | 0 |
| Gereksiz temsilci aktarımı | %11,7 | %2,0 |
| Kaçırılmış aktarım | %14,5 | %21,8 |
| Yazım hatalı (`typo`, n=15) / ekli (`suffix`, n=22) niyet doğruluğu | %20,0 / %59,1 | %80,0 / %100 |
| p95 sohbet yanıtı | 15,9 ms | 22,8 ms |
| p95 niyet çıkarımı (C#, 600 çağrı) | — | < 1 ms (test: 0,16 ms) |

Karışıklık matrisi: `eval/results/latest.md`. Python ↔ C# eşitliği: 200 mesajda aynı sınıf, en büyük olasılık farkı 1,9e-15 (`tests/MlTests.cs`). scikit-learn ↔ dışa aktarılan JSON farkı 1,9e-08.

## Bilinen hatalar ve sınırlar
- Testte kalan 2 yanlış işlem başlatma: "hangi siparişler iptal edilebilir" iptal akışını açtı; "mağazayı satın almak istiyorum" sipariş akışını açıp ürün sordu. İkisinde de para hareketi yoktu (araçlar müşteri onayı ister); ama ölçüt gereği hata sayılır ve kabul kriteri karşılanmadı.
- Kaçırılmış aktarım arttı (%14,5 → %21,8): belgede olmayan politika sorularında (taksit, kargo firması, aynı gün teslimat) niyet doğru, ama politika araması ilgisiz bir cümleyi cevap sanıyor. Bu, niyet modelinin değil aramanın hatası; Prompt 04'ün cevaplanabilirlik modeli hedefler.
- Kapsam dışı "X kaç tl" (dolar, altın) bazen `product_price` sanılır; cevap "ürünü kataloğumuzda bulamadım" olur, uydurma fiyat verilmez.
- Tek alan (manav), sentetik ağırlıklı veri, tek etiketleyici. Gerçek müşteri dili farklı olabilir; `intent_feedback` verisi biriktikçe yeniden eğitilmeli.
- Test sonucu ilk alındıktan sonra iki değişiklik yapıldı ve bu açıkça not edilir: (1) dev/test ayrımındaki aksanlı/aksansız kopya sızıntısı düzeltildi ve baseline yeniden ölçüldü; (2) test sonucundaki yanlış işlem **sayısı** görüldükten sonra genel bir kural eklendi (soru biçimindeki mesaj açık işlem kalıbı yoksa işlem açmaz). Test örneklerine bakılmadı; kuralın dev'de etkisi nötr.

## Kullanım
```powershell
.venv\Scripts\python ml\intent\generate_data.py
.venv\Scripts\python ml\intent\train.py          # model/intent/intent-lr-v1.json + model/registry.json + metrics.json
dotnet run --project tests/Eval -- --engine lr     # uçtan uca ölçüm
```
`HELPNEST_INTENT_ENGINE=rules` ile eski kural akışı seçilebilir.
