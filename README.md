# HelpNest

**HelpNest**, e-ticaret mağazaları için geliştirilen, mağaza politikalarını ve müşteri işlemlerini aynı destek görüşmesinde birleştiren bir müşteri destek sistemidir. Müşteri NestAI widget'ında doğal Türkçe ile isteğini anlatır; sistem mağazanın kayıtlarını ve politikalarını kontrol eder, yetkili işlemleri yürütür veya gerekli durumda görüşmeyi temsilciye aktarır.

Projenin amacı, müşteriyi ayrı sipariş, iade ve destek ekranları arasında dolaştırmadan sorunu çözmek; mağaza sahibine de hangi kuralın, kaydın ve işlemin kullanıldığını gösterebilmektir.

## Nasıl çalışır?

```mermaid
flowchart LR
    M[Müşteri] --> W[Mağaza widget'ı]
    W --> A[NestAI · konuşma durumu]
    A --> P[Mağazaya özel politika indeksi]
    A --> T[C# işlem araçları]
    T --> S[Mağaza bağlayıcısı]
    A --> H[Temsilciye aktarım]
    H --> Y[Mağaza yönetim paneli]
    Y --> W
```

- **Müşteri:** “İki kilo mus istiyom” gibi yazım hatalı sipariş isteği, miktar düzeltmesi, görselli iade, sipariş iptali veya adres değişikliği için sohbeti kullanır. Açık ürün ve miktar istekleri yerel modeli beklemeden katalogla eşleştirilir. Sipariş ve adres değişikliği müşteri onayı olmadan tamamlanmaz.
- **NestAI:** Kısa konuşma durumunu, ilgili mağaza verisini ve gerektiğinde yerel dil modelini kullanır. Model yalnızca niyet ve araç parametresi önerir; fiyat, stok, sahiplik, politika uygunluğu ve para hareketi C# servislerinde doğrulanır.
- **Temsilci:** Belirsiz görsel, çözülemeyen sorun veya açık insan desteği talebinde görüşmenin geçmişini ve işlem bağlamını devralır. Panelden yanıt verdiğinde müşteri aynı widget'ta mesajı görür ve NestAI o görüşmede durur.
- **Mağaza sahibi:** Politika PDF'ini yükler, kaynak cümleleriyle çıkarılan kuralları inceler, sayısal işlem kurallarını onaylar, siparişleri ve iadeleri yönetir.

## Yalnızca sohbet eden bir widget'tan farkı

| Alan | HelpNest yaklaşımı |
| --- | --- |
| Sohbetten işlem | Sipariş taslağı, fiyat teklifi, adres, iptal ve görselli iade aynı konuşma durumunda ilerler. İşlem seçimi menüsü zorunlu değildir. |
| Mağaza politikası | Yüklenen PDF mağazaya özel parçalara ayrılır. Yanıtlar ilgili parçalardan oluşturulur; çıkarılan sayısal kurallar mağaza sahibi onayını bekler. |
| Parasal güvenlik | Dil modeli bakiye değiştiremez. Yetkili araçlar güncel kayıtları yeniden kontrol eder; para hareketleri kuruş cinsinden işlem defterine yazılır. |
| İnsan desteği | Aktarım nedeni, müşteri mesajları ve sipariş bağlamı temsilciye geçer. Yanıt müşterinin mevcut görüşmesine döner. |
| Çevrimdışı sunum | Yerel mağaza, HelpNest API'si, PDF indeksi ve görsel çıkarımı aynı bilgisayarda çalışabilir. Yerel dil modeli erişilemezse güvenli akış sürer. |
| Platform sınırı | Yerel demo tam işlem akışını gösterir. WooCommerce bağlantısının bugün desteklediği işlemler ayrıca ve açıkça belirtilir. |

Bu tablo mimari farkları anlatır; diğer ürünlerin tüm sürümleri için bir özellik karşılaştırması değildir.

## Temel özellikler

- **Sipariş:** Ürün ve miktar toplanır, stok/fiyat ile kargo tutarı yeniden hesaplanır, ücretsiz kargoya kalan tutar ve isteğe bağlı ürün önerileri gösterilir. Son toplam müşteri tarafından onaylanınca sipariş oluşturulur ve tutar bakiyeden düşülür. Yetersiz bakiye işlem öncesinde bildirilir.
- **İade:** Müşteri her ürün kalemi için ayrı fotoğraf ve açıklama yükler. Sipariş sahipliği, tarih, ödeme, mağaza politikası ve görüntü analizi birlikte değerlendirilir. Yüksek güvenle farklı ürün tanınırsa talep reddedilir; belirsiz durum temsilciye gider. Demo mağazada kalite bildirimi 48 saat, ücretsiz kargo eşiği 250 TL'dir.
- **İptal ve adres:** Bekleyen iade veya uygun sipariş iptal edilebilir. Siparişin ve bakiyenin durumu birlikte güncellenir. Adres değişikliği için ilgili siparişin durumu kontrol edilir.
- **Yönetim paneli:** Görüşme yanıtlama, sipariş tarih/saat ve kalemlerini görme, teslimatı onaylama, iadeleri inceleme ve yetkili para iadesi işlemleri bulunur. Yerel demoda sipariş beş saniye sonra hazırlanmış görünür; teslimat panelden onaylanır.
- **Konuşma hafızası:** Sepet, eksik bilgi, bekleyen onay ve işlem sonucu görüşme bazında saklanır. Müşteri fikrini değiştirdiğinde eski onay geçersiz olur.

## Politika PDF'i ve RAG

Mağaza sahibi HelpNest hesabını oluşturduktan hemen sonra, entegrasyon anahtarı açılmadan önce metin içeren politika PDF'ini yükler. Sonraki sürümleri **HelpNest yönetimi → Politikalar** bölümünden yükleyebilir:

1. .NET servisi PDF metnini çıkarır ve mağazaya özel bilgi parçaları olarak indeksler.
2. İade süresi ve kargo tutarları gibi açık kurallar ile iptal, adres ve görsel koşullarına ait kaynak cümleleri öneri ekranında görünür. Yerel model kısa sürede yanıt vermezse bu adım yine tamamlanır.
3. Mağaza sahibi öneriyi inceler. **Yalnızca onaylanan sayısal kurallar** işlem politikasına aktarılır. Metinsel koşullar destek yanıtları için bilgi tabanında kalır.
4. Belgede yazan görsel güven eşiği tek başına kalibre edilmiş bir model eşiği sayılmaz ve otomatik etkinleştirilmez.

Belgeler sürümlenir; yeni PDF eski bekleyen önerinin onaylanmasını engeller. Modelden gelen alıntı PDF metninde doğrulanmadan parasal kural olarak kullanılmaz. Taranmış, seçilebilir metni olmayan PDF'ler için OCR henüz yoktur.

## Teknoloji ve yöntemler

| Katman | Kullanılan teknoloji ve rolü |
| --- | --- |
| Backend | **C# / ASP.NET Core (.NET 10):** API, konuşma orkestrasyonu, işlem araçları, PDF ve widget servisleri. |
| Veri | **SQLite:** mağaza, görüşme, sipariş, iade, politika ve bakiye kayıtları. Para hareketleri kuruş cinsinden `ledger` tablosundadır. |
| Arayüz | **HTML, CSS, JavaScript:** müşteri vitrini, yönetim paneli ve gömülebilir widget. |
| Politika arama | **PdfPig + mağaza bazlı metin parçaları/TF-IDF vektörleri:** ilgili PDF bölümünü bulma ve kaynaklı yanıt. |
| Yerel dil modeli | `ILLMProvider` üzerinden **Ollama** veya **llama.cpp**. Model yapılandırılabilir; model kapalıysa katalog, politika ve temsilci akışı devam eder. |
| Görüntü ve yüz çıkarımı | **ONNX Runtime (C#):** ürün görseli sınıflandırması; YuNet yüz algılama ve SFace embedding çıkarımı. |
| Model geliştirme | **Qwen3-4B-Instruct-2507 + QLoRA:** Colab'daki Python betikleri yalnızca eğitim/dışa aktarma içindir. Uygulamanın işlem backend'i Python servisine bağlı değildir. |
| WooCommerce eklentisi | WordPress'e kurulan küçük **PHP/JavaScript** adaptörü; HelpNest'in .NET servisinden ayrıdır. |

NestLM, Qwen temel modelinin HelpNest konuşma örnekleriyle özelleştirilmiş yerel kullanım biçimidir. Her mağaza için ayrı model eğitilmez; mağazalar kendi politika indeksleriyle ayrılır. Eğitim verisi ve Colab adımları [NestLM eğitim kılavuzunda](llm_training/README.md) bulunur. Eğitimdeki pilot test sonucu gerçek müşteri performansı veya yanıt süresi garantisi değildir.

### Veri kaynakları

- Demo ürünleri ve işlemleri yerel mağaza veritabanından gelir; WooCommerce bağlandığında ürün, fiyat ve stok bilgisi onun REST API'sinden okunur.
- Politika yanıtlarının kaynağı mağaza sahibinin yüklediği PDF ve mağaza için kaydedilen politika metinleridir. Bir mağazanın belgeleri başka mağazanın sohbetine aktarılmaz.
- NestLM'in pilot yönlendirme örnekleri [`build_dataset.py`](llm_training/build_dataset.py) ile üretilen, kişisel müşteri verisi içermeyen Türkçe senaryolardır.
- Ürün görseli ve yüz çıkarımında depodaki ONNX dosyaları kullanılır. Ürün modelinin eğitim veri kaynağı bu depoda ayrıntılı belgelenmediği için canlı kullanımdan önce veri kökeni ve doğruluk ayrıca incelenmelidir.

## Mağaza entegrasyonunun mevcut kapsamı

| Bağlantı | Bugünkü durum |
| --- | --- |
| **Manavınız yerel demo** | Kimliği doğrulanmış müşteri widget'ı ile sipariş, iade, adres, bakiye ve temsilci akışları çalışır. Demo cüzdanı gerçek ödeme sistemi değildir. |
| **WooCommerce** | WordPress eklentisi anonim destek widget'ını mağaza vitrinine ekler. C# bağlayıcı REST API üzerinden ürün arama, fiyat ve stok okur. WooCommerce müşterisinin oturumu HelpNest hesabına bağlanmadığı için bu bağlantıda sipariş, iade, adres ve ödeme araçları açık değildir. |
| **Özel REST adaptörü** | `IStoreConnector` sözleşmesi ve `custom_rest` backend adaptörü vardır. Gerçek mağazanın API sözleşmesi, müşteri kimliği ve işlem yetkileri doğrulanmadan tam ticaret desteği varsayılmaz. |

WooCommerce kurulumu için [ayrı bağlantı kılavuzunu](adapters/woocommerce-plugin/README.md) izleyin. WordPress çekirdeği, WooCommerce kurulumu ve mağaza veritabanı bu depoya eklenmez. HelpNest, mağaza vitrini ve WordPress yönetimi ayrı uygulamalar olarak çalışır.

## Yerel başlatma

Windows x64 ve .NET 10 SDK gereklidir. İlk kurulumda paketler hazır değilse internet bağlantısıyla `dotnet restore HelpNest/HelpNest.csproj` çalıştırın. Ardından:

İki PowerShell penceresinde sırasıyla çalıştırın:

```powershell
.\baslat.bat
```

```powershell
.\pencere-2-yerel-model.bat
```

İkinci betik `llama-server.exe` dosyasını yerel klasörde bulamazsa GitHub'daki resmi `llama.cpp` Windows x64 CPU sürümünden `.test-runs/llama-cpu/` altına otomatik indirir. Depoda tutulmayan GGUF dosyaları hazır değilse ilk betik tek başına çalışır; sohbet mevcut kural ve politika yanıtlarına düşer.

| Arayüz | Adres |
| --- | --- |
| Manavınız vitrini | [http://localhost:8000](http://localhost:8000) |
| Yerel mağaza yönetimi | [http://localhost:8000/magaza-yonetim](http://localhost:8000/magaza-yonetim) |
| HelpNest yönetimi | [http://localhost:5090](http://localhost:5090) |

Bu üç adres yerel demoda aynı .NET uygulamasının farklı arayüzleridir. Müşteri görüşmeleri, sipariş iptali, adres düzeltmesi, para iadesi, teslimat onayı ve iade incelemesi mağaza yönetim panelindedir. HelpNest arayüzü widget, politika, model ve yetkili ayarlarını yönetir. Mağaza yönetimindeki **Widget entegrasyonu** sayfasına HelpNest adresini (`http://127.0.0.1:5090`) ve HelpNest mağaza ayarlarından aldığınız widget anahtarını girip gösterimi açın. Panel anahtarı HelpNest sunucusunda doğrular; bağlantı artık mağaza açılışında kendiliğinden kurulmaz. Mağaza yönetimi giriş ekranı olmadan açılır; geçici oturum yalnızca aynı bilgisayardaki yerel mağaza portundan alınır. Bu kolaylık gerçek bir internet mağazasının yönetici kimlik doğrulaması yerine geçmez.

HelpNest genel bakışındaki görüşme sayıları mağaza bazlı kayıtlı sohbetlerden hesaplanır. “NestAI ile çözüldü” yalnızca müşteri tarafından çözüldü olarak işaretlenen ve temsilci müdahalesi bulunmayan görüşmeleri sayar. Temsilciye aktarılan görüşmeler kapatılsa bile aktarım toplamında kalır. Olumlu değerlendirme yüzdesi, puan veren müşteriler arasındaki 4–5 puan oranıdır; puan yoksa sonuç gösterilmez. Bu metrikler gerçek kullanım olaylarını ölçer, yanıtların nesnel doğruluğunu tek başına kanıtlamaz.

PDF yükleme metni mağazaya özel bilgi parçalarına ayırıp indeksler; çıkarılan parasal kurallar mağaza sahibinin onayını bekler. Politika ve SSS metinlerinden eğitilen küçük sınıflandırıcı, yerel NestLM dil modeli değildir. NestLM açıkken yerel mağazanın kimliği doğrulanmış widget'ında belirsiz işlem niyetlerini yönlendirmeye yardımcı olur. WooCommerce'e gömülen anonim widget bugün katalog ve PDF bilgi tabanını kullanır; bu akışta NestLM ile işlem planlaması yapılmaz.

İkinci betik `nestlm-base-Q4_K_M.gguf` ve `nestlm-adapter-f16.gguf` dosyalarını proje kökünde, `model\` klasöründe veya masaüstündeki `NestLM\` klasöründe otomatik arar. Model dosyaları boyutları nedeniyle Git'e eklenmez; Drive dışa aktarma adımları [eğitim kılavuzundadır](llm_training/README.md).

## WooCommerce eklentisi ve demo site
HelpNest ayrıca taze gıda mağazaları için bir **WooCommerce asistanı** olarak çalışır: WordPress eklentisi (`adapters/woocommerce-plugin/helpnest/`, PHP, ince) imzalı bir kanalla HelpNest'e bağlanır. Site içeriğini öğrenir, ürün arar ve önerir, fotoğraflı iade talebini mağaza sahibine öneriyle iletir, içgörüler (soru eğilimi, yorum analizi, talep tahmini) üretir. Model önerir; karar C#'ta ve mağaza sahibindedir. HelpNest para hareketi yapmaz, WooCommerce iade API'sini çağırmaz. Ayrıntılı rapor: [`RAPOR-EKLENTI.md`](RAPOR-EKLENTI.md).
**Eklenti kurulumu (gerçek site):** `adapters/woocommerce-plugin/helpnest/` klasörünü `wp-content/plugins/` altına kopyalayıp etkinleştirin; HelpNest → Kurulum ekranında "HelpNest'e bağlan"a tıklayın, ardından "Siteyi öğren"i çalıştırın. Ayrıntı: [`adapters/woocommerce-plugin/README.md`](adapters/woocommerce-plugin/README.md).
**Demo siteyi tek komutla kurmak** (Windows; yerel PHP ve MySQL'i `tools/wp-dev/` betikleri kurar, mevcut WordPress'inize dokunmaz, ayrı klasör ve veritabanı kullanır):
```powershell
powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo-kur.ps1 -Sifirla
```
Betik temiz WordPress + WooCommerce kurar, 46 ürün, sayfa, 5 demo müşteri, 12 aylık **sentetik** sipariş ve yorum aktarır, HelpNest'i bağlar, siteyi öğrenir ve modelleri eğitir (ölçülen süre 279,6 sn). Hesap şifreleri git dışındaki `.test-runs/wp-demo-hesaplar.txt` dosyasına yazılır. Sunum akışı: [`docs/sunum-senaryosu.md`](docs/sunum-senaryosu.md). Kurulum betiğinin tamamı bu geliştirme bilgisayarında denendi; başka, temiz bir makinede **denenmedi**.
**Testler:**
```powershell
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers              # entegrasyon (418 doğrulama)
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --smoke   # tam sunucu duman testi
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --isolation # mağaza izolasyonu (207 denetim)
dotnet run --project tests/Eval -- --split test --engine lr --gate eval/results/baseline.json  # ana değerlendirme ve kalite kapısı
php tests/php/plugin-tests.php                                                           # eklenti testleri (19)
.venv\Scripts\python.exe tests\wp-e2e\prova.py                                           # yerel WordPress uçtan uca sunum provası
```
İzolasyon testi için sunucu ile test aynı `HELPNEST_RATE_AUTH` değeriyle çalışmalıdır. Eski "Manavınız" mağazası (`frontend_web/`) WooCommerce dışı platform bağlayıcı örneği olarak durur.
## Test ve sınırlar

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build HelpNest/HelpNest.csproj --disable-build-servers
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers
```

Testler `.test-runs` altında ayrı veritabanları kullanır. [Yerel kabul kontrolü](YEREL_TEST.md), müşteri ve temsilci akışının elle denenmesini anlatır. Ürün görseli ve yüz modellerinin gerçek kullanım başarısı ayrıca ölçülmelidir; yüz eşleştirmesi canlılık tespiti değildir.

Canlı ortam için özellikle müşteri kimliği eşleme, yönetici oturumu, ödeme altyapısı, görsel güven eşiğinin kalibrasyonu ve platforma özel işlem izinleri tamamlanmalıdır. ImageSharp'ın mevcut sürümü Debug derlemesini lisans anahtarı olmadan çalıştırır; Release derlemesinin lisans koşulları ayrıca karşılanmalıdır.

## Kod haritası

- [`HelpNest/`](HelpNest/) — .NET API, agent, politika, bağlayıcılar ve ONNX çıkarımı.
- [`frontend_web/`](frontend_web/) — eski "Manavınız" demo mağazası ve yönetim paneli. Silinmedi; geliştirme ve test için ve **WooCommerce dışı bir platformun bağlayıcı örneği** olarak kalır. Sunum ve pilot için asıl site gerçek WooCommerce demo sitesidir (sonraki madde).
- [`tools/wp-dev/`](tools/wp-dev/) — yerel WordPress + WooCommerce demo sitesi: `demo-kur.ps1` tek komutla siteyi kurar, ürün/sayfa/hesap/sentetik sipariş içe aktarır, HelpNest'i bağlar ve modelleri eğitir (yaklaşık 4,7 dk). Sunum akışı: [`docs/sunum-senaryosu.md`](docs/sunum-senaryosu.md).
- [`adapters/woocommerce-plugin/`](adapters/woocommerce-plugin/) — WordPress/WooCommerce widget adaptörü.
- [`llm_training/`](llm_training/) — Colab eğitimi, değerlendirme ve GGUF dışa aktarma.
- [`tests/`](tests/) — işlem ve tam uygulama senaryoları.

## Teknik kaynaklar

Bu bağlantılar kullanılan teknoloji ve yöntemlerin resmi belgeleridir; HelpNest'e özgü iş kuralları bu depodaki C# kodunda tanımlıdır.

- [ASP.NET Core belgeleri](https://learn.microsoft.com/aspnet/core) ve [ONNX Runtime C# API](https://onnxruntime.ai/docs/get-started/with-csharp.html)
- [PdfPig projesi](https://github.com/UglyToad/PdfPig) ve [SQLite işlemleri](https://www.sqlite.org/lang_transaction.html)
- [Qwen3-4B-Instruct-2507 model kartı](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507), [Hugging Face QLoRA açıklaması](https://huggingface.co/docs/transformers/main/quantization/finetune) ve [llama.cpp sunucu belgeleri](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md)
- [WooCommerce REST API](https://developer.woocommerce.com/docs/apis/rest-api/) ve [kimlik doğrulama belgeleri](https://developer.woocommerce.com/docs/apis/rest-api/authentication/)
- [OpenCV YuNet uygulaması](https://github.com/opencv/opencv/blob/4.x/modules/objdetect/src/face_detect.cpp) ve [SFace uygulaması](https://github.com/opencv/opencv/blob/4.x/modules/objdetect/src/face_recognize.cpp)
