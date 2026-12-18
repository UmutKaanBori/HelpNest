# Sentetik sipariş verisi: veri kartı

> **Bu veri SENTETİKTİR.** `generate_orders.py` ile üretilir; gerçek müşteri ya da mağaza verisi değildir. Aşağıdaki desenler üreteçte **bilerek** konuldu. Bir modelin bu desenleri bulması başarı sayılmaz, beklenen sonuçtur. Gerçek değer pilot mağazada ölçülecek.

Kullananlar: Prompt 06 (birlikte alınanlar), Prompt 04 (`ml/fraud/rate_eval.py` kendi küçük üretecini kullandı; bu üreteçteki iade profilleri aynı mantıkta), Prompt 07 (talep tahmini, aynı üreteç).

## Üretim
- Komut: `python ml/data/generate_orders.py [--seed 7] [--start 2025-01-01] [--months 12] [--customers 900]`. Aynı tohum, aynı veri (SHA-256 aynı; iki çalıştırmada doğrulandı).
- Katalog: `ml/data/catalog.csv`, 46 ürün (meyve, sebze, yeşillik, kuru gıda; görsel modelin 12 sınıfı dahil). `adapters/woocommerce-plugin/sample-products.csv` bu kataloğun WooCommerce içe aktarma biçimidir (`--sample-products`).
- Varsayılan çıktı (tohum 7): 7.074 sipariş, 30.179 kalem, 316 iade, 900 müşteri, 8 kampanya günü. `ml/data/out/` git'e girmez.
- Müşteri kimliği 16 karakterlik özettir; ad, adres, e-posta yoktur.

## Bilerek konulan desenler
| Desen | Nasıl konuldu |
|---|---|
| Sepet türleri | Salata, kahvaltılık, meyve, çorbalık, haftalık ev alışverişi. Her tür için ürün olasılıkları (örnek: salata sepetinde domates .90, salatalık .85, marul .50). Birlikte alınanlar modelinin bulduğu birliktelikler (domates + salatalık, mercimek + soğan + havuç) buradan gelir. |
| Müşteri profilleri | %35 haftalık düzenli (yaklaşık 7 günde bir), %45 ara sıra (yaklaşık 30 gün), %20 tek seferlik. Her müşterinin sepet türü tercihi vardır. |
| Haftanın günü | Pazartesi–pazar çarpanları .85, .85, .90, 1.00, 1.35, 1.45, .60. Cuma ve cumartesi yüksek. |
| Mevsimsellik | Her ürünün sezon ayları vardır; mevsim dışı ürün sepete girmez (çilek nisan–temmuz, portakal kasım–nisan, karpuz haziran–ağustos). |
| Resmî tatil ve bayram | 2025 ve 2026 resmî tatilleri ile iki bayram. Tatil günü çarpanı .45, tatilden 1–2 gün önce 1.6. |
| Kampanya günleri | Yılda yaklaşık 8 rastgele gün; sipariş olasılığı 1.8 kat, fiyat %10 düşük. |
| İade ve kötüye kullanım | %3 müşteri "kötüye kullanan": iade olasılığı Beta(6,9) (~%40), diğerlerinde Beta(1,24) (~%4). Kötüye kullananlar iadelerinin yarısında önceki bir fotoğraf grubunu yeniden kullanır; yarısı teslimden 2–25 dakika sonra talep açar. |

## Sınırlar
- Gerçek sepetlerdeki çeşitlilik ve düzensizlik yoktur; birliktelikler olduğundan temizdir. Bu yüzden Hit@3 gibi değerler gerçek mağazada daha düşük çıkacaktır.
- Fiyatlar sabittir (kampanya günü dışında). Stok tükenmesi modellenmedi.
- Gerçek WooCommerce'e aktarım: `tools/wp-dev/wp-kur.php import-orders <json>`. Her siparişe `_helpnest_synthetic=1` meta etiketi ve ham sipariş numarası (`_helpnest_synthetic_ref`) yazılır. Aktarım tekrar çalıştırılabilir (aynı sipariş ikinci kez eklenmez). Aktarılan siparişler misafir siparişidir ve kişisel bilgi içermez.
