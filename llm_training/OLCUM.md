# NestLM ölçüm kılavuzu (GGUF dosyası geldiğinde)

Her adım, kodu hazır olan bir komuttur. **Dosya ve indirme kararları kullanıcıdadır.**

## 0. Önkoşullar (kullanıcıdan istenir)
1. `nestlm-base-Q4_K_M.gguf` (ve ayrıysa `nestlm-adapter-f16.gguf`) proje köküne ya da `model/` altına konur. Dosya git'e girmez.
2. llama.cpp **CUDA** sürümü: resmî kaynak <https://github.com/ggml-org/llama.cpp/releases>. Windows x64 için `llama-<sürüm>-bin-win-cuda-<cuda sürümü>-x64.zip` ile aynı sürümün `cudart-llama-bin-win-cuda-<cuda sürümü>-x64.zip` dosyası gerekir. Dosya adı, kaynak ve boyut kullanıcıya gösterilip onay alınmadan **indirilmez**. İki zip de `.test-runs\llama-cuda\` içine açılır (`llama-server.exe` ve `cudart*.dll` aynı klasörde).
3. CPU sürümü yedek olarak kalır: betik yoksa resmî CPU paketini kendisi indirir (bu bilgisayarda `.test-runs\llama-cpu\` içinde mevcut).
4. Ölçümden önce ekran kartını kullanan programlar kapatılır (`docs/sunum-bilgisayari.md`): bu bilgisayarda ölçüm sırasında GPU belleğinin 6,7 / 8,15 GB'ı başka programlarda doluydu.

## 1. Başlatma
```
pencere-2-yerel-model.bat          # NVIDIA + CUDA paketi varsa: CUDA, -ngl 99, bağlam 4096; yoksa CPU, -ngl 0, bağlam 2048
```
`model/.llm-backend` dosyasını betik yazar; `GET /health` → `llm.backend` bunu gösterir (`cuda` | `cpu` | `yok`). Port 8080 (WordPress 8090, HelpNest 5095/8010 ile çakışmaz).

## 2. Niyet sınıflandırma (aynı değerlendirme seti)
Eşik (τ) ve istem ayarları yalnızca **dev** bölümünde yapılır; test bölümü bir kez çalıştırılır.
```
# dev: τ tarama (lr güveni τ'nun altındaysa NestLM'e sorulur)
foreach τ in 0.5 0.6 0.7 0.8 0.9:
  $env:HELPNEST_LLM_TAU = τ
  dotnet run --project tests/Eval -- --split dev --engine lr+nestlm --llm http://127.0.0.1:8080 --label dev-lr+nestlm-τ
dotnet run --project tests/Eval -- --split dev --engine nestlm --llm http://127.0.0.1:8080 --label dev-nestlm
# test: seçilen τ ile bir kez
$env:HELPNEST_LLM_TAU = <seçilen>
dotnet run --project tests/Eval -- --split test --engine lr+nestlm --llm http://127.0.0.1:8080 --gate eval/results/baseline.json
dotnet run --project tests/Eval -- --split test --engine nestlm --llm http://127.0.0.1:8080
```
Kayıt: doğruluk, makro F1, **yanlış işlem** ve **injection** (ikisi 0 olmalı), gereksiz/kaçırılan aktarım, p50/p95 gecikme (CPU ve GPU ayrı: aynı komutlar `.llm-backend`'e göre), `nestlm.invalid` / `nestlm.unreachable` sayaçları (`/health` → `llm.stats`: şema dışı çıktı oranı), `nvidia-smi` ve süreç belleği. `docs/img/accuracy-latency.png` NestLM noktalarıyla yeniden üretilir.

**Bilinen risk:** NestLM `route_message` eylemleri için eğitildi (bkz. `MODEL_CARD.md`). `nestlm` motoru ilk ölçümde genel bir "niyet seç" istemiyle (`LlmIntentClassifier`) çalışır; sonuç kötüyse ikinci ölçüm eğitim biçimiyle (`ConversationAgent` istemi, eylem → niyet eşlemesi) yapılmalıdır. İkisi de rapora yazılır.

## 3. Cevabı doğallaştırma
```
$env:HELPNEST_LLM_URL = "http://127.0.0.1:8080"
dotnet run --project tests/IntegrationTests.csproj -- --rephrase-eval
```
Çıktı `ml/nestlm/rephrase-results.json` (reddedilme oranı, ret nedenleri, ek gecikme) ve `rephrase-samples.jsonl`. Korumadan geçen örneklerin tamamı elle okunup uydurma işaretlenir (**gerçek uydurma oranı**). 40 örnekte kör karşılaştırma kullanıcıya/ekipten birine iki cevap (özgün/doğallaştırılmış) karışık sırayla gösterilerek yapılır; yapılamazsa rapora "yapılmadı" yazılır.

## 4. Karar
`HELPNEST_LLM_MODE = off | cascade | rephrase | cascade+rephrase` (varsayılan **off**). Bir mod yalnızca ölçümde ana kalite kapısını (yanlış işlem 0, injection 0) geçerse **ve** p95 gecikme kabul edilebilirse (öneri: 1,5 sn altı) önerilir; karar `ml/nestlm/RAPOR.md`'ye sayılarla yazılır.

## 5. Maliyet tahmini
CPU ve GPU ölçümlerinden: `saatte işlenen mesaj ≈ 3600 / (ortalama LLM saniyesi / eşzamanlı istek)`; LLM'e giden mesaj oranı (kademeli modda τ altı oranı) ile çarpılarak mağaza başına LLM yükü çıkarılır. Tahmin olduğu rapora yazılır.
