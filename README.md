# HelpNest

HelpNest, WooCommerce mağazaları için **yerel ve internetsiz** çalışan Türkçe müşteri destek asistanıdır. Örnek **Manavınız** mağazası (yerel WordPress + WooCommerce, demo bakiye) üzerinde çalışır.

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

## Gereksinimler

- Windows 10/11 x64, PowerShell
- İlk kurulum için internet (yaklaşık 1 GB) ve birkaç GB boş disk alanı

Gerisini (.NET 10, PHP 8.3, MySQL 8.4, Python, WordPress, WooCommerce, e5 arama modeli) `KUR-HEPSI.bat` proje klasörünün içine kurar. Yalnızca Visual C++ çalışma kitaplığı eksikse Windows'a kurulur ve yönetici izni istenebilir.

## Kurulum (bir kez, internet varken)

1. Projeyi indirip `C:\HelpNest` gibi kısa bir yola çıkarın.
2. **`KUR-HEPSI.bat`** dosyasına çift tıklayın (yaklaşık 15-25 dakika). Bitince mağaza açık, HelpNest'e bağlı ve demo hesapları hazır olur: http://127.0.0.1:8090
3. Sonraki açılışlarda **`DEMO-BASLAT.bat`**, kapatmak için **`DEMO-DURDUR.bat`** kullanın.

Bu kurulum NestLM'i (isteğe bağlı büyük dil modeli) içermez; sistem onsuz da çalışır. NestLM'i de kullanmak için **`pencere-2-yerel-model.bat`** dosyasını açın (ilk seferde yaklaşık 2,5 GB indirir), `http://127.0.0.1:8080/health` yanıt verince `DEMO-BASLAT.bat` çalıştırın.

### Elle kurulum (geliştirici)

.NET 10 SDK, PHP 8.3, MySQL 8.4 ve Python 3.10+ (`pip install -r requirements-demo.txt`) kurulu olmalıdır. PHP ve MySQL bulunamazsa yolları `HELPNEST_PHP` ve `HELPNEST_MYSQLD` ortam değişkenleriyle verilir.

```powershell
git clone https://github.com/UmutKaanBori/HelpNest.git
cd HelpNest
powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo-kur.ps1 -Sifirla -Baglanmadan
```

`-Baglanmadan` mağazayı HelpNest'e bağlamadan bırakır: `manav` hesabı hazır gelmez, [Mağazayı Bağlama](#mağazayı-bağlama) adımlarında açılır.

İsteğe bağlı durum kaydetme/geri yükleme:

```powershell
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -Kaydet
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -GeriYukle
```

## Çalıştırma

`KUR-HEPSI.bat` ile kurduysanız `DEMO-BASLAT.bat` kullanın. Elle kurulumda proje klasöründe **`baslat.bat`** dosyasını çalıştırın. NestLM (`8080`, hazır olunca uyarı verir), WordPress (`8090`) ve HelpNest (`5095`) başlar; mağaza, WordPress yönetim paneli ve HelpNest paneli tarayıcıda açılır.

Durdurmak için: `baslat.bat durdur` (NestLM penceresini ayrıca kapatın).

| Adres | Açıklama |
| --- | --- |
| http://127.0.0.1:8090 | Mağaza |
| http://127.0.0.1:8090/wp-admin/ | WordPress yönetimi (`admin` / `admin123`) |
| http://127.0.0.1:5095 | HelpNest paneli (`manav` / `manav123`) |

Demo müşteri hesapları: `musteri1` … `musteri5` / `musteri123` · Kuponlar: `HOSGELDIN25`, `KAL30`

## Mağazayı Bağlama

`KUR-HEPSI.bat` bu adımları kendisi yapar; aşağıdakiler elle kurulum içindir.

1. **WordPress → HelpNest → Kurulum:** `http://127.0.0.1:5095` ve işlem seviyesini (`return_request`) seçip **HelpNest'e bağlan**'a basın.
2. Açılan ekranda mağaza sahibi hesabı açıp bağlantıyı onaylayın.
3. [`output/pdf/GaziManav_Magaza_Politikasi.pdf`](output/pdf/GaziManav_Magaza_Politikasi.pdf) dosyasını yükleyip kuralları onaylayın.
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

## Klasörler

| Klasör | İçerik |
| --- | --- |
| [`HelpNest/`](HelpNest/) | ASP.NET Core uygulaması, API'ler, sohbet, görsel/ML çıkarım ve arayüz (`wwwroot/`) |
| [`adapters/woocommerce-plugin/`](adapters/woocommerce-plugin/) | WordPress/WooCommerce eklentisi |
| [`tools/wp-dev/`](tools/wp-dev/) | Yerel kurulum, demo mağaza ve başlatma betikleri |
| [`model/`](model/) · [`ml/`](ml/) · [`llm_training/`](llm_training/) | Eğitilmiş modeller, eğitim betikleri ve NestLM QLoRA |
| [`tests/`](tests/) · [`eval/`](eval/) | Entegrasyon, duman, eklenti testleri ve değerlendirme verileri |
| [`docs/`](docs/) | Sunum senaryosu, deney raporu ve güvenlik belgeleri |
