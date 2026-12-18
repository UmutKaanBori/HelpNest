# WooCommerce bağlantısı

> **Eklenti 1.0 (`helpnest/`) kullanın.** Kendi HelpNest menüsü, tek tıkla bağlanma, otomatik REST anahtarı ve webhook içerir. Kurulum ve geliştirme: `docs/wordpress-gelistirme.md`. Aşağıdaki `helpnest-connector/` (0.2.0) bilgileri eski kurulumlar içindir. 1.0 etkinleştirildiğinde 0.2.0 ayarları taşınır ve eski eklenti hâlâ etkinse uyarı gösterilir.

## Eklenti 1.0 kısaca

1. `helpnest/` klasörünü `wp-content/plugins/` altına kopyalayın (ya da `tools/wp-dev/paketle.py` ile üretilen zip'i yükleyin) ve etkinleştirin.
2. **HelpNest → Kurulum** ekranında HelpNest adresini ve işlem seviyesini seçip **HelpNest'e bağlan** düğmesine basın.
3. HelpNest'te giriş yapıp onaylayın. Widget anahtarı, müşteri bağlantı anahtarı, webhook anahtarı ve site gizli anahtarı sunucudan sunucuya alınır; tarayıcıya gitmez. REST anahtarı ve sipariş webhook'u otomatik kurulur.
4. Politika PDF'ini aynı ekrandan yükleyin, **Widget'ı mağazada göster** seçeneğini açın.

`helpnest-connector/` klasörü WordPress eklentisidir. WordPress çekirdeği, WooCommerce ve Studio sitesi bu depoya eklenmez.

## Yerel kurulum

1. WordPress Studio'da bir site oluşturun; WooCommerce'i kurup etkinleştirin. Kalıcı bağlantıları **Düz** dışında bir seçeneğe ayarlayın.
2. `helpnest-connector/` klasörünü Studio sitesindeki `wp-content/plugins/` altına kopyalayın ve WordPress yönetiminde eklentiyi etkinleştirin.
3. HelpNest'i ayrı adreste çalıştırın. HelpNest'te mağaza sahibi hesabı açıp widget anahtarını alın.
4. WordPress yönetiminde **WooCommerce → HelpNest** sayfasına HelpNest adresini ve widget anahtarını girin. Yerel örnek adres `http://127.0.0.1:5090`; uzak kurulumda HTTPS gerekir. **Mağazada göster** seçeneğini açın ve bağlantı durumunu kontrol edin.
5. WooCommerce → Ayarlar → Gelişmiş → REST API bölümünden **salt okuma** anahtarı üretin. `ck_...:cs_...` çiftini yalnızca HelpNest sunucusundaki bir ortam değişkenine yazın. HelpNest'in **Mağaza platformu bağlantısı** bölümünde platformu `WooCommerce`, site adresini Studio sitesinin adresi ve kimlik bilgisi referansını bu ortam değişkeninin adı olarak kaydedip **Bağlantıyı test et** seçeneğini çalıştırın.
6. WooCommerce → Ürünler → İçe Aktar üzerinden `sample-products.csv` dosyasını yükleyebilirsiniz. Dosyada müşteri veya sipariş verisi bulunmaz.

İnternetsiz sunumdan önce Studio, WooCommerce, HelpNest ve eklentiyi aynı bilgisayarda kurup tüm bağlantıları ağ kapalıyken test edin. Ekip üyeleri kendi Studio sitelerini kurar; veritabanı dosyası veya WordPress kurulumu Git'e alınmaz.

Yerel Studio sitesi HTTP kullandığında C# bağlayıcı WooCommerce isteklerini OAuth 1.0a/HMAC-SHA256 ile imzalar. Uzak mağazalarda HTTPS ve Basic kimlik doğrulaması kullanılır. API anahtarı widget'a veya WordPress eklenti ayarlarına girilmez.

Windows yerel demosunda `baslat.bat`, varsa Git tarafından yok sayılan `.test-runs/woocommerce-local-secret.txt` dosyasındaki `ck_...:cs_...` çiftini yalnızca HelpNest sürecine yükler. Bağlantıdaki kimlik bilgisi referansı `HELPNEST_WOO_CREDENTIALS` olmalıdır. Bu dosyayı her ekip üyesi kendi Studio mağazası için oluşturur; anahtar dosyasını paylaşmayın.

## İşlev sınırı

Eklenti mağaza vitrinine HelpNest destek widget'ını ekler. Varsayılan işlem seviyesi `catalog_only` olduğu için asistan yalnızca ürün arar, fiyat ve stok okur. Yerel Taze Manav demosunun bakiyesi WooCommerce bakiyesi değildir.

## Oturum açmış müşteri (eklenti 0.2.0)

1. HelpNest panelinde **Mağaza ayarları → Müşteri işlemleri** bölümünden **Üret** düğmesine basın. İki anahtar bir kez gösterilir.
2. **Müşteri bağlantı anahtarını** WordPress'te **WooCommerce → HelpNest** sayfasındaki alana girin. Anahtar ayrı bir WordPress seçeneğinde saklanır, sayfada geri gösterilmez ve tarayıcıya gönderilmez.
3. Oturum açmış müşteri sayfa açtığında eklenti sunucu tarafında 10 dakika geçerli, tek kullanımlık bir anahtar üretir. Anahtarda widget anahtarı, WooCommerce müşteri kimliği, e-postanın SHA-256 özeti (e-postanın kendisi değil), son kullanma zamanı ve nonce bulunur. İmza HMAC-SHA256'dır. HelpNest imzayı, süreyi, mağazayı ve nonce'un daha önce kullanılmadığını denetler. Misafir müşteride anahtar üretilmez; widget anonim kalır.
4. İşlem seviyesini panelden yükseltin: `order_read` (sipariş durumu) veya `return_request` (temsilci onaylı iade talebi). İade talebi WooCommerce siparişine özel bir not ekler ve HelpNest'te onay bekleyen talep açar. Para iadesi, iptal ve sipariş oluşturma hiçbir seviyede yoktur.
5. Sipariş durumu değişikliklerini almak için WooCommerce → Ayarlar → Gelişmiş → Webhook'lar bölümünde **Sipariş güncellendi** webhook'u ekleyin. Teslimat URL'si `https://<helpnest>/api/integrations/woocommerce/webhook?key=<widget anahtarı>`, gizli anahtar paneldeki **webhook gizli anahtarı** olmalıdır.

### REST API izinleri

| Seviye | WooCommerce REST anahtarı | Neden |
|---|---|---|
| `catalog_only` | Okuma | Ürün arama, fiyat, stok |
| `order_read` | Okuma | Müşterinin siparişlerini listelemek ve tek sipariş okumak |
| `return_request` | Okuma/Yazma | Siparişe özel not eklemek (`POST orders/{id}/notes`). WooCommerce yalnızca not yazma izni veren bir anahtar türü sunmaz. HelpNest kodu yazma olarak yalnızca bu uç noktayı çağırır. |

Sayfa önbelleği kullanılıyorsa oturum açmış kullanıcılar önbellekten muaf tutulmalıdır. Aksi hâlde imzalı anahtar başka bir ziyaretçiye gidebilir. Anahtar tek kullanımlıktır ve 10 dakikada dolar, bu da riski sınırlar ama ortadan kaldırmaz.
