# Birlikte alınanlar: ölçüm raporu (eklenti seti Prompt 06)

> **Bütün sayılar SENTETİK veriyle ölçüldü** (`ml/data/DATA_CARD.md`). Birliktelikler üreteçte bilerek konuldu; modelin bunları bulması başarı değil, beklenen sonuçtur. Gerçek değer pilotta ölçülecek.

## Yöntem
- Birliktelik kuralları: destek (birlikte görülme sayısı), güven ve lift. Lift > 1 ve en az `min_count` kez birlikte görülen çiftler tabloya girer.
- Ek olarak ürün–ürün kosinüs benzerliği (öğe tabanlı işbirlikçi süzme).
- Eğitim Python'dadır (`ml/recommend/train.py`). Çıktı JSON kural tablosudur (`model/recommend/rules.json`: ürün → öneriler ve skorlar). C# yalnızca tabloyu okur. Model `model/registry.json` içinde `recommend-assoc` adıyla, SHA-256 özetiyle kayıtlıdır.
- **Soğuk başlangıç:** tabloda karşılığı olmayan ürün için önce kategori içi popülerlik, sonra genel popülerlik.
- Büyük dil modeli kullanılmaz. Gerekçe: hızlı, ucuz, ölçülebilir ve uydurmaz; öneri her zaman kataloğun gerçek bir ürünüdür ve fiyatı canlı okunur.

## Bölme ve ölçüm
- **Zamana göre bölme:** ilk 10 ay eğitim (5.119 sepet), son 2 ay test (1.955 sepet). Eğitimin son ayı dev (937 sepet). Rastgele bölme yapılmadı.
- **Biri dışarıda:** test sepetinden bir ürün gizlenir, kalanlardan ilk 3 öneri alınır. İki ve daha çok ürünlü 1.885 test sepeti.
- Metrikler: Hit@3, MRR@10 ve katalog kapsama oranı (öneride görülen farklı ürün / katalog).
- Yöntem ve `min_count` dev'de seçildi (14 ayarlı tarama, `dev_grid`): kurallar, `min_count = 20`, dev Hit@3 0,661.

| Yöntem (test, SENTETİK) | Hit@3 | MRR@10 | Kapsama |
|---|---|---|---|
| **Birliktelik kuralları (seçilen)** | **0,595** | **0,497** | 0,413 |
| Öğe tabanlı kosinüs | 0,555 | 0,457 | 0,565 |
| Taban: en popüler ürünler | 0,383 | 0,333 | 0,239 |
| Taban: aynı kategoriden rastgele | 0,111 | 0,109 | 1,000 |

Popülerlik tabanına göre Hit@3 +0,21 puan. Bu fark üreteçte konulan sepet yapısından geliyor. Kosinüs yöntemi kapsamayı artırıyor (daha az sık görülen ürünleri de öneriyor) ama Hit@3'te geride.

## Yeniden eğitim ve gölge mod
- WooCommerce'ten son 36 ayın siparişleri çekilir: yalnızca sipariş tarihi ve ürün kimlikleri. Müşteri adı, adresi ve e-postası hiç alınmaz.
- Panelde (İçgörüler) "Siparişlerle yeniden eğit" düğmesi vardır. Ayrıca her 6 saatte bir bakan ve son 7 günde eğitilmemiş WooCommerce mağazalarını eğiten zamanlanmış görev çalışır (`HELPNEST_REC_WEEKLY=off` ile kapanır).
- **Gölge mod:** aday model, etkin modelle aynı test bölümünde karşılaştırılır. Etkinleşme koşulları:
  - değerlendirme için en az 30 sepet gerekir (dev ve test); daha azıyla model etkinleşmez;
  - etkin model varsa adayın Hit@3'ü ondan düşük olmamalı; yoksa popülerlik tabanını geçmeli.
- Bu koşul gerçek bir hatadan çıktı: yerel WordPress'e aktarılan sentetik siparişlerle yeniden eğitimde test kümesinde yalnızca 1 sepet kalmıştı ve "0,0 ≥ 0,0" diyerek model etkinleşiyordu. Düzeltildi; aynı durumda artık `shadow_rejected` yazılır (uçtan uca testte görüldü).

## Sınırlar
- Veri sentetik: gerçek mağazalarda sepetler daha çeşitli, birliktelikler zayıf olacaktır.
- 46 ürünlü küçük katalog; kapsama oranı bu yüzden anlamlı bir hedef değil.
- Öneri başka bir metrikle (kabul oranı, sepet tutarı) ancak pilotta ölçülebilir. Deney altyapısı (bekletme grubu) kuruldu ve test edildi, gerçek sonuç yok.
