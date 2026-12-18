# İade kötüye kullanımı tespiti: ölçüm raporu (eklenti seti Prompt 04)

> **Bütün sayılar SENTETİK veriyle ölçüldü.** Fotoğraflar `hash_eval.py` içindeki üreteçle çizildi; sipariş/iade geçmişi `rate_eval.py` üretecinden geliyor. Gerçek mağaza verisiyle ölçüm pilot sırasında, sahibin "yerindeydi / yersizdi" geri bildirimlerinden yapılacak.

Bu bir **uyarı sistemidir**. Uyarılar talebin durumunu değiştirmez, müşteriye gösterilmez, müşteri profili ya da kara liste oluşturulmaz. Kararı her zaman mağaza sahibi verir (KVKK m.11).

## 1. Fotoğraf tekrarı

### Veri
- Kaynak görüntüler: sentetik meyve/sebze fotoğrafları (aynı sınıftan birçok farklı örnek). Prompt 03'te gerçek iade fotoğrafı kümesi olmadığı için bu yol seçildi.
- Pozitif çiftler: her görüntünün dönüştürülmüş kopyaları. Dönüşümler: yeniden boyutlandırma, %5–20 kırpma, JPEG kalite 40–90, ±%20 parlaklık, yatay çevirme, "ekrandan telefonla çekilmiş" (bulanıklık + perspektif).
- Zor negatifler: aynı sınıftan farklı görüntüler (iki farklı çürük domates).
- Dev ve test bölümleri ayrı kaynak görüntülerden oluşur. Dev: 720 pozitif, 298 zor negatif, 6842 diğer negatif çift. Test: 720 / 284 / 6856.

### Yöntemler
| Yöntem | Açıklama |
|---|---|
| SHA-256 (taban) | Dosya özeti; yalnızca bayt bayt aynı dosyayı yakalar |
| dHash | 9×8 gri küçültme, komşu karşılaştırması, 64 bit |
| pHash | 32×32 gri küçültme, 2B DCT, sol üst 8×8, ortanca eşiği, 64 bit |
| Embedding | Görüntü modelinin (`model/vision`) ara katmanı `/model.10/Flatten_output_0`, ONNX grafiğine ek çıktı olarak eklenip kosinüs benzerliği |

dHash ve pHash için ayna (yatay çevrilmiş) görüntünün özeti de hesaplanır; uzaklık ikisinin küçüğüdür. C# (`HelpNest/PhotoHash.cs`) ve Python (`ml/fraud/hashes.py`) aynı tanımı kullanır. Eşitlik `parity.json` ile test edilir (3/3 görüntüde dört özet bire bir aynı).

### Eşik seçimi
Eşik dev bölümünde, **yanlış alarm oranı ≤ %1** koşuluyla en yüksek duyarlılığı veren değer olarak seçildi. Sonuçlar test bölümündedir.

| Yöntem | Seçilen eşik | Dev PR-AUC | Test PR-AUC | Test duyarlılık | Test kesinlik | Test yanlış alarm | Zor negatifte yanlış alarm |
|---|---|---|---|---|---|---|---|
| SHA-256 | birebir | 0,093 | 0,094 | 0,003 | 1,00 | 0 | 0 |
| dHash | Hamming ≤ 17 | 0,873 | 0,891 | 0,786 | 0,937 | 0,53% | 0,35% |
| **pHash (seçilen)** | **Hamming ≤ 12** | 0,887 | **0,898** | **0,806** | 0,898 | 0,92% | 1,76% |
| Embedding | kosinüs ≥ 0,929 | 0,880 | 0,878 | 0,832 | 0,863 | 1,33% | **14,1%** |

Dönüşüm türüne göre test duyarlılığı:

| Dönüşüm | SHA-256 | dHash | pHash | Embedding |
|---|---|---|---|---|
| yeniden boyut | 0 | 1,00 | 1,00 | 1,00 |
| JPEG | 0 | 1,00 | 1,00 | 0,99 |
| parlaklık | 0,02 | 0,99 | 1,00 | 0,98 |
| ayna | 0 | 1,00 | 1,00 | 1,00 |
| kırpma | 0 | 0,34 | **0,38** | 0,99 |
| ekran fotoğrafı | 0 | 0,38 | **0,45** | 0,03 |

PR eğrisi: `docs/img/fraud-pr.png`.

### Karar
- **pHash, Hamming ≤ 12** kullanılıyor. Test PR-AUC'si en yüksek olan yöntem bu ve hedeflenen yanlış alarm oranını tutuyor.
- SHA-256 beklendiği gibi yeniden sıkıştırmada başarısız (duyarlılık %0,3).
- Embedding kırpmayı çok iyi yakalıyor, ama zor negatiflerde yanlış alarm %14. Yani iki farklı çürük domatesi sık sık "aynı fotoğraf" sayıyor. Bu yüzden seçilmedi. Bu sınırda, iki farklı müşteriyi haksız yere işaretlemek kaçırılan bir tekrardan daha zararlı.
- **Bilinen zayıflık:** pHash kırpılmış (0,38) ve ekrandan çekilmiş (0,45) kopyaların yarısından fazlasını kaçırıyor. Yerel WordPress uçtan uca testinde de %4 kırpılmış sentetik fotoğraf eşleşmedi (Hamming 18). Gerçek fotoğraflarla tekrar ölçülmeli. "pHash yakaladıysa uyar, kaçırdıysa embedding'e de zor negatif süzgecinden sonra bak" gibi bir birleşim, gerçek veri gelene kadar ertelendi.

### Arama süresi
Mağaza başına doğrusal tarama yapılıyor. 5000 kayıtlı özette (ayna dahil) bir sorgu C#'ta yaklaşık 0,05 ms sürüyor (entegrasyon testi ölçüyor), Python'da 1,16 ms. BK-tree gerekmedi.

### Kapsam kuralları
- Yalnızca aynı mağazanın geçmiş iade fotoğrafları taranır.
- Aynı talepteki fotoğraflar ve aynı müşterinin aynı siparişi sayılmaz. Aynı müşterinin farklı siparişi sayılır.
- **Mağazalar arası karşılaştırma kapalıdır (beklemede).** Açmak KVKK değerlendirmesi ve kullanıcı kararı gerektirir: `docs/kvkk/veri-envanteri.md`.
- Özetler, fotoğraflarla birlikte saklama süresi dolunca silinir.

## 2. Olağandışı iade oranı

### Üreteç (sentetik)
`rate_eval.py`: mağaza başına 1500 müşteri; dev ve test için 10'ar mağaza. Sipariş sayısı 1 + NegBin(1,2; 0,35). Bu yüzden müşterilerin çoğunun az siparişi var. Dürüst müşterinin iade olasılığı Beta(1,24) (ortalama ~%4). %3 oranında "kötüye kullanan" profil enjekte edildi: iade olasılığı Beta(6,9) (~%40). Prompt 06 bu üreteci genişletecek.

### Yöntemler
- **Taban:** ham oran > X. X, dev bölümünde aynı yanlış alarm koşuluyla seçildi; en iyi değer 0,75.
- **Ampirik Bayes (seçilen):** önsel Beta(m·k, (1−m)·k). Burada m mağazanın iade oranı, k = 5. Sonsal Beta(m·k + r, (1−m)·k + n − r). Sonsalın %5 alt sınırı 1,5 × m'den büyükse ve en az bir iade varsa sinyal üretilir. Parametreler (k, c) dev bölümünde, **az siparişli dürüst müşterilerde yanlış alarm ≤ %1** koşuluyla en yüksek duyarlılığa göre seçildi. C#'taki Beta dağılım tersi scipy başvuru değerleriyle karşılaştırıldı (en büyük fark 2e-13).

### Test sonuçları
| Yöntem | İşaretlenen | Kesinlik | Duyarlılık | Dürüst müşteride yanlış alarm | **Az siparişli dürüst müşteride yanlış alarm** | precision@k |
|---|---|---|---|---|---|---|
| Ham oran > %75 | 287 | 0,317 | 0,199 | 1,35% | **2,02%** | 0,345 |
| Ham oran > %99 (EB'nin duyarlılığında) | 280 | 0,300 | 0,183 | 1,35% | 2,02% | — |
| **Ampirik Bayes** | 114 | **0,702** | 0,175 | 0,23% | **0,13%** | **0,393** |

Ampirik Bayes, benzer duyarlılıkta kesinliği iki katından fazla artırıyor. Az siparişli dürüst müşterilerdeki yanlış alarmı da ~15 kat azaltıyor: "1 siparişte 1 iade" artık %100 görünmüyor. Duyarlılığın düşük olması (0,175) bilinçli bir sonuç. Az siparişli kötüye kullanan, az siparişli dürüst müşteriden istatistiksel olarak ayrılamıyor. Bu durumda fotoğraf tekrarı sinyali ayrıca devreye giriyor.

### Ek gerekçeler (her biri ayrı satır)
- Son 7 günde 3 ya da daha fazla talep.
- Kalem tutarı mağazanın iade ortanca tutarının 3 katından fazla (en az 10 geçmiş talep varsa).
- Sipariş "tamamlandı" olduktan sonraki 30 dakika içinde açılan talep.

Bu üç kural eşik kuralıdır, ayrıca ölçülmedi. Gerçek kesinlikleri pilotta sahibin geri bildiriminden okunacak (`alertPrecision`, İade talepleri ekranı).

## Dosyalar
- `hashes.py`, `hash_eval.py` → `hash_results.json`, `parity.json`, `parity/*.png`, `docs/img/fraud-pr.png`
- `rate_eval.py` → `rate_results.json`
- C#: `HelpNest/PhotoHash.cs`, `HelpNest/WooReturnAlerts.cs`; testler `tests/WooReturnAlertsTests.cs`, `tests/wp-e2e/uyari.py`

Yeniden üretmek için: `.venv\Scripts\python.exe ml\fraud\hash_eval.py` ve `.venv\Scripts\python.exe ml\fraud\rate_eval.py`.
