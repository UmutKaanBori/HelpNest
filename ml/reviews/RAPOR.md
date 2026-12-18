# Ürün yorumu analizi: ölçüm raporu (eklenti seti Prompt 07)

> **Veri SENTETİKTİR.** Türkçe manav yorumu için hazır etiketli veri yok. Prompt, lisansı uygun açık bir veri seti kullanılıp kullanılmayacağını **kullanıcıya sormayı** istiyor (ad, lisans, boyut sorulmadan indirme yapılmaz). Gece yönergesi gereği soru sorulmadı; bu karar **BEKLEMEDE**. Bu rapor, prompttaki ikinci seçenekle (yazılıp etiketlenen sentetik yorumlar) hazırlandı.

## Veri (`make_data.py`)
- 800 sentetik yorum: eğitim 480, dev 160, test 160. Etiket: duygu (olumlu/olumsuz/nötr) ve konu (çoklu; tazelik/olgunluk, ezik/hasar, lezzet, miktar/gramaj, paketleme, kargo/teslimat, fiyat).
- Yorumlar 1–3 cümlelik elle yazılmış kalıplardan (konu × olumlu/olumsuz/nötr) birleştirilir; duygu etiketi cümle kutuplarından kuralla türetilir (olumlu − olumsuz > 0 → olumlu, < 0 → olumsuz, eşitse nötr/karışık). Gürültü: ASCII'ye çevirme, harf düşürme, büyük harfsiz yazım.
- **Test yorumlarının yarısı yalnızca test'te kullanılan, eğitimde hiç görülmeyen cümle kalıpları içerir.** Yine de kalıplar elle yazıldığı için gerçek yorumlardan çok daha temizdir; bu veriyle başarı kısmen beklenen sonuçtur.
- Cohen kappa: ölçülemedi. Bağımsız etiketleyici yok (50 yorumu ekipten birinin etiketlemesi **beklemede**). Etiketler kuralla türetildiği için etiketleyici hatası yok ama gerçek yorumdaki belirsizlik de yok.
- Yorumcu adı alınmaz; çalışma zamanında yorum metni `PiiMasker` ile maskelenir.

## Modeller
1. **Sözlük tabanı:** olumsuz/olumlu kelime listesi + konu anahtar kelimeleri (eğitim verisinden öğrenilmez).
2. **TF-IDF + LR:** 5 harf kökü, kelime 1–2 gram, sublinear tf; C ve konu eşikleri dev'de seçildi. C# çalışma zamanı Python ile aynı özniteliği hesaplıyor (15 metinde olasılıklar aynı).
3. **e5 embedding + LR.**
Seçim **dev** sonucuna göre (duygu makro F1 ve konu mikro F1 ortalaması): TF-IDF + LR (0,858 > 0,773). Model `model/registry.json` içinde `review-model` olarak kayıtlı.

## Sonuçlar (test, SENTETİK)
| Model | Duygu makro F1 | Duygu doğruluk | Konu mikro F1 | Konu makro F1 |
|---|---|---|---|---|
| Sözlük tabanı | 0,558 | — | 0,714 | 0,721 |
| **TF-IDF + LR (seçilen)** | **0,620** | — | **0,832** | **0,832** |
| e5 + LR | 0,613 | — | 0,770 | 0,776 |

(Doğruluk değerleri `results.json` içinde.) Dev'de TF-IDF + LR konu mikro F1 0,994, test'te 0,832: fark eğitimde görülmeyen kalıplardan geliyor, yani dev sonucu gerçek başarıyı abartıyor.

Konu bazında test F1 (TF-IDF + LR / sözlük): tazelik 0,84 / 0,73; ezik-hasar 0,80 / 0,76; lezzet 0,90 / 0,69; miktar 0,81 / 0,67; paketleme 0,83 / 0,85; kargo 0,82 / 0,54; fiyat 0,83 / 0,81.

- **Duygu zayıf:** makro F1 yalnızca 0,62 (sözlük 0,56). En büyük zorluk "nötr/karışık" sınıfı (olumlu ve olumsuz cümleler birlikte). İyileştirmek için daha çok veri ya da gerçek yorumla yeniden etiketleme gerekir; mevcut veriyle bu ölçüm, duygu sonuçlarına ekranda güvenilmemesi gerektiğini gösteriyor. Bu yüzden ekran, duygudan çok **olumsuz yorum sayısı ve konu** üzerinden özet verir ve örnek yorumları açılır şekilde gösterir (sahip kendisi okuyabilir).
- Model önerisi yalnızca bilgidir; hiçbir işlem tetiklemez.

## Ekran ve iade ile birleşim
- "Muz: son 30 günde 15 yorum, 11'i olumsuz. En sık olumsuz konu: tazelik/olgunluk (8)."
- Aynı üründe olumsuz yorumlar ve çürük/ezik iade talepleri (Prompt 03) birlikte artıyorsa cümle "iki sinyal birlikte daha güçlü" ekini alır ve listenin başına çıkar. Koşul: ezik/tazelik konusunda en az 2 olumsuz yorum, son 30 günde en az 2 çürük/ezik iadesi ve her ikisinin önceki 30 güne göre artması.
- Son 30 günde 10'dan az yorum varsa bölüm "veri yetersiz" der.

## Sınırlar ve bekleyenler
- Gerçek yorum veri seti kararı (ad, lisans, boyut): **beklemede**.
- Bağımsız etiketleyici ve Cohen kappa: **beklemede**.
- Gerçek yorumlarla ölçüm yapılana kadar duygu çıktısı yalnızca örneklerle birlikte okunmalı.
