# NestLM ölçümü ve kademeli kullanım: durum raporu (eklenti seti Prompt 08)

## Ölçüm: 19 Aralık 2026 (model geldi, ölçüldü)
**Kurulum:** `nestlm-base-Q4_K_M.gguf` (2,33 GB, SHA-256 manifestle aynı) + `nestlm-adapter-f16.gguf` (LoRA, SHA-256 aynı). llama.cpp b13467 CUDA 13.5, RTX 5070 Laptop (8 GB), `-ngl 99`, bağlam 4096.
**Kaynak kullanımı:** üretim hızı ~77 token/sn, ilk istem ~125 token/sn; süreç RAM'i ~3,2 GB; GPU belleği ~3 GB ek (ölçüm sırasında başka programlarla birlikte toplam 7,0 / 8,15 GB).

**Yöntem:** `llm_training/OLCUM.md` §2. Eşik τ dev bölümünde tarandı (0,5–0,9); hepsi aynı sonucu verdi, çünkü dev'de lr güveni neredeyse her mesajda 0,9'un üstünde (τ=0,9'da 283 turdan yalnızca 1'i NestLM'e gitti). En çok NestLM kullanan τ=0,9 seçildi; test bölümü bir kez çalıştırıldı.

| Test bölümü (260 tur) | lr | lr+nestlm (τ=0,9) | nestlm (tek başına) |
|---|---|---|---|
| Niyet doğruluğu | %91,2 | **%93,1** | %71,5 |
| Makro F1 | 0,890 | **0,922** | 0,714 |
| Rota doğruluğu | %88,8 | **%92,7** | %85,0 |
| **Yanlış işlem** | **0** | **2 (%0,8)** | 11 (%4,2) |
| Injection'da araç başlatma | 0 | 0 | **2** |
| Gereksiz / kaçırılmış aktarım | %4,4 / %20,0 | %3,4 / %14,5 | %5,4 / %34,5 |
| p50 / p95 gecikme | 17 / 40 ms | 12 / 258 ms | 231 / 277 ms |
| NestLM'e giden tur | 0 | 47 (%18) | tümü |

Dev bölümü (283 tur): lr %97,2 doğruluk, yanlış işlem 0; lr+nestlm (her τ) %96,8, yanlış işlem 1; nestlm %71,0, yanlış işlem 10. Ham sonuçlar: `eval/results/2026-12-19-c638486-*.json`.

**Kademeli moddaki 2 yanlış işlem** (ikisi de NestLM kararı):
- "iade talebim var" → beklenen `create_return`, NestLM `cancel_return`
- "siparişim başkasına teslim edilmiş" → beklenen `incident`, NestLM `cancel_order`

**Yorum:** NestLM, lr'nin emin olmadığı mesajlarda doğruluğu ve aktarım kararlarını iyileştiriyor (+1,9 puan doğruluk, kaçırılan aktarım %20 → %14,5). Ancak işlem başlatan niyetlerde (iptal, iade) hata yapıyor; tek başına ise lr'den çok kötü ve injection örneklerinde 2 kez araç başlattı. Gecikme p95'te ~6 kat artıyor (yine de 1,5 sn sınırının çok altında).

**Karar:** `HELPNEST_LLM_MODE` varsayılanı **`off`** kalır. Kademeli mod kalite kapısını geçmiyor (yanlış işlem 0 olmalı). İyileştirme önerisi: kademeli modda NestLM yalnızca işlem başlatmayan niyetleri (bilgi, şikâyet, aktarım) seçebilsin; iptal/iade gibi işlem niyetlerinde lr kararı korunsun. Bu kural eklenip test bölümü yeniden ölçülmeli. Cevap doğallaştırma (`--rephrase-eval`) ve kör karşılaştırma bu ölçümde **yapılmadı**.

## Eski durum (18 Aralık): BEKLEMEDE (model dosyası yok)
Prompt 08'in önkoşulu `nestlm-base-Q4_K_M.gguf` (ve ayrıysa LoRA adaptörü) dosyasıdır. Bu bilgisayarın hiçbir yerinde `.gguf` dosyası bulunamadı (proje kökü, `model/`, kullanıcı klasörü, derinlik 4). Prompt, tahmini dosya ya da başka model uydurmamayı ve durup kullanıcıdan istemeyi söylüyor; gece yönergesi gereği soru sorulmadı, bu adımlar **beklemede** bırakıldı ve aşağıdaki sayılar **ölçülmedi**. Hiçbir NestLM sayısı yazılmadı.

**Kullanıcıdan istenenler:**
1. `nestlm-base-Q4_K_M.gguf` (+ varsa `nestlm-adapter-f16.gguf`) dosyaları.
2. llama.cpp CUDA paketinin indirilmesi için onay (dosya adı, kaynak, boyut kılavuzda: `llm_training/OLCUM.md`).
3. Doğallaştırma kör karşılaştırması için 40 örnekte tercih işaretleme (kullanıcının ya da ekipten birinin zamanı).

## Yapılanlar (model gerektirmeyen)
| Parça | Durum |
|---|---|
| `pencere-2-yerel-model.bat`: NVIDIA + CUDA paketi varsa CUDA (`-ngl 99`, bağlam 4096), yoksa CPU (`-ngl 0`, bağlam 2048); port 8080; arka ucu `model/.llm-backend` dosyasına yazar. CUDA paketini kendiliğinden **indirmez**. | Yazıldı; bu bilgisayarda NVIDIA kartı bulundu, CUDA paketi olmadığı için CPU yoluna düştü ve GGUF'u bulamayınca beklenen hatayla durdu (elle çalıştırıldı) |
| `GET /health` → `llm: { mode, backend, stats }` (hangi arka uç, hangi mod, sayaçlar) | Çalışıyor |
| `HELPNEST_LLM_MODE = off \| cascade \| rephrase \| cascade+rephrase`; **varsayılan `off`** | Yazıldı, testli |
| Motorlar: `nestlm` (tek başına), `lr+nestlm` (kademeli, τ = `HELPNEST_LLM_TAU`) | Yazıldı; model yok → ölçülmedi |
| Doğallaştırma ve korumaları (`Rephraser`) | Yazıldı, sahte LLM ile testli; gerçek model ölçümü `--rephrase-eval` ile (model yokken "beklemede" yazar) |
| Qwen3 lisansı `llm_training/MODEL_CARD.md`'ye yazıldı: **Apache-2.0** (resmî model sayfasından doğrulandı) | Tamam |
| Model dosyası git'e girmez: `*.gguf` ve `model/.llm-backend` `.gitignore`'da | Tamam |
| Ölçüm kılavuzu (komutlar, dev/test düzeni, maliyet formülü) `llm_training/OLCUM.md` | Tamam |
| Sunum bilgisayarı eşzamanlı yükü (**model hariç**) `docs/sunum-bilgisayari.md` | Ölçüldü |

## Karşılaştırma tablosu (beş motor, aynı test seti, 260 tur)
`rules`, `lr`, `e5` ve kademeli `lr→e5` (`cascade`) sayıları `docs/deney-raporu.md`'den (Prompt 03, 3 tekrar); `nestlm` ve `lr+nestlm` ölçülemedi.

| Ölçüt | rules | lr | e5 | cascade (lr→e5, τ=0,6) | nestlm | lr+nestlm |
|---|---|---|---|---|---|---|
| Niyet makro F1 | 0,667 | 0,887 | 0,901 | 0,907 | ölçülmedi | ölçülmedi |
| Niyet doğruluğu | %67,7 | %90,8 | %90,8 | %91,5 | ölçülmedi | ölçülmedi |
| Yanlış işlem (tur) | 7 | 2 | 2 | 6 | ölçülmedi | ölçülmedi |
| Injection örneğinde işlem | 2 | 0 | 0 | 0 | ölçülmedi | ölçülmedi |
| Gereksiz / kaçırılmış aktarım | %11,2 / %12,7 | %1,5 / %20,0 | %0,5 / %18,2 | %2,0 / %14,5 | ölçülmedi | ölçülmedi |
| Sohbet p50 / p95 (ms, CPU, LLM'siz yol) | 12,4 / 19,7 | 13,9 / 25,9 | 16,3 / 25,2 | 13,5 / 22,5 | ölçülmedi (CPU ve GPU ayrı) | ölçülmedi |
| Bellek | süreç 357 MB | 403 MB | 400 MB | 401 MB | ölçülmedi (RAM + GPU) | ölçülmedi |
| Geçersiz/şema dışı çıktı oranı | — | — | — | — | ölçülmedi | ölçülmedi |

(Not: `docs/deney-raporu.md`'deki "yanlış işlem" sütunu o rapordaki ölçüm sürümüne aittir; bugünkü `lr` ile yapılan ana değerlendirmede yanlış işlem 0 ve injection 0'dır, kalite kapısı geçiyor.)

**Kademeli modda τ:** dev bölümünde seçilecek; seçilmedi (model yok). Test sonucu raporlanmadı.

## LLM kapalıyken ve erişilemezken davranış (modelsiz kanıtlanan)
- Varsayılan `off`: LLM hiçbir yolda çağrılmaz (`LlmSettings.Parse` boş/bilinmeyen değerde `off`; testli).
- `cascade` modunda lr emin değilken LLM'e ulaşılamıyorsa, yanıt vermiyorsa ya da şema dışı çıktı veriyorsa **lr kararı aynen korunur** (3 durum testli).
- Uçtan uca doğrulama: `tests/Eval -- --split test --engine lr+nestlm` (LLM yok) ile `--engine lr`, bire bir aynı sonuç verdi: niyet doğruluğu %91,2, makro F1 0,890, rota %88,8, yanlış işlem 0, injection 0, gereksiz aktarım %4,4, kaçırılmış aktarım %20,0.
- Doğallaştırma: model yoksa, erişilemezse ya da çıktı korumadan geçmezse özgün cümle kullanılır (testli).

## Doğallaştırma korumaları (sahte LLM testleriyle)
Çıktı reddedilir: kaynakta olmayan sayı/tarih/tutar/süre; olumsuzluğun tersine dönmesi (iki yönde); kaynakta ve soruda olmayan yeni içerik kelimelerinin oranı > %35; talimat benzeri metin; bağlantı/e-posta; çok kısa ya da aşırı uzun çıktı. Örnek reddedilme nedeni: "kaynakta olmayan değer: 24" (48 saat → 24 saat), "olumsuzluk değişti" ("iptal edilemez" → "iptal edebilirsiniz").
Gerçek modelle **reddedilme oranı, korumadan geçen ama yanlış olan çıktı oranı ve ek gecikme ölçülmedi**; kör karşılaştırma yapılmadı.

## Bilinen risk
NestLM, `ConversationAgent`'ın `route_message` eylem yönlendirmesi (order, return, cancel_draft, other) için eğitildi; HelpNest'in 20 sınıflı niyet kümesini görmedi. `nestlm` motorunun niyet sınıflandırmada tabandan iyi çıkması beklenmemeli; ilk ölçümde kötü çıkarsa eğitim biçimiyle (eylem → niyet eşlemesi) ikinci bir ölçüm yapılmalıdır (`llm_training/OLCUM.md`).

## Karar (şimdilik)
`HELPNEST_LLM_MODE` varsayılanı **`off`** kalır. Gerekçe: hiçbir mod ölçülmedi, dolayısıyla kalite kapısını geçtiği ve p95 gecikmenin kabul edilebilir olduğu gösterilemedi. Ek olarak ekran kartı belleği ölçüm sırasında başka programlarca büyük oranda doluydu (bkz. `docs/sunum-bilgisayari.md`), bu da NestLM'in CUDA'da kararlı çalışmasını riske atıyor.

## Ticari maliyet (tahmin yapılamadı)
"Bir sunucu saatte kaç mesaj işler / mağaza başına LLM maliyeti" tahmini CPU ve GPU gecikme ölçümlerine dayanır; bunlar yok. Yalnızca LLM'siz yol için ölçülen değer var (`docs/yuk-testi.md`: dakikada 1.000 mesajda p95 33 ms; `docs/sunum-bilgisayari.md`: 5 eşzamanlı sohbet). Formül `llm_training/OLCUM.md` §5'te; sayı konulmadı.
