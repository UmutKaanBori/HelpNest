# HelpNest

HelpNest, WooCommerce mağazalarına eklenen, **yerel ve internetsiz** çalışan Türkçe müşteri destek asistanıdır. Müşterinin sorularını mağazanın kendi politika PDF'inden ve sayfalarından **kaynak göstererek** cevaplar, ürün önerir, sipariş durumunu söyler ve **fotoğraflı iadeyi** görüntü işleme modeliyle değerlendirir. Mağaza sahibine iade talepleri, içgörüler (soru eğilimi, yorum analizi, talep tahmini) ve model başarı ekranları sunar.

Proje, taze meyve-sebze satan örnek **Manavınız** mağazası (yerel WordPress + WooCommerce) üzerinde gösterilir. Bir ders projesidir; demo tamamen tek bilgisayarda, internetsiz çalışır. Ödeme gerçek değildir: müşteriler **demo bakiye** ile alışveriş yapar.

## Ne yapar?

| Kim | Özellik |
| --- | --- |
| Müşteri | Sağ alttaki **Destek** sohbeti: kargo, iade, kupon gibi sorulara politika PDF'inden ve site sayfalarından kaynaklı cevap; doğal dille ürün arama ve "yanına ne gider" önerisi; **sohbetten sipariş** ("2 kilo muz ve 2 kilo elma istiyorum" → fiyatlı sepet, "başka eklemek ister misiniz", kayıtlı adres ve onay, demo bakiyeyle ödeme); sipariş durumu; satılmayan ürün sorulursa "mağazamızda satılmıyor" cevabı. |
| Müşteri | **Fotoğraflı iade:** çürük/ezik ürünün fotoğrafı yüklenir, model doğru ürünü ve bozulmayı görürse talep beklemeden onaylanır, o ürünün sipariş satırının tamamı demo bakiyeye döner (gram hesabı yok, diğer ürünler iade edilmez). |
| Mağaza sahibi | Tek tıkla bağlanma (REST anahtarı ve webhook otomatik), politika PDF'inden kural önerileri, **Siteyi öğren**, ürün–görsel sınıfı eşleştirme, iade talepleri ekranı (fotoğraf, model önerisi, kötüye kullanım uyarısı), elle onay. |
| Mağaza sahibi | **İçgörüler:** haftalık özet, soru eğilimleri, yorum analizi (şikâyet artışı), satıştaki ürünler için talep tahmini, asistanın satış katkısı. **Modeller:** her modelin ölçülen başarısı. |
| Temsilci | HelpNest konsolunda gelen kutusu: asistanın çözemediği görüşmeler aktarılma sebebiyle gelir. |

İlke: **model önerir, karar kodda ve mağaza sahibindedir.** Fiyat, stok, yetki ve tutarlar her zaman C# tarafında doğrulanır; dil modeli cevap uydurmaz ve işlem yapmaz; yalnızca dolaylı mesajda hangi adımın açılacağını önerir.

## Mimari

```
WordPress + WooCommerce (127.0.0.1:8090)          HelpNest (ASP.NET Core, .NET 10)
  ├─ helpnest eklentisi (PHP)  ── imzalı istek ──►  ├─ Panel / API         127.0.0.1:5095
  │   sohbet widget'ı, iade formu, yönetim ekranları ├─ Sohbet: kurallar + niyet modeli + bilgi tabanı (BM25 + e5)
  └─ demo mu-plugin: demo bakiye, reklam bandı      ├─ ONNX modelleri: tazelik (görsel), talep tahmini, aktarım riski …
                                                    ├─ SQLite: helpnest.db, manav.db
                       NestLM (llama.cpp, :8080) ◄──┘ isteğe bağlı yerel dil modeli
```

| Model | Dosya | Görev |
| --- | --- | --- |
| Ürün tazelik sınıflandırıcısı | `model/best.onnx` | 12 ürün × sağlam/bozulmuş (24 sınıf), fotoğraflı iade |
| Türkçe niyet, cevaplanabilirlik, aktarım riski | `model/intent/`, `model/answerability/`, `model/handoff/` | Sohbet yönlendirme |
| Anlam araması | `model/embedding/multilingual-e5-small` (indirilir) | Politika ve site sayfalarında arama |
| Talep tahmini, öneri, yorum analizi | `model/forecast/`, `model/recommend/`, `model/reviews/` | İçgörüler |
| NestLM | `model/nestlm-adapter-f16.gguf` (LoRA) + [temel model](https://huggingface.co/UmutKaanBori/nestlm-base-gguf) | Dolaylı/belirsiz mesajlarda yedek yönlendirme (adres, iade, sipariş durumu) |

Mağazadaki 10 ürün (elma, muz, portakal, çilek, mango, domates, salatalık, dolmalık biber, havuç, patates) görsel modelin tanıdığı sınıflardan seçildi.

## Gereksinimler

- Windows 10/11 x64, PowerShell
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Python 3.10+ (demo kurulum betikleri ve model eğitimi için; `pip install -r requirements.txt`)
- İlk kurulumda internet: WordPress, WooCommerce, PHP/MySQL, e5 modeli ve NestLM temel modeli (~2,3 GB) indirilir. Sonrası internetsiz çalışır.

## Kurulum (bir kez, internet varken)

```powershell
git clone https://github.com/UmutKaanBori/HelpNest.git
cd HelpNest
powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo-kur.ps1 -Sifirla -Baglanmadan
```

Betik ayrı bir klasöre (`%USERPROFILE%\wp-helpnest`) yerel PHP, MySQL, WordPress ve WooCommerce kurar; Manavınız mağazasını (10 ürün, gerçek fotoğraflar, sayfalar, kuponlar, demo bakiye, 5 müşteri, 12 aylık **sentetik** sipariş geçmişi ve yorumlar) hazırlar. `-Baglanmadan` ile HelpNest'e bağlanmaz: bağlanma adımları aşağıdaki gibi elle yapılır. Tüm adımları betikle yapmak için bu bayrağı vermeyin.

İsteğe bağlı: bu "bağlanmamış" hâli kaydedin, her denemeden sonra geri dönün.

```powershell
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -Kaydet
powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -GeriYukle
```

## Çalıştırma

Proje klasöründe **`baslat.bat`** dosyasına çift tıklayın. Sırayla NestLM'i (ayrı pencerede, 8080), yerel WordPress'i (8090) ve HelpNest'i (5095) açar, NestLM'i ısıtır ve mağaza ile paneli tarayıcıda açar. NestLM zaten açıksa yeniden başlatmaz; açılamazsa HelpNest dil modelsiz çalışmaya devam eder. İlk sohbet sorusundan önce ~30 sn bekleyin.

Kapatmak için `baslat.bat durdur` (HelpNest ve WordPress durur), NestLM penceresini de kapatın.

Parçaları ayrı ayrı başlatmak isterseniz: `pencere-2-yerel-model.bat` (NestLM), `tools\wp-dev\baslat.ps1` (WordPress), `tools\wp-dev\demo\helpnest-baslat.ps1` (HelpNest).

| Ne | Adres |
| --- | --- |
| Mağaza (müşteri) | http://127.0.0.1:8090 |
| WordPress yönetimi | http://127.0.0.1:8090/wp-admin/ |
| HelpNest paneli | http://127.0.0.1:5095 |

Demo hesapları (yalnızca bu bilgisayardaki internetsiz demo içindir; `demo-kur.ps1 -RastgeleSifre` rastgele üretir, liste git dışındaki `.test-runs\wp-demo-hesaplar.txt` dosyasındadır):

| Hesap | Kullanıcı adı | Şifre |
| --- | --- | --- |
| WordPress yöneticisi (mağaza sahibi) | `admin` | `admin123` |
| Müşteriler | `musteri1` … `musteri5` | `musteri123` |
| HelpNest mağaza sahibi (bağlanırken kayıt olunur) | `manav` | `manav123` |

Mağazada e-postasız müşteri kaydı da açıktır. Kuponlar: `HOSGELDIN25`, `KAL30`; kargo 49,90 TL, 250 TL üzeri ücretsiz.

## HelpNest'i mağazaya bağlama (adım adım)

1. **WordPress yönetimi → HelpNest → Kurulum:** HelpNest adresini (`http://127.0.0.1:5095`) ve işlem seviyesini (iade için `return_request`) seçip **HelpNest'e bağlan**'a basın.
2. **Kayıt ol ve onayla:** Açılan HelpNest sayfasında mağaza sahibi hesabı açın (ör. `manav` / `manav123`) ve izin ekranında **Onayla**. Anahtarlar, REST erişimi ve sipariş webhook'u kendiliğinden kurulur.
3. **Politika PDF'i:** [`output/pdf/Manaviniz_Magaza_Politikasi.pdf`](output/pdf/Manaviniz_Magaza_Politikasi.pdf) dosyasını yükleyin, önerilen kuralları (iade süresi, kargo ücreti, ücretsiz kargo sınırı) onaylayın.
4. **Widget:** karşılama mesajını yazıp **Widget'ı mağazada göster**'i işaretleyin.
5. **Ürün sınıfları:** ürünlerin görsel model sınıflarını (önerilenler dolu gelir) kontrol edip kaydedin. Fotoğraflı iadede otomatik onay bunu kullanır.
6. **Siteyi öğren:** asistan kargo, iade, SSS, iletişim gibi mağaza sayfalarını ve ürünleri okur (blog yazıları, tarifler alınmaz).

Sonra müşteri olarak deneyin: "2 kilo muz ve 2 kilo elma istiyorum" → "yok" → "evet" (sohbetten sipariş), "kargo ücreti ne kadar", "iade süresi kaç gün", "kupon var mı", "hangi ürünleriniz var", "domatesler ezik geldi" (fotoğraflı iade). İçgörüler ilk açılışta birkaç saniye sürebilir; sunumdan önce bir kez açın. Aynı fotoğraf ikinci kez otomatik onaylanmaz (kötüye kullanım koruması), her denemede yeni bir fotoğraf kullanın.

Ayrıntılı kullanım: [`KULLANIM-KILAVUZU.md`](KULLANIM-KILAVUZU.md) · Sunum akışı: [`docs/sunum-senaryosu.md`](docs/sunum-senaryosu.md)

## Testler

```powershell
dotnet build HelpNest/HelpNest.csproj --disable-build-servers
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers                   # entegrasyon testleri
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --smoke        # tam sunucu duman testi
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers -- --isolation    # mağazalar arası izolasyon
dotnet run --project tests/Eval -- --split test --engine lr --gate eval/results/baseline.json # niyet değerlendirmesi + kalite kapısı
php tests/php/plugin-tests.php                                                                # WordPress eklentisi testleri
```

GitHub Actions (`.github/workflows/ci.yml`) her PR'da derleme, testler, değerlendirme, Linux/Docker ve eklenti kontrollerini çalıştırır. Yalnızca Debug derlemesi kullanılır (ImageSharp, Release derlemesinde lisans anahtarı ister). İzolasyon testinde sunucu ve test aynı `HELPNEST_RATE_AUTH` değeriyle çalışmalıdır.

## Klasörler

| Klasör | İçerik |
| --- | --- |
| [`HelpNest/`](HelpNest/) | ASP.NET Core uygulaması: API uçları (`Endpoints/`), sohbet ve bilgi tabanı, WooCommerce bağlayıcısı, iade, içgörüler, ONNX çıkarımı, panel arayüzü (`wwwroot/`) |
| [`adapters/woocommerce-plugin/`](adapters/woocommerce-plugin/) | WordPress eklentisi `helpnest/` (1.0) ve eski `helpnest-connector/` (0.2, ayar taşıma ve uyum testi için) |
| [`tools/wp-dev/`](tools/wp-dev/) | Yerel WordPress kurulum, başlatma, demo mağaza (`demo/`: mu-plugin, sayfalar, fotoğraflar) ve sunum durumu betikleri |
| [`model/`](model/) | Eğitilmiş modeller ve kayıt defteri (`registry.json`) |
| [`ml/`](ml/) | Model eğitimi, veri kartları ve ölçüm raporları (her alt klasörde `RAPOR.md` / `MODEL_CARD.md`) |
| [`llm_training/`](llm_training/) | NestLM (Qwen3-4B QLoRA) Colab eğitimi ve GGUF dışa aktarma |
| [`eval/`](eval/) | Değerlendirme veri setleri ve sonuçları |
| [`tests/`](tests/) | Entegrasyon, duman, izolasyon, eklenti ve uçtan uca WordPress testleri |
| [`docs/`](docs/) | Sunum senaryosu, güvenlik, KVKK, kimlik ve izolasyon, yedekleme, yük testi belgeleri |
| [`output/pdf/`](output/pdf/) | Örnek mağaza politika PDF'i |
| `local_nuget/` | Depoya gömülü NuGet paketleri (internetsiz derleme için) |

Model karşılaştırma deneyi: [`docs/deney-raporu.md`](docs/deney-raporu.md).

## Sınırlar

- Siparişler, yorumlar ve sohbet geçmişi **sentetiktir**; modellerin gerçek mağaza başarısı ayrıca ölçülmelidir.
- Görsel model yalnızca 12 ürünü tanır; diğer ürünlerde iade kararı mağaza sahibine kalır.
- Ödeme demo bakiyedir; gerçek ödeme altyapısı yoktur. HelpNest para hareketi yapmaz, demo mağazadaki bakiye iadesi WordPress tarafında yapılır.
- Kurulum betikleri geliştirme bilgisayarında denendi; farklı, temiz bir makinede ayrıca denenmelidir.

## Teknik kaynaklar

- [ASP.NET Core](https://learn.microsoft.com/aspnet/core), [ONNX Runtime C# API](https://onnxruntime.ai/docs/get-started/with-csharp.html), [PdfPig](https://github.com/UglyToad/PdfPig), [SQLite](https://www.sqlite.org/)
- [WooCommerce REST API](https://developer.woocommerce.com/docs/apis/rest-api/), [WordPress eklenti el kitabı](https://developer.wordpress.org/plugins/)
- [Qwen3-4B-Instruct-2507](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507), [llama.cpp sunucusu](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md), [multilingual-e5-small](https://huggingface.co/intfloat/multilingual-e5-small)
- Ürün fotoğrafları: Wikimedia Commons (CC BY-SA), kaynaklar [`tools/wp-dev/demo/fotograflar/KAYNAKLAR.md`](tools/wp-dev/demo/fotograflar/KAYNAKLAR.md)
