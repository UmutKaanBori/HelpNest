# WooCommerce bağlantısı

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

Eklenti gerçek WooCommerce yönetiminde ayarlanır ve mağaza vitrinine HelpNest'in **anonim destek widget'ını** ekler. HelpNest'in WooCommerce bağlayıcısı ürün arama, fiyat ve stok okuma işlemlerini destekler. WooCommerce müşteri oturumu HelpNest'e doğrulanmış kimlik olarak aktarılmadığı için sipariş, iade, adres ve ödeme araçları bu bağlantıda kapalıdır. Yerel Taze Manav demosunun bakiyesi WooCommerce bakiyesi değildir.
