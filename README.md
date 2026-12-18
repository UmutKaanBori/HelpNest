# HelpNest & Manavınız

HelpNest; e-ticaret mağazaları için yerel çalışan, uydurmasız (**grounded**) müşteri destek, politika bilgi tabanı, görselli iade ve canlı temsilci platformudur. Örnek mağaza vitrini (**Manavınız**), **Mağaza Yönetim** paneli ve **HelpNest** konsolu tek **C# / ASP.NET Core (.NET 10)** uygulaması içinde çalışır; ek olarak **WooCommerce** entegrasyonu ve Docker/CI desteği bulunur.

## Temel özellikler

- **Hibrit niyet yönlendirme (`IntentRouter`, `ConversationAgent`, `SlotExtractor`):** Eğitilmiş Türkçe niyet sınıflandırıcısı (`model/intent/`), kural katmanı ve isteğe bağlı yerel **NestLM** (`llama.cpp` / `Ollama`) dil modeli birlikte çalışır. Fiyat, stok, bakiye, yetki ve onay her zaman C# araçlarında (`CommerceTools`) doğrulanır.
- **Uydurmasız PDF politika bilgi tabanı (`KnowledgeService`, `KnowledgeRetrieval`, `PdfKnowledgeService`, `GroundedAnswerer`):** Mağazanın yüklediği PDF politikaları PdfPig ile parçalara ayrılıp BM25 + gömme (embedding) hibrit aramayla indekslenir.
- **PDF kural önerileri (`PolicyRuleProposalService`):** PDF'teki iade günü, kargo limiti ve kargo ücreti gibi sayısal kuralları alıntısıyla çıkarıp mağaza sahibinin onayına sunar.
- **Görselli iade ve tazelik analizi (`VisionService`, `VisionMlOps`):** Müşterinin yüklediği ürün fotoğrafı `model/best.onnx` (24 sınıf: 12 ürün × sağlam/bozulmuş) ile ONNX Runtime üzerinden analiz edilir. Yüz doğrulama (biyometrik giriş) kaldırılmıştır.
- **HelpNest Gelen Kutusu ve Mağaza Yönetim:** Temsilciye aktarılan görüşmeler en baştan değil, **yalnızca aktarılma sebebi** bildirilerek başlar; sohbet yenilenirken kaydırma konumu korunur. Mağaza Yönetim panelinden teslimat onayı, kart içi kısmi/tam para iadesi ve tamamlanmış görüşme silme yapılabilir.
- **WooCommerce bağlayıcısı (`WooCommerceConnector`, `WooCustomer`, `adapters/woocommerce-plugin/`):** Gerçek WooCommerce mağazaları için imzalı müşteri oturumu, ürün/stok/sipariş araçları ve denetim kaydı desteği sunar.
- **Defter tabanlı cüzdan (`ledger`) ve yayına hazırlık (`Operations`, `OpsApi`, `Dockerfile`):** Tüm para hareketleri tam sayı kuruş cinsinden ve `Idempotency-Key` korumasıyla tutulur; hız sınırlama, güvenlik başlıkları, KVKK belgeleri ve yük testleri mevcuttur.

## Yerel başlatma

Windows x64 ve .NET 10 SDK gereklidir.

1. **Ana uygulamayı başlatın:**
```powershell
.\baslat.bat
```

2. **Yerel NestLM dil modelini başlatın (isteğe bağlı):**
```powershell
.\pencere-2-yerel-model.bat
```

`pencere-2-yerel-model.bat`, yerel klasörde `llama-server.exe` yoksa GitHub'dan resmi `llama.cpp` Windows x64 CPU sürümünü `.test-runs/llama-cpu/` altına, temel model dosyası (`nestlm-base-Q4_K_M.gguf`) yoksa Hugging Face'ten ([UmutKaanBori/nestlm-base-gguf](https://huggingface.co/UmutKaanBori/nestlm-base-gguf)) `model/` klasörüne otomatik indirir ve `model/gguf_manifest.json` ile SHA-256 doğrulaması yapar. Eğitilmiş LoRA adaptörü (`model/nestlm-adapter-f16.gguf`) doğrudan bu repoda yer alır. Model sunucusu kapalıysa `baslat.bat` tek başına sorunsuz çalışır.

| Arayüz | Adres |
| --- | --- |
| Manavınız vitrini | [http://localhost:8000](http://localhost:8000) |
| Mağaza Yönetim paneli | [http://localhost:8000/magaza-yonetim](http://localhost:8000/magaza-yonetim) |
| HelpNest konsolu | [http://localhost:5090](http://localhost:5090) |

HelpNest konsolunda **Entegrasyonlar** bölümünden **HelpNest adresi** ve **Widget anahtarı** kopyalanarak vitrin sohbeti bağlanır.

## Modeller

| Model | Dosya | Görev | Çalışma zamanı |
| --- | --- | --- | --- |
| Ürün tazelik sınıflandırıcısı | `model/best.onnx` | 12 ürün × sağlam/bozulmuş (24 sınıf) | ONNX Runtime (CPU) |
| Türkçe niyet & cevaplanabilirlik | `model/intent/`, `model/answerability/`, `model/handoff/` | Niyet sınıflandırma, cevaplanabilirlik ve aktarım riski | C# |
| NestLM Yerel Dil Modeli (LLM) | `model/nestlm-adapter-f16.gguf` (LoRA) + [nestlm-base-Q4_K_M.gguf](https://huggingface.co/UmutKaanBori/nestlm-base-gguf) | Belirsiz Türkçe niyet yönlendirme & PDF kural önerisi | `llama.cpp` (port 8080) |

İkinci betik `nestlm-base-Q4_K_M.gguf` ve `nestlm-adapter-f16.gguf` dosyalarını proje kökünde, `model\` klasöründe veya masaüstündeki `NestLM\` klasöründe otomatik arar. LoRA adaptörü depodadır (`model/nestlm-adapter-f16.gguf`); temel model bulunamazsa betik onu Hugging Face'ten indirir. Eğitim ve dışa aktarma adımları [eğitim kılavuzundadır](llm_training/README.md).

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

Projedeki tüm dosyaların hiyerarşik kataloğu: [HelpNest_Proje_Dosya_Hiyerarsisi.pdf](output/pdf/HelpNest_Proje_Dosya_Hiyerarsisi.pdf).

Testler `.test-runs` altında ayrı veritabanları kullanır. [Yerel kabul kontrolü](YEREL_TEST.md), müşteri ve temsilci akışının elle denenmesini anlatır. Ürün görseli modelinin gerçek kullanım başarısı ayrıca ölçülmelidir.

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
