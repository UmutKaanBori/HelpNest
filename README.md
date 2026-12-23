# HelpNest

HelpNest, WooCommerce mağazaları için **yerel ve internetsiz** çalışan Türkçe müşteri destek asistanıdır. Bu depo, asistanı **Gazi Manav** adlı örnek mağazayla birlikte kurar. Mağazadaki siparişler, yorumlar ve bakiyeler örnek veridir; gerçek ödeme alınmaz.

![Gazi Manav mağazasında HelpNest sohbeti: müşteri tek mesajla sepet oluşturuyor](docs/img/magaza-sohbet.jpg)

## Kurulum ve çalıştırma

**Gerekenler:** Windows 10/11 (x64), ilk kurulumda internet (yaklaşık 3,5 GB indirme) ve 10 GB boş disk alanı. Başka bir program kurmanız gerekmez.

1. Bu sayfada **Code → Download ZIP** ile projeyi indirin ve `C:\HelpNest` gibi kısa bir klasöre çıkarın.
2. **`KUR-HEPSI.bat`** dosyasına çift tıklayın. Kurulum 15-25 dakika, artı NestLM dil modelinin indirme süresi kadar sürer. Windows uyarı gösterirse **Ek bilgi → Yine de çalıştır** deyin; yönetici izni isterse onaylayın.
3. Kurulum bitince mağaza hazırdır: http://127.0.0.1:8090

**Sohbet penceresi (widget) siteye entegre gelir.** Kurulum HelpNest eklentisini etkinleştirir, mağazayı HelpNest'e bağlar, politika belgesini yükler ve sağ alttaki **Destek** düğmesini açar. Kod eklemeniz, anahtar girmeniz veya ayar yapmanız gerekmez.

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
| `2 kilo muz ve 2 kilo elma istiyorum` | Fiyatlı sepeti gösterir ve siparişi başlatır (adımlar aşağıda) |
| `salata için ne alayım` | Ürün önerir, sohbetten sepete eklenir |
| `paketim hâlâ ortada yok` | Dolaylı cümleyi yerel dil modeli (NestLM) yorumlar, sipariş durumunu gösterir |
| `domatesler ezik geldi` | Fotoğraflı iade formunu açar; görüntü modeli ürünü ve bozulmayı denetler |

### Baştan sona bir sipariş

**Müşteri olarak, sohbetten:**

1. `musteri1` ile giriş yapın, **Destek** düğmesine basıp `2 kilo muz ve 2 kilo elma istiyorum` yazın. Asistan fiyatlı sepeti gösterir.
2. Başka ürün istemiyorsanız `yok` yazın.
3. Teslimat adresinizi yazın. Hesapta kayıtlı adres varsa asistan onu gösterir.
4. Özeti kontrol edip `evet` yazın. Sipariş numarası gelir ve tutar demo bakiyeden düşer.

![Sohbetten verilen siparişin onayı](docs/img/siparis-onayi.jpg)

**Mağaza sahibi olarak, WooCommerce'ten:**

1. WordPress yönetimine `admin` ile girin ve **WooCommerce → Siparişler** sayfasını açın. Yeni sipariş **Hazırlanıyor** durumundadır.
2. Sipariş numarasına tıklayın, **Durum** alanını **Tamamlandı** yapın ve sağdaki **Güncelle** (Update) düğmesine basın.
3. Müşteri sohbetinde `siparişim nerede` yazın. Asistan siparişin artık **Tamamlandı** olduğunu söyler.

Fotoğraflı iade yalnızca **Tamamlandı** durumundaki siparişler için açılır. Siparişi tamamladıktan sonra sohbete `muzlar çürük geldi` yazıp bir fotoğraf yükleyerek iadeyi de deneyebilirsiniz.

Müşteri ve yönetici oturumları aynı tarayıcıda birlikte açık kalabilir.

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

```mermaid
flowchart LR
    M[Müşteri] --> W["WordPress + WooCommerce (8090)<br/>HelpNest eklentisi: sohbet, sepet, iade"]
    W -- imzalı istek --> H["HelpNest sunucusu (5095)<br/>C# / .NET 10"]
    H --> K["Kurallar ve niyet modeli<br/>TF-IDF + lojistik regresyon"]
    K -- işlem bulunamazsa --> N["NestLM (8080)<br/>Qwen3-4B + QLoRA, llama.cpp"]
    H --> B["Bilgi arama<br/>BM25 + e5, politika PDF'i ve site sayfaları"]
    H --> G["Görüntü modeli<br/>YOLO, ONNX: ürün ve bozulma"]
    H --> T["Talep tahmini ve ürün önerisi"]
```

- **Önce hızlı katman:** Her mesajı kurallar ve küçük niyet modeli karşılar. NestLM yalnızca dolaylı ifadelerde yedek olarak devreye girer.
- **İşlem onayla başlar:** Sipariş ve adres değişikliği müşteri onayı olmadan yapılmaz. Şüpheli iade fotoğrafları mağaza sahibine düşer.
- **Her şey yerelde:** Modeller bu bilgisayarda çalışır, mesajlar dışarı gönderilmez.

## Belgeler ve klasörler

| Yer | İçerik |
| --- | --- |
| [`docs/HelpNest_BM201_Proje_Raporu.pdf`](docs/HelpNest_BM201_Proje_Raporu.pdf) | Proje raporu |
| [`HelpNest/`](HelpNest/) | ASP.NET Core uygulaması ve yönetim paneli |
| [`adapters/woocommerce-plugin/`](adapters/woocommerce-plugin/) | WordPress/WooCommerce eklentisi |
| [`model/`](model/) · [`ml/`](ml/README.md) · [`llm_training/`](llm_training/README.md) | Eğitilmiş modeller, eğitim betikleri ve sonuçları, NestLM eğitimi |
| [`tests/`](tests/) · [`eval/`](eval/) | Testler ve ölçüm sonuçları |
| [`docs/`](docs/) | [Deney raporu](docs/deney-raporu.md), [güvenlik](docs/guvenlik.md), [sunum](docs/sunum/) ve [geliştirici notları](docs/gelistirme.md) |
| [`tools/`](tools/) | Kurulum ve demo betikleri |
