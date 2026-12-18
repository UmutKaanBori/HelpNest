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

## Derleme ve test

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build HelpNest/HelpNest.csproj --disable-build-servers
dotnet run --project tests/IntegrationTests.csproj --disable-build-servers
```

Projedeki tüm dosyaların hiyerarşik kataloğu: [HelpNest_Proje_Dosya_Hiyerarsisi.pdf](output/pdf/HelpNest_Proje_Dosya_Hiyerarsisi.pdf).
