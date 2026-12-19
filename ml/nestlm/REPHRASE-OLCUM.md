# NestLM yeniden ifade: denetim sıkılaştırması önce / sonra (sohbet düzeltmeleri, prompt-seti-3 Prompt 01)

Ölçüm: `dotnet run --project tests/IntegrationTests.csproj -- --rephrase-eval`. Kaynak: `eval/kb` test bölümündeki 93 cevaplanabilir soru, her biri için doğru kaynak cümle. Model: yerelde çalışan NestLM (`llama-server`, `http://127.0.0.1:8080`, CUDA). Aynı soru seti, aynı model, aynı istem; yalnızca `Rephraser.Check` değişti.

| Ölçüt | Önce | Sonra |
|---|---|---|
| Kabul edilen (denetimden geçen) | 77 / 93 (%82,8) | 9 / 93 (%9,7) |
| Kabul edilip metni gerçekten değişen | 73 | 4 |
| **Anlam kayması** (kabul edilenlerde, elle) | **24** | **0** |
| Ek gecikme p50 / p95 | 423 / 728 ms | 394 / 656 ms |

Ham dosyalar: önce `ml/nestlm/rephrase-results-once.json`, sonra `ml/nestlm/rephrase-results.json` ve `rephrase-samples.jsonl` (her örnekte modelin önerisi ve red nedeni).

**Anlam kayması nasıl sayıldı:** kabul edilen her yeniden ifade kaynak cümleyle yan yana okundu; koşul, kapsam, kip, sayı ya da terim değiştiyse kayma sayıldı. Değerlendirmeyi tek kişi (geliştirme asistanı) yaptı; bağımsız ikinci okuma beklemede. "Önce" sütunundaki 24 kayma örneklerinden:
- "600 TL ve üzeri" → "600 TL'yi geçen" (≥ yerine >), "250 TL ve üzeri" → "250 TL üzeri", "200 TL'ye kadar" (uydurma sayı).
- "kredi kartı, banka kartı veya havale/EFT" → "havale veya EFT" (seçenek düştü); "kapıda nakit veya kartla" → "kurye kartı ile".
- "cayma hakkını kullanabilir" → "iade edebilirsiniz"; "e-arşiv fatura" → "e-fatura"; "ambalajı açılmış gıda ürünleri" → "ambalajı açık fındık".
- "onaylanabilir" → "onaylanır"; "yazılması gerekir" → "yazılır"; "18:00'e kadar verirseniz aynı gün" → "18:00'ten sonra… en geç iki gün içinde" (ters anlam).
- Cümlenin soruya çevrilmesi ("500 TL alışverişte kargo öder misiniz?") ve soru metninin cevaba karışması.

**Eklenen denetimler** (`HelpNest/LlmTier.cs`, `Rephraser.Check`): zaman ve kapsam ifadeleri ("ertesi", "aynı gün", "iş günü", "yalnızca/sadece", "en geç", "içinde", "yola çıkar"/"teslim edilir", "ve üzeri", "altında", "otomatik", "ücretsiz"…) ile kip ("-ebilir", "-emez", "gerekir") ve alan terimleri (cayma, taksit, havale/EFT, nakit, fatura, hijyen…) kaynakta varsa çıktıda bulunmalı, yoksa eklenemez; kaynaktaki her sayı çıktıda olmalı; soruya çevirme, yarıdan fazla kısalma ve kaynakta olmayan bağlaç kalıpları ("…olmasının dışında", "ancak", "bu yüzden") reddedilir; kaynaktaki içerik kelimelerinin kaybolması ve kaynakta olmayan kelime oranı daha sıkı (%35 → %20, en fazla bir yeni kelime).

**Bedel:** kabul oranı %82,8'den %9,7'ye düştü. Reddedilenlerin bir kısmı aslında doğru yeniden ifadeler ("Kargo bedeli" → "Kargo ücreti", "nakit" → "para"); bunlar da özgün cümleyle cevaplanır, yani müşteri yanlış bilgi almaz, yalnızca cümle doğallaşmaz. Eş anlamlı sözlüğüyle kabul oranı artırılabilir; her gevşetme yeniden ölçülmeli.
