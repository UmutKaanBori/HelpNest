# Geliştirici notları

Projeyi yalnızca denemek için bunlara gerek yoktur; [README](../README.md) yeterlidir.

## Elle kurulum

.NET 10 SDK, PHP 8.3, MySQL 8.4 ve Python 3.10+ (`pip install -r requirements.txt`) kurulu olmalıdır. PHP ve MySQL bulunamazsa yolları `HELPNEST_PHP` ve `HELPNEST_MYSQLD` ortam değişkenleriyle verilir.

```powershell
git clone https://github.com/UmutKaanBori/HelpNest.git
cd HelpNest
powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo-kur.ps1 -Sifirla -Baglanmadan
```

`-Baglanmadan` mağazayı HelpNest'e bağlamadan bırakır: HelpNest hesabı hazır gelmez, [Mağazayı Bağlama](#mağazayı-bağlama) adımlarında açılır.

İsteğe bağlı durum kaydetme/geri yükleme:

```powershell
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -Kaydet
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -GeriYukle
```

Kurulumdan sonra `baslat.bat` NestLM (8080), WordPress (8090) ve HelpNest'i (5095) açar. Elle kurulumda NestLM penceresi ayrıca kapatılır.

## Mağazayı Bağlama

`KUR-HEPSI.bat` bu adımları kendisi yapar; aşağıdakiler elle kurulum içindir.

1. **WordPress → HelpNest → Kurulum:** `http://127.0.0.1:5095` ve işlem seviyesini (`return_request`) seçip **HelpNest'e bağlan**'a basın.
2. Açılan ekranda mağaza sahibi hesabı açıp bağlantıyı onaylayın.
3. [`output/pdf/GaziManav_Magaza_Politikasi.pdf`](../output/pdf/GaziManav_Magaza_Politikasi.pdf) dosyasını yükleyip kuralları onaylayın.
4. Widget'ı etkinleştirin, ürün sınıflarını kaydedin ve **Siteyi öğren**'i çalıştırın.

## Testler

```powershell
dotnet build HelpNest/HelpNest.csproj --disable-build-servers
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --chatfix
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --chatcart
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --wooreturns
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --smoke
php tests/php/plugin-tests.php
```

## Görüntü modelini yeniden eğitme

`pip install -r ml/vision/requirements.txt`; betikler `ml/vision/augment_train.py` ve `ml/vision/export_model.py`.

## Sunum: mağaza sahibi canlı kayıt olup bağlanır
1. **Bir kez, internet varken** (WordPress ve WooCommerce indirilir, ~30 dk): `powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo-kur.ps1 -Sifirla -Baglanmadan`. Mağaza tarafı hazır olur (ürünler, sayfalar, müşteriler, 12 aylık örnek sipariş geçmişi, yorumlar); HelpNest hesabı yoktur ve eklenti bağlı değildir.
2. **Durumu kaydet:** `tools\wp-dev\sunum-durumu.ps1 -Kaydet`
3. **Prova:** interneti kapatıp aşağıdaki adımları baştan sona dene (kayıt, bağlanma, PDF, Siteyi öğren, müşteri sohbeti, fotoğraflı iade, İçgörüler).
4. **Her provadan sonra ve sunumdan hemen önce:** `tools\wp-dev\sunum-durumu.ps1 -GeriYukle` (internet gerekmez, birkaç dakika). Site tekrar "bağlanmamış" haline döner.
5. Sunumda yeniden kurulum yapma; yalnızca geri yükle ya da başlat.

İçgörüler'deki talep tahmini bağlandıktan sonra sipariş geçmişini arka planda okur; ilk açılışta "Sipariş geçmişi alınıyor" görünürse bir iki dakika sonra sayfayı yenile. Sohbet ve iade adımlarını göstermek bu süreyi doldurur.

## Eklenenler (17–19 Aralık)
- WordPress/WooCommerce eklentisi 1.0: kendi menüsü, tek tıkla bağlanma, imzalı kanal.
- Fotoğraflı iade (sohbetten ve Hesabım'dan), sahip onayıyla.
- İade kötüye kullanım uyarısı: aynı fotoğraf tekrarı (pHash) ve olağandışı iade oranı (ampirik Bayes).
- Siteyi öğrenen asistan: sayfalardan kaynaklı cevap, çelişki ve talimat saldırısı denetimi.
- Ürün arama (BM25 + e5), birlikte alınanlar önerisi, sohbetten sepete ekleme.
- İçgörüler ve talep tahmini.
- NestLM kademeli mod ve cevap doğallaştırma (varsayılan kapalı).
- Eğitilmiş NestLM LoRA adaptörü depoda; temel model Hugging Face'ten indiriliyor (UmutKaanBori).
- Gerçek ürün fotoğrafları, reklam bandı ve PDF katalog (eski demo mağaza, UmutKaanBori).
- Tek komutla demo site; Türkçe mağaza arayüzü, sade menü, ana sayfa mağaza.

## Çıkarılan / değişenler
- **Yüz ile giriş kaldırıldı:** biyometrik veri, KVKK riski. Yüz modelleri de silindi.
- Politika PDF'i yüklemek artık zorunlu ilk ekran değil; widget anahtarı PDF yüklenince açılıyor.
- Sohbette sipariş tamamlanınca sepet sıfırlanıyor.
- Temsilciye aktarımda tüm geçmiş yerine yalnızca özet ve aktarım sebebi gidiyor.
- Eski "Manavınız" demo mağazasının arayüzü kaldırıldı; API uçları WooCommerce dışı bağlayıcı örneği olarak duruyor.
