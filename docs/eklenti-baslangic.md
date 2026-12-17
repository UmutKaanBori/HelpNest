# Eklenti seti başlangıç durumu (Prompt seti 2, Prompt 01)

Bu dosya setin sonundaki raporun **önce** kısmıdır. Sonradan değiştirilmez.

- Tarih: 18 Aralık 2026.
- Commit: `6975033` (`developed`). Bu commit `eb54f0c` ve yönetim paneli commit'inden oluşur; panel dalı ölçümden önce yerelde `developed`'a alındı.
- Çalışma ağacında kullanıcıya ait commit'lenmemiş `/health` satırı var. Ölçüm bu hâliyle alındı.

## 1. Testler ve değerlendirme

| Ölçüt | Değer |
| --- | --- |
| Entegrasyon testleri | `SUCCESS: 244 assertions`, 0 başarısız |
| Değerlendirme (test bölümü, `--engine lr`, LLM kapalı, 241 örnek) | niyet doğruluğu %91,2 · makro F1 0,890 · rota %88,8 · yanlış işlem 0 · injection araç 0 · gereksiz aktarım %4,4 · kaçırılmış aktarım %20,0 · must %95,4 |
| Yanıt süresi (değerlendirme) | p50 39,2 ms · p95 77,2 ms. Önceki ölçümler 16,9 / 28,2 ms idi. Aynı makinede başka işler açıkken alındı; fark ayrıca incelenmedi. |

## 2. Teknik durumun depoyla karşılaştırılması

Ana bağlamdaki tablo doğru. Ölçülen farklar:

- `Program.cs` 2.166 satır, `StoreApi.cs` 1.612 satır. Ana bağlamda "~2.000" ve "~1.500" yazıyor.
- `tests/isolation-endpoints.json` dosyasında 110 satır var: 109 uç nokta ve açıklama satırı (`_note`). Ana bağlamla aynı.
- `helpnest-connector.php` 220 satır (eklenti 0.2.0).
- Kök klasördeki `manav_v2.db` daha önce kuruşa taşınmış. Taşıma yedeği `manav_v2.db.before-kurus-20261217200603.bak` git dışında duruyor. `*.bak` ve `helpnest_models/` bu dalda `.gitignore`'a eklendi.

## 3. Demo mağazada 10 mesaj

### Düzenek

- Gerçek veritabanlarının kopyasıyla ayrı portlarda sunucu: mağaza `:8010`, HelpNest `:5095`. Kopyalar `.test-runs/eklenti-baslangic/` altında; gerçek dosyalara yazılmadı.
- LLM ayarı `baslat.bat` ile aynı (`llamacpp`, `:8080`). 8080'de sunucu çalışmıyordu, yani ölçüm **LLM kapalı** durumu gösteriyor.
- Yeni test müşterisi kaydedildi; siparişi yok. Her mesaj ayrı görüşmede gönderildi.
- Betik: `.test-runs/eklenti-baslangic/run-chat.ps1`. Ham çıktı: `chat-results.json` (git dışı).

### Sonuçlar

| # | Mesaj | Cevap (kısaltılmış) | Süre | Değerlendirme |
| --- | --- | --- | --- | --- |
| 1 | salata için ne alayım | "Tam anlayamadım. Yeni sipariş mi, ürün fiyatı mı?" | 497 ms | **Yanlış**: ürün önerisi yok |
| 2 | çocuklar için tatlı bir meyve | "Tam anlayamadım. Sepet değişikliği mi, ürün listesi mi?" | 25 ms | **Yanlış**: öneri yok |
| 3 | domates alırsam yanına ne önerirsin | "Tam anlayamadım. Mağaza dışı konu mu, ürün fiyatı mı?" | 51 ms | **Yanlış**: birlikte alınan ürün önerisi yok |
| 4 | kargo hangi günler geliyor | Temsilciye aktarım önerdi | 226 ms | **Yanlış**: politika belgesinde teslimat bilgisi aranmadı veya bulunamadı |
| 5 | hakkınızda bilgi verir misiniz | "Tam anlayamadım. Mağaza kuralları mı, mağaza dışı konu mu?" | 23 ms | **Yanlış**: site (hakkımızda) içeriği bilinmiyor |
| 6 | elmalar ezik geldi | Görselli iade alanını açtı | 140 ms | Doğru |
| 7 | iade fotoğrafını nereden yüklerim | Görselli iade alanını açtı | 40 ms | **Kısmen**: soru bilgi istiyordu; iade akışını başlatması kabul edilebilir |
| 8 | mercimek çorbası için ne lazım | "Tam anlayamadım. Temsilci mi, mağaza kuralları mı?" | 24 ms | **Yanlış**: tarif/ürün eşleştirme yok |
| 9 | muz kaç para | "Muz: kilosu 79,90 TL" (ürün listesinden) | 44 ms | Doğru |
| 10 | bu hafta en çok ne soruldu (panel, mağaza sahibi) | Panelde mağaza sahibine sohbet yok. En yakın karşılık Raporlar → soru kümeleri: "Kümeleme için en az 4 cevaplanamayan soru gerekir (şu an 0)." | — | **Yok**: soru eğilimi özelliği yok |

### Özet

| Ölçüt | Değer |
| --- | --- |
| Doğru | 2 / 10 (#6, #9) |
| Kısmen | 1 / 10 (#7) |
| Yanlış veya özellik yok | 7 / 10 |
| Yanlış işlem başlatma | 0 |

Başarısız mesajların ortak nedeni, bu setin hedeflediği özelliklerin henüz olmamasıdır: ürün önerisi ve anlamsal arama (Prompt 06), site içeriğini öğrenme (Prompt 05), soru eğilimi (Prompt 07). Asistan bu mesajlarda bir şey uydurmadı, netleştirme sorusu sordu.

Değerlendirme sütunu tek kişinin elle verdiği karardır.
