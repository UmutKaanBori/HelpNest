# Yerel WordPress + WooCommerce geliştirme ortamı

HelpNest eklentisini (`adapters/woocommerce-plugin/helpnest/`) gerçek bir WordPress'te denemek için tekrar üretilebilir bir test sitesi.

## Kurulum

```powershell
powershell -ExecutionPolicy Bypass -File tools\wp-dev\kur.ps1
```

| Ne | Değer |
| --- | --- |
| Site | `http://127.0.0.1:8090` (8080 NestLM'e ayrılmış) |
| Kurulum klasörü | `%USERPROFILE%\wp-helpnest` (git dışı) |
| Veritabanı | Ayrı MySQL 8.4 örneği: veri `%USERPROFILE%\wp-helpnest\mysql-data`, port 3307, veritabanı ve kullanıcı `helpnest_wp` |
| Yönetici ve test müşterisi | Şifreler her kurulumda rastgele üretilir, `.test-runs\wp-admin.txt` dosyasına yazılır (git dışı) |
| Süre | 73–74 sn (bu bilgisayarda iki temiz kurulum; dosya kopyalama + MySQL hazırlama + WordPress/WooCommerce kurulumu) |

Betik şunları yapar:

1. WordPress ve WooCommerce dosyalarını bilgisayardaki WordPress klasöründen kopyalar (`%USERPROFILE%\Desktop\wordpress`, `HELPNEST_WP_SOURCE` ile değiştirilir). Klasör yoksa resmi paketleri indirir: `wordpress.org/latest.zip` (~42 MB) ve `downloads.wordpress.org/plugin/woocommerce.latest-stable.zip` (~17 MB). Kaynak klasörün `wp-config.php` dosyası, yüklemeleri, `mu-plugins` klasörü ve başka projelere ait dosyaları kopyalanmaz.
2. Kendi veri klasörüyle ayrı bir MySQL örneği başlatır, `helpnest_wp` veritabanını ve kullanıcısını açar. 3306'daki MySQL'e ve onun veritabanlarına dokunulmaz. MySQL'in `--initialize-insecure` ile şifresiz `root` hesabı yalnızca 127.0.0.1:3307'de dinler. WordPress kendi kullanıcısıyla bağlanır.
3. `wp-config.php` dosyasını rastgele tuzlarla yazar.
4. Eklenti klasörünü kopyalamadan bağlar (dizin bağlantısı, `eklentiyi-bagla.ps1`).
5. WordPress'i kurar (WP-CLI gerekmez, `tools/wp-dev/wp-kur.php`). WooCommerce ve HelpNest'i etkinleştirir. Para birimi TRY, ülke TR, kalıcı bağlantılar "Yazı adı", HPOS açık.
6. Sentetik test verisi oluşturur: 5 ürün, bir müşteri (`musteri@helpnest.local`) ve onun "hazırlanıyor" durumundaki siparişi.

Diğer betikler:

- `baslat.ps1`: kurulu siteyi başlatır (MySQL + PHP). `-Durdur` yalnızca bu kurulumun süreçlerini durdurur. `baslat.bat` bunu NestLM ve HelpNest ile birlikte çağırır; site kurulu değilse kurulum komutunu gösterir.
- `sifirla.ps1 -Onayla`: kurulum klasörünü ve `.test-runs\wp-admin.txt` dosyasını siler. Eklenti kaynağı bağlantı olduğu için silinmez.
- `paketle.py`: `dist/helpnest-<sürüm>.zip` dosyasını üretir. CI'da da çalışır.

Ortam değişkenleri: `HELPNEST_WP_ROOT`, `HELPNEST_WP_PORT`, `HELPNEST_WP_DB_PORT`, `HELPNEST_WP_SOURCE`, `HELPNEST_PHP`, `HELPNEST_MYSQLD`. Aynı anda ikinci bir test sitesi farklı klasör ve portlarla kurulabilir. Temiz kurulum denemesi bu yolla yapıldı (`8091`, `3308`).

## Veritabanı seçimi

MySQL 8.4 seçildi, çünkü bilgisayarda kuruluydu ve WooCommerce'in resmi olarak desteklediği veritabanı. SQLite eklentisi denenmedi. WooCommerce'in HPOS tabloları ve doğrudan SQL kullanan bölümleri (ör. REST anahtarı tablosu) için risk taşıyordu, MySQL hazırken bu riske gerek yoktu.

## Karşılaşılan sorunlar

| Sorun | Neden | Çözüm |
| --- | --- | --- |
| İlk sayfa 42–54 sn sürdü | WordPress ve WooCommerce'in dış sunuculara (güncelleme, pazar yeri) istekleri zaman aşımına düşüyordu; OPcache kapalıydı | `WP_HTTP_BLOCK_EXTERNAL` (127.0.0.1 açık) ve sunucu bağımsız değişkeniyle OPcache. Sonrası: ana sayfa 0,1–1,2 sn |
| Sayfa yüklemesi kilitlendi | PHP dahili sunucusu Windows'ta tek iş parçacıklı; WP-Cron kendine istek atınca bekliyor | `DISABLE_WP_CRON` |
| Eklenti JS dosyası HTML döndü | Eklenti klasörü dizin bağlantısı; `realpath` kökün dışına çıkınca yönlendirici her şeyi `index.php`'ye veriyordu | `router.php` yolu `..` içermiyorsa kök altında olduğu gibi kullanır |
| Kurulum betiği bitmedi | Arka plandaki MySQL konsol çıktısını devralıyordu | MySQL çıktısı dosyaya yönlendirildi |

## İkinci PHP sunucusu (8092)

`baslat.ps1` ve `kur.ps1` ikinci bir PHP sunucusunu `WpPort + 2` (varsayılan 8092) portunda da başlatır. PHP'nin dahili sunucusu Windows'ta tek iş parçacıklıdır: Hesabım'dan gelen iade isteği sürerken HelpNest'in WooCommerce'e geri çağrısı aynı süreçte beklerdi. HelpNest'i yerelde `HELPNEST_WOO_TRANSPORT=http://127.0.0.1:8090=http://127.0.0.1:8092` ile başlatın. İmza genel adres (8090) üzerinden hesaplanır, WooCommerce imzayı kendi `home_url` adresine göre doğrular. Eşleme yalnızca yerel adresleri kabul eder; gerçek barındırmada gerekmez. `router.php`, WooCommerce REST çağrılarını (yöntem + yol) `rest-calls.log` dosyasına yazar; uçtan uca test iade API'sinin çağrılmadığını buradan denetler.

## Tek tıkla bağlanma ve REST anahtarı

- **wc-auth denendi, kullanılamadı.** WooCommerce'in `wc-auth/v1/authorize` akışı geri çağırma adresinin HTTPS olmasını zorunlu tutuyor (`includes/class-wc-auth.php`, satır 200: `The callback_url needs to be over SSL`). Yerel HelpNest HTTP üzerinde çalıştığı için bu yol geliştirmede kapalı.
- **Seçilen yol:** eklenti, mağaza sahibinin onayıyla REST anahtarını kendisi üretir. WooCommerce'in kendi `wc_rand_hash` ve `wc_api_hash` fonksiyonlarını ve `woocommerce_api_keys` tablosunu kullanır, yani WooCommerce → Ayarlar → Gelişmiş → REST API ekranında görünür. Anahtar, site gizli anahtarıyla imzalı istekle HelpNest'e iletilir. HelpNest'te AES-256-GCM ile şifreli saklanır.
- İzin işlem seviyesine göre belirlenir: `catalog_only` ve `order_read` için okuma, `return_request` için okuma/yazma (yalnızca sipariş notu yazılır).

## Uçtan uca test

```powershell
# HelpNest Development modunda 5095'te çalışırken:
.venv\Scripts\python tests\wp-e2e\e2e.py            # bağlan → PDF → widget → müşteri sipariş sorusu → SSO → bağlantıyı kes
.venv\Scripts\python tests\wp-e2e\e2e.py --keep     # sonda bağlantıyı kesme (prova için)
.venv\Scripts\python tests\wp-e2e\perf.py --label widget_acik
.venv\Scripts\python tests\wp-e2e\e2e.py --keep --level return_request; .venv\Scripts\python tests\wp-e2e\iade.py   # fotoğraflı iade
```

Test Edge tarayıcısıyla Playwright üzerinden çalışır; ayrıca tarayıcı indirmez. Ekran görüntüleri `.test-runs\wp-e2e*\` altına yazılır.

## Sınırlar

- Yalnızca WordPress 7.2, WooCommerce 11.3.2 ve PHP 8.3 ile denendi. Başlıktaki alt sınırlar (WordPress 6.4, WooCommerce 8.0, PHP 7.4) denenmedi. CI yalnızca PHP 7.4 sözdizimini denetler.
- PHPCS + WordPress Coding Standards çalıştırılmadı. Composer ile ek indirme gerektiriyordu; kod WordPress kurallarına göre yazıldı ama araçla doğrulanmadı.
- Eklenti adı: WordPress eklenti dizininde `helpnest` kısa adı şu an boş (`api.wordpress.org` sorgusu 404 döndü, 18 Aralık 2026). Dizine gönderim kullanıcının kararı.
