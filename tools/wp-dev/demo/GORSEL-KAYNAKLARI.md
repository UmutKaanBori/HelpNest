# Demo ürün görselleri: kaynak ve lisans

| Konu | Durum |
|---|---|
| Görsellerin kaynağı | Hepsi `tools/wp-dev/demo/gorsel_uret.py` ile bu depoda üretilen sade çizimlerdir (mağazadaki 10 ürün için 10 PNG, `tools/wp-dev/demo/gorseller/`). |
| Dış kaynak | Yok. İnternetten indirilmiş, stok site ya da yapay zekâ ile üretilmiş görsel kullanılmadı. |
| Lisans | Çizimler bu proje için üretildi; proje deposunun lisansıyla dağıtılır. Üçüncü taraf telif sorunu yoktur. |
| Yazı tipi | Görsellerde yazı yok. Pillow'un yerleşik yazı tipi (Aileron) Türkçe harfleri (Ç Ş Ğ ı İ) içermediği için ürün adı görsele yazılmadı. |
| Fotoğraf | Mağazadaki ürünlerin gerçek fotoğrafları `tools/wp-dev/demo/fotograflar` içinde; kaynak ve lisans: `tools/wp-dev/demo/fotograflar/KAYNAKLAR.md`. Bu çizimler yalnızca fotoğrafı olmayan ürünlerde kullanılır. |

## Beklemede
- Ekip kendi çektiği ya da açık lisanslı gerçek fotoğrafları kullanmak isterse görselin kaynağı ve lisansı bu tabloya eklenmeli. Lisansı belirsiz görsel eklenmez.
- Çizimler görsel modelin gerçek fotoğraf doğruluğunu göstermez. Fotoğraflı iade sunumunda modelin sonucu "öneri" olarak gösterilir, doğruluk iddiası yapılmaz (ölçüm: `ml/vision/`, bağımsız test seti beklemede).
