# HelpNest

HelpNest, WooCommerce mağazaları için **yerel ve internetsiz** çalışan Türkçe müşteri destek asistanıdır. Bu depo, asistanı **Gazi Manav** adlı örnek mağazayla birlikte kurar. Mağazadaki siparişler, yorumlar ve bakiyeler örnek veridir; gerçek ödeme alınmaz.

## Kurulum ve çalıştırma

**Gerekenler:** Windows 10/11 (x64), ilk kurulumda internet (yaklaşık 3,5 GB indirme) ve 10 GB boş disk alanı. Başka bir program kurmanız gerekmez.

1. Bu sayfada **Code → Download ZIP** ile projeyi indirin ve `C:\HelpNest` gibi kısa bir klasöre çıkarın.
2. **`KUR-HEPSI.bat`** dosyasına çift tıklayın. Kurulum 15-25 dakika, artı NestLM dil modelinin indirme süresi kadar sürer. Windows uyarı gösterirse **Ek bilgi → Yine de çalıştır** deyin; yönetici izni isterse onaylayın.
3. Kurulum bitince mağaza hazırdır: http://127.0.0.1:8090

| Sonraki kullanımlarda | Dosya |
| --- | --- |
| Başlatmak | **`baslat.bat`** |
| Kapatmak | **`durdur.bat`** |

Kurulumdan sonra internet gerekmez. .NET, PHP, MySQL, Python ve WordPress proje klasörünün içine kurulur; kaldırmak için `durdur.bat` çalıştırıp klasörü silin. Yalnızca Visual C++ çalışma kitaplığı eksikse Windows'a kurulur.

## Giriş bilgileri

| Ekran | Adres | Kullanıcı | Şifre |
| --- | --- | --- | --- |
| Mağaza (müşteri) | http://127.0.0.1:8090 | `musteri1` … `musteri5` | `musteri123` |
| WordPress yönetimi | http://127.0.0.1:8090/wp-admin/ | `admin` | `admin123` |
| HelpNest paneli | http://127.0.0.1:5095 | `admin` | `admin123` |

## Ne deneyebilirsiniz?

Mağazaya `musteri1` ile girip sağ alttaki **Destek** düğmesini açın:

| Yazın | Ne olur |
| --- | --- |
| `kargo ücreti ne kadar` | Mağazanın kurallarına göre cevap verir |
| `2 kilo muz ve 2 kilo elma istiyorum` | Fiyatlı sepeti gösterir, adresi sorar, onayınızla sipariş oluşturur |
| `salata için ne alayım` | Ürün önerir, sohbetten sepete eklenir |
| `paketim hâlâ ortada yok` | Dolaylı cümleyi yerel dil modeli (NestLM) yorumlar, sipariş durumunu gösterir |
| `domatesler ezik geldi` | Fotoğraflı iade formunu açar; görüntü modeli ürünü ve bozulmayı denetler |

Mağaza sahibi tarafı için WordPress yönetiminde **HelpNest** menüsüne bakın: iade talepleri, içgörüler ve model başarıları. Ayrıntılı anlatım: [KULLANIM-KILAVUZU.md](KULLANIM-KILAVUZU.md)

## Sorun olursa

- **Kurulum yarıda kaldı:** `KUR-HEPSI.bat` dosyasını tekrar çalıştırın, tamamlanan adımlar atlanır. Ayrıntı `araclar\kur.log` dosyasındadır.
- **Port dolu uyarısı:** 3307, 5095, 8010, 8080, 8090 ve 8092 numaralı portlar kullanılır. Önce `durdur.bat` çalıştırın.
- **NestLM indirilemedi:** HelpNest onsuz da çalışır. Sonradan indirmek için `pencere-2-yerel-model.bat` dosyasını açın.
- **İlk cevap yavaş:** Başlattıktan sonra yaklaşık 30 saniye bekleyin.

## Özellikler

- **Müşteri sohbeti (NestAI):** Politika PDF'i ve mağaza sayfalarından kaynaklı yanıt, ürün arama ve öneri, sohbetten sepete ekleme/sipariş (ürünler mağaza sepetine de yansır), sipariş durumu, adres güncelleme ve temsilciye aktarım.
- **Fotoğraflı iade:** Görsel model doğru üründe eşik üzeri bozulma görürse iade otomatik onaylanır; eşik üzeri farklı ürün yüklenirse kısa gerekçeyle reddedilir; diğer durumlar mağaza sahibinin incelemesine düşer.
- **Mağaza yönetimi:** Tek tıkla WooCommerce bağlantısı, PDF kural önerileri, site öğrenme, iade yönetimi, içgörüler (soru eğilimi, talep tahmini, satış katkısı) ve model başarı ekranları.

## Mimari

```
WordPress + WooCommerce (:8090) ── imzalı istek ──► HelpNest (.NET 10, :5095)
  └─ helpnest eklentisi (widget, sepet, iade)         ├─ Sohbet: kurallar + niyet + BM25/e5
                                                      ├─ ONNX: tazelik, talep tahmini, öneri
                       NestLM (llama.cpp, :8080) ◄────┘ yerel dil modeli (isteğe bağlı)
```

## Belgeler ve klasörler

| Yer | İçerik |
| --- | --- |
| [`output/pdf/HelpNest_BM201_Proje_Raporu.pdf`](output/pdf/HelpNest_BM201_Proje_Raporu.pdf) | Proje raporu |
| [`HelpNest/`](HelpNest/) | ASP.NET Core uygulaması ve yönetim paneli |
| [`adapters/woocommerce-plugin/`](adapters/woocommerce-plugin/) | WordPress/WooCommerce eklentisi |
| [`model/`](model/) · [`ml/`](ml/) · [`llm_training/`](llm_training/) | Eğitilmiş modeller, eğitim betikleri ve NestLM eğitimi |
| [`tests/`](tests/) · [`eval/`](eval/) | Testler ve ölçüm sonuçları |
| [`docs/`](docs/) | Deney raporu, güvenlik ve [geliştirici notları](docs/gelistirme.md) |
| [`tools/`](tools/) | Kurulum ve demo betikleri |
