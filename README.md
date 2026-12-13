# HelpNest ve Manavınız

HelpNest ve yerel Manavınız demosunun çalışma zamanı **C# / ASP.NET Core .NET 10** kullanır. Mağaza API'si, cüzdan/sipariş/iade işlemleri, PDF ayrıştırma ve indeksleme, destek görüşmeleri, ürün görsel analizi ve yüz doğrulaması tek .NET uygulamasındadır. Tarayıcı arayüzleri HTML/CSS/JavaScript'tir. Gerçek WooCommerce mağazasına bağlanmak için ayrı WordPress sitesine kurulan küçük bir PHP eklentisi `adapters/woocommerce-plugin/` altındadır. Python yalnızca `augment_train.py` ve `export_model.py` model geliştirme betiklerinde kullanılır; uygulamayı çalıştırmak için gerekli değildir.

## Başlatma

Windows x64 ve .NET 10 SDK ile:

```powershell
.\baslat.bat
```

İnternetsiz sunumdan önce aynı makinede bir kez `dotnet restore HelpNest/HelpNest.csproj` çalıştırın. `baslat.bat` hazır paketlerle `--no-restore` kullanır; ilk kurulumda paketler hazır değilse geri yüklemeyi dener. `NU1900`, NuGet güvenlik verisine erişilemediğini belirtir; bir pakette açık bulunduğu anlamına gelmez.

- Yerel Manavınız demosu: http://localhost:8000
- Yerel mağaza yönetimi: http://localhost:8000/magaza-yonetim
- HelpNest yönetimi: http://localhost:5090

Bu adresler aynı .NET demo uygulamasına aittir; mağaza vitrini ve mağaza yönetimi ayrı arayüzlerdir. Yerel mağaza yönetimi giriş ekranı olmadan açılır: yalnızca aynı bilgisayardan, mağaza portunda ve aynı kaynaktan gelen istekler mevcut bağlı mağaza için geçici yönetim oturumu alabilir. Panelde müşteri görüşmeleri, temsilci yanıtı, sipariş tarih/saat ve ürün kalemleri, görselli iade kararı ve yerel widget bağlantısı bulunur. Bu kolaylık yalnızca yerel sunum içindir; gerçek bir mağazada yönetici kimlik doğrulaması gerekir. WordPress Studio'daki WooCommerce sitesini ayrıca çalıştırabilirsiniz; onun yönetimi `wp-admin` içindedir. HelpNest Connector eklentisinin kurulumu [WooCommerce bağlantı kılavuzunda](adapters/woocommerce-plugin/README.md) anlatılır. `http://localhost:8000` yalnızca mevcut sipariş/iade akışlarının yerel test demosudur. Bu demoda yeni müşteri hesabına bir kere 1.000 TL bakiye verilir; gerçek ödeme veya WooCommerce bakiyesi değildir.

Mevcut `manav_v2.db` ve `helpnest_v1.db` dosyaları korunur; yeni alanlar eklenerek şema güncellenir. Eski bağlı mağazanın `store_id=0` siparişleri ilk açılışta mevcut bağlantıya atanır. Python yüz profilleri ONNX embedding profilleriyle uyumlu değildir; kullanıcıların şifreyle giriş yapıp yüz profilini yeniden kaydetmesi gerekir.

## Widget işlemleri

Sohbette “sipariş vermek istiyorum”, “iade yapmak istiyorum”, “iadeden vazgeç”, “sipariş iptal”, “adres değiştir” ve “bakiyem” gibi ifadeler ilgili işlem menüsünü açar. Çevrimdışı Türkçe niyet yönlendiricisi ve açık araç çağrıları kullanılır; dış LLM servisi veya ücretli API anahtarı gerekmez.

- Sipariş: sepet fiyatlarını sunucudan hesaplar, kargo ücretini ve ücretsiz kargoya kalan tutarı gösterir; tamamlayıcı ürün/adet önerileri sunar. Kullanıcı toplamı onayladıktan sonra sipariş ve bakiye düşümü aynı işlemde kaydedilir. Yerel demoda sipariş 5 saniye sonra hazırlanmış görünür; teslim edildi durumu mağaza yönetiminden onaylanır.
- İade: sipariş kalemi, açıklama ve görsel alınır. Sipariş sahipliği, mağaza, ödeme kaydı, iade süresi, politika izni, ürün eşleşmesi ve model güveni kontrol edilir. Uygun hasarlı ürün eşiği sağlarsa temsilciye aktarılmadan ürün tutarı bakiyeye yatırılır. Diğer durumlar görsel, açıklama, güven ve politika kontrolüyle temsilci kuyruğuna girer.
- İadeden vazgeçme: yalnızca incelemedeki talepler iptal edilebilir. Tamamlanmış bakiye iadeleri geri alınmaz.
- Sipariş iptali: yalnızca hazırlanan siparişler iptal edilir. Önceden iade edilmiş kalem tutarları düşülerek kalan ödenmiş tutar geri yatırılır.
- Adres: hesap teslimat adresi ve seçilirse hazırlanan siparişin adresi güncellenir. Kargodaki sipariş değiştirilemez.
- Hesap, sipariş ve iade listeleri oturum sahibine göre filtrelenir.

Tüm para hareketleri tam sayı kuruş olarak `ledger` tablosundadır. Yazma kilidi, işlem anahtarları ve benzersiz defter referansları çift tahsilatı/çift iadeyi engeller. İstemciden gelen kullanıcı kimliği, fiyat, tahmin etiketi veya güven oranı parasal karara kaynak olamaz.

## Politika ve temsilci yönetimi

**Şirket Politikaları** bölümünde işlem politikasını yükleyin; iade günü, güven eşiği, ücretsiz kargo limiti ve kargo ücretini kaydedin. PDF belgeleri PdfPig ile .NET içinde ayrıştırılarak mevcut politika indeksine eklenir. Metin içermeyen taranmış PDF'ler için OCR henüz yoktur.

Metin/PDF politikaları destek cevapları içindir. Parasal kararlar bu bölümdeki açık, sayısal kurallara dayanır; serbest metin otomatik olarak parasal yetkiye çevrilmez. Mağaza sahibi bu iki alanı tutarlı tutmalıdır.

İade incelemelerinde görsel, müşteri açıklaması, model sonucu ve değerlendirme anındaki politika görüntülenir. Onay, aynı işlem içinde bakiyeye tek seferlik iade yapar. Müşteri aynı destek görüşmesinden sonucu görür. Mağaza bağlantısı ve temsilci işlemleri HelpNest sahibi oturumunu gerektirir; public widget anahtarı işlem yetkisi sağlamaz.

Genel `/widget.js` gömülebilir anonim destek bileşeni soru-cevap sunar; müşteri hesabı gerektiren araçlar şu anda yalnızca kimliği doğrulanmış yerel demo widget'ındadır. WordPress/WooCommerce vitrini ve `wp-admin` kendi uygulaması ve veritabanında çalışır; HelpNest ayrı uygulamadır.

## Mağaza platformu bağlantıları

HelpNest'in mağaza işlemleri `IStoreConnector` üzerinden platformdan ayrılmıştır. Yerel örnek mağaza (`manav_local`) tam işlem akışını kullanır. WooCommerce (`woocommerce`) bağlayıcısı gerçek WooCommerce REST API'sinden ürün arama ve stok/fiyat okumayı destekler. WordPress eklentisi anonim destek widget'ını vitrine ekler; WooCommerce müşteri oturumunu HelpNest müşterisine güvenli biçimde bağlamaz. Bu nedenle WooCommerce sipariş, adres, iade ve bakiye araçları kapalıdır.

Mağaza sahibi **Şirket Politikaları → Mağaza platformu bağlantısı** bölümünden WooCommerce adresini ve sunucu ortam değişkeninin adını kaydeder. Sunucudaki değişkenin değeri `ck_...:cs_...` biçiminde bir WooCommerce REST API anahtar çiftidir. Anahtarlar arayüze veya widget JavaScript'ine yazılmaz. Yerel gösterimde `http://127.0.0.1:...` kullanılabilir; uzak mağazada HTTPS zorunludur. **Bağlantıyı test et** ürün API'sine gerçek bir istek gönderir. Bu ayarlar yalnızca oturum açmış mağaza sahibine açıktır.

## Modeller

- `model/best.onnx`: mevcut `best.pt` dosyasından dışa aktarılan 224×224 RGB sınıflandırıcı; sınıf isimleri `best_classes.json` içindedir. Eğitim sonrası güncellemek için `python export_model.py` kullanılabilir.
- `face_detection_yunet_2023mar.onnx`: C# YuNet çıktı çözümleme ve NMS.
- `face_recognition_sface_2021dec.onnx`: beş nokta hizalama ve SFace embedding çıkarımı.

YuNet/SFace giriş ve çıktı düzenleri [OpenCV algılama uygulaması](https://github.com/opencv/opencv/blob/4.x/modules/objdetect/src/face_detect.cpp) ve [yüz doğrulama uygulaması](https://github.com/opencv/opencv/blob/4.x/modules/objdetect/src/face_recognize.cpp) ile uyumludur; çıkarım ONNX Runtime'da çalışır. Eşleştirme skoru kosinüs benzerliğidir, kalibre edilmiş kimlik olasılığı değildir. Birden fazla farklı kare istenir; bu kontrol biyometrik canlılık tespiti değildir. Gerçek kişilerin kabul/red performansı ayrıca doğrulanmalıdır.

Eksik/bozuk ürün modeli otomatik iadeye yol açmaz; uygun görseller incelemeye gider. Yüz modeli eksikse şifreyle giriş kullanılabilir. Native ONNX Runtime DLL'leri bu dağıtımda Windows x64 içindir.

## Geliştirme ve test

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
dotnet build HelpNest/HelpNest.csproj --disable-build-servers
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers
```

Testler `.test-runs` altında izole veritabanları oluşturur ve `127.0.0.1:18891` üzerinde geçici sunucu açar. Parasal karar dalları test sınıflandırıcısıyla deterministik doğrulanır; gerçek ONNX modelleri ayrıca çalıştırılır. Test sınıflandırıcısı üretim HTTP uç noktalarından seçilemez.

Güncel ImageSharp güvenlik düzeltmeleri `3.2.1` sürümündedir. Bu sürüm Debug derlemesini lisans anahtarı olmadan çalıştırır; Release derlemesi için Six Labors lisans anahtarı gerekir. Anahtarı depoya eklemeyin; uygun lisansı edinip derleme ortamında `SixLaborsLicenseKey` olarak sağlayın.

`MANAV_DB`, `HELPNEST_DB` ve `HELPNEST_MODELS_DIR` değişkenleri izolasyon veya farklı veri konumu için kullanılabilir. `local_nuget` yerel paket kaynağıdır; ilk restore için mevcut kullanıcı paket önbelleği de kullanılır. Eski FastAPI, Streamlit ve ayrı Commerce sunucusu kaldırılmıştır.

## Yerel konuşma modeli ve kural onayı

`baslat.bat` sunum akışında harici model çağrısını kapatır. Mevcut politika cevaplama, konuşma taslağı ve otomatik temsilci aktarımı çevrimdışı çalışır. Önceki Ollama sağlayıcısı kodda kalır; yeni model yaklaşımı ayrı değerlendirilecektir. Testte ayrı port kullanmak için `HELPNEST_SHOP_PORT` ayarlanabilir.

PDF yükleme sırasında çıkarılan parasal kurallar bekleyen öneri olarak saklanır. Mağaza sahibi `GET /api/policies/proposals` ile sürüm ve kaynakları inceler; `POST /api/policies/proposals/{id}/approve` ile onaylar veya `/reject` ile reddeder. Çelişkili öneride onay gövdesinde `{"acceptConflicts":true}` gerekir. Görsel analiz güven eşiği bu onayla etkinleştirilmez; ayrıca kalibre edilmelidir.
