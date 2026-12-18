# Talep tahmini: ölçüm raporu (eklenti seti Prompt 07)

> **Bütün sayılar SENTETİK veriyle ölçüldü** (`ml/data/DATA_CARD.md`, tohum 7). Haftanın günü, tatil ve kampanya etkisi üreteçte bilerek konuldu; modelin bunları bulması kısmen beklenen sonuçtur. Gerçek değer pilot mağazada ölçülecek.

## Hedef ve veri
- Hedef: ürün başına günlük satış miktarı (kg ya da adet), ufuk 1–7 gün. 46 ürün, 365 gün.
- Öznitelikler (çıkış anında bilinenlerle): ufuk, haftanın günü, ay, resmî tatil, tatil öncesi, kampanya, son gün, 7 ve 28 günlük hareketli ortalama, aynı günün geçen haftadaki ve ondan önceki değeri, aynı günün son 4 haftalık ortalaması. Gelecek değer kullanılmaz. Tatil takvimi dosyadan gelir (`model/forecast/meta.json`, 2025–2026).
- Taban yöntemler: **mevsimsel naif** (geçen haftanın aynı günü) ve **4 haftalık aynı gün ortalaması**.
- Modeller: Poisson GLM; gradyan artırma (`HistGradientBoostingRegressor`, Poisson kaybı), ONNX'e aktarıldı ve C#'ta çalışıyor (`Forecaster`).
- Belirsizlik: ortalama tahmin μ'den negatif binom (Var = μ + αμ²). α, dev'de üç hacim grubuna göre (μ < 0,5; 0,5–2; ≥ 2) kestirildi. Ekranda P10–P90 aralığı ve en olası değer gösterilir.
- İlk denemede gradyan artırmanın doğrudan nicel (quantile) tahmini kullanıldı; P10–P90 test kapsaması yalnızca %50 çıktı (dev'de seçilen aralık çarpanı test'e taşınmadı). Bu yüzden aralık negatif binomdan türetildi.

## Ölçüm yöntemi
- **Kayan başlangıçlı geri test:** son 12 hafta, her hafta başında yalnızca o güne kadarki veriyle yeniden eğitim (12 eğitim). Her çıkış anı için 7 günlük ufuk.
- En eski 4 hafta **dev** (α, ürün başına model/taban seçimi), son 8 hafta **test**. Test'te 46 ürün × 56 gün = 2.576 tahmin.
- Metrikler: WAPE, MASE (mevsimsel naife göre: model MAE / naif MAE), aralık kapsama oranı.

## Sonuçlar (test, SENTETİK)
| Yöntem | WAPE | MASE (naife göre) | P10–P90 kapsama |
|---|---|---|---|
| Mevsimsel naif (taban) | 0,536 | 1,000 | — |
| 4 hafta aynı gün ort. (taban) | 0,442 | 0,825 | — |
| Poisson GLM | 0,440 | 0,820 | 0,873 |
| **Gradyan artırma (ONNX)** | **0,420** | **0,783** | 0,869 |
| **Ürün başına seçim** | 0,424 | 0,791 | 0,839 (model seçilenlerde) |

- Aralık kapsaması hedeflenen %80'in biraz üstünde (%87). Sayım verisi ayrık olduğu için nicel sınırlar tam %80'i tutturamıyor; aralıklar hafif geniş (ortalama genişlik 6,1 birim).
- Ufuğa göre WAPE (gradyan artırma): 1. gün 0,386; 2. gün 0,339; 3. gün 0,356; 4. gün 0,608; 5. gün 0,469; 6. gün 0,509; 7. gün 0,421. Hata ufuğa göre dalgalanıyor (4. gün en yüksek); nedeni ayrıca incelenmedi.

### Az satılan ürünlerde
Test'te toplam satışı en düşük üçte bir (16 ürün, günlük ortalama 0,51 birim) ayrıca ölçüldü:

| Yöntem | WAPE | MASE |
|---|---|---|
| Mevsimsel naif | 1,049 | 1,000 |
| 4 hafta ort. | 1,088 | 1,037 |
| Poisson GLM | 1,372 | 1,309 |
| Gradyan artırma | 1,250 | 1,192 |
| **Ürün başına seçim** | **1,004** | **0,957** |

Az satılan üründe model tabandan **kötü** (WAPE 1,25'e karşı 1,05). Bu durumda taban kullanılır: seçim kuralı dev'de günlük ortalaması 2'nin altındaki ürünlerde modelin WAPE'si en iyi tabandan en az %5 iyi değilse tabana döner. Çok satılan 30 üründe model tabandan iyi: gradyan artırma 0,389, taban 0,419; seçimle 0,403.

### Seçim ve model kararı
- 46 üründen 29'u modelle, 12'si mevsimsel naifle, 5'i 4 haftalık ortalamayla tahmin ediliyor.
- Ürün başına seçim, toplamda gradyan artırmanın tek başına sonucundan biraz kötü (0,424 > 0,420). Karşılığında az satılan ürünlerde model hatası 1,25'ten 1,00'a iniyor. Bu bilinçli bir takas: fire tarafında az satılan üründe kötü bir model tahmini, çok satılanda küçük bir kayıptan daha pahalı.
- Dev ile test arasında bir fark olduğu için (yalnızca 4 haftalık dev) seçim gürültülüdür; "dev'de tabandan iyiyse modeli seç" kuralı ilk denemede toplamı bozdu (WAPE 0,438) ve yalnızca az satılan ürünlerle sınırlandırıldı.

## Çalışma zamanı ve kurallar
- C# öznitelikleri Python ile aynı tanımla hesaplıyor; 21 satırda öznitelik, ONNX ortalaması ve negatif binom aralığı Python ile bire bir aynı (`tests/InsightsTests.cs`).
- En az 8 haftalık (56 gün) satış geçmişi yoksa tahmin gösterilmez, nedeni yazılır. Eğitimde görülmeyen ürün: yeterli hacim varsa model, yoksa 4 haftalık ortalama.
- **Stok fazlası uyarısı:** stok, önümüzdeki 3 günün tahmini talebinin P90'ını aşarsa gösterilir ("… stoğu (60 kg) önümüzdeki 3 günün tahmini talebinin (50–87 kg) üstünde …"). Karar sahibindedir; HelpNest fiyat, stok ya da kampanyayı değiştirmez (uçtan uca testte HelpNest'in WooCommerce'e yaptığı bütün çağrılar salt okunur).
- Günlerin toplamı için (3 gün, 7 gün) aralık, günlük varyansların toplanıp normal yaklaşımla hesaplanır; günler bağımsız varsayılır (özellikle haftalık toplamda aralık gerçekte biraz daha geniş olabilir).
- Model `model/registry.json` içinde `forecast-hgb` olarak, ONNX dosyasının SHA-256 özetiyle kayıtlıdır.

## Sınırlar
- Veri sentetik; gerçek talep promosyon, hava, stok tükenmesi gibi etkenlerle çok daha oynaktır.
- Stok tükenmesi (satış = talep değil) modellenmedi.
- Yeniden eğitim düğmesi yalnızca öneri modeli için var; talep modelinin mağaza verisiyle yeniden eğitimi pilotta eklenecek (şimdilik model genel ve ürünler SKU ile eşleşiyor).
