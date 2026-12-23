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

- Windows 10/11 x64, PowerShell; yaklaşık 10 GB boş disk ve ilk kurulumda internet
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Python 3.10+](https://www.python.org/downloads/windows/) (kurulumda **Add python.exe to PATH** işaretli olsun)
- [MySQL Server 8.4](https://dev.mysql.com/downloads/mysql/8.4.html): varsayılan klasöre kurun (`C:\Program Files\MySQL\MySQL Server 8.4`). Var olan MySQL'e dokunulmaz; demo kendi veri klasörünü ve 3307 portunu kullanır.
- [PHP 8.3 x64 (zip)](https://windows.php.net/downloads/releases/archive/): `%USERPROFILE%\tools\php83` klasörüne açın (`php.exe` doğrudan bu klasörde olmalı). [Visual C++ Redistributable x64](https://aka.ms/vs/17/release/vc_redist.x64.exe) da gerekir.

MySQL veya PHP başka bir klasördeyse yolu `HELPNEST_MYSQLD` ve `HELPNEST_PHP` ortam değişkenleriyle verin (`mysqld.exe` ve `php.exe` tam yolu).

PHP eklentilerini bir kez açın:

```powershell
$php = "$env:USERPROFILE\tools\php83"
(Get-Content "$php\php.ini-development") -replace '^;(extension=(curl|exif|fileinfo|gd|intl|mbstring|mysqli|openssl|zip)\b)', '$1' | Set-Content "$php\php.ini" -Encoding ASCII
Add-Content "$php\php.ini" "extension_dir=`"$php\ext`"" -Encoding ASCII
& "$php\php.exe" -m
```

Son komutun listesinde `mysqli`, `curl` ve `openssl` görünmelidir.

## Kurulum (bir kez, internet varken)

```powershell
git clone https://github.com/UmutKaanBori/HelpNest.git
cd HelpNest
pip install pillow numpy
powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo-kur.ps1 -Baglanmadan
```

Kurulum WordPress, WooCommerce ve e5 anlam modelini (~118 MB) kendisi indirir, örnek mağazayı oluşturur. `requirements.txt` yalnızca model eğitimi içindir. Demoyu baştan kurmak için aynı komuta `-Sifirla` ekleyin (yerel demo mağazası silinir).

Yerel dil modelini kullanmak için **`pencere-2-yerel-model.bat`** dosyasını bir kez çalıştırıp indirmenin (~2,3 GB) bitmesini bekleyin. Model olmadan da HelpNest çalışır.

İsteğe bağlı durum kaydetme/geri yükleme:

```powershell
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -Kaydet
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -GeriYukle
```

## Çalıştırma

Proje klasöründe **`baslat.bat`** dosyasını çalıştırın. NestLM (`8080`, hazır olunca uyarı verir), WordPress (`8090`) ve HelpNest (`5095`) başlar; mağaza, WordPress yönetim paneli ve HelpNest paneli tarayıcıda açılır.

Durdurmak için: `baslat.bat durdur` (NestLM penceresini ayrıca kapatın).

| Adres | Açıklama |
| --- | --- |
| http://127.0.0.1:8090 | Mağaza |
| http://127.0.0.1:8090/wp-admin/ | WordPress yönetimi (`admin` / `admin123`) |
| http://127.0.0.1:5095 | HelpNest paneli (hesabı aşağıdaki bağlama adımında siz açarsınız) |

Demo müşteri hesapları: `musteri1` … `musteri5` / `musteri123` · Kuponlar: `HOSGELDIN25`, `KAL30`

## Mağazayı Bağlama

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
