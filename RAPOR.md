# HelpNest: önce / şimdi raporu

Tarih: 17 Aralık 2026. Başlangıç commit'i `25ecd36`, bu rapor `docs/final-rapor` dalında. 23 commit, 161 dosya değişti (`git diff --shortstat 25ecd36`).

## 1. Özet

HelpNest, küçük e-ticaret mağazaları için Türkçe müşteri destek asistanıdır. Çalışmanın başında tek bir demo manav mağazasında, anahtar kelime kurallarıyla çalışan ve ölçümü olmayan bir prototipti. Şimdi her mağazayı ayrı tutan, ölçülen ve test edilen bir sistem. Asistan WooCommerce'te oturum açmış müşterinin kendi siparişine cevap verebiliyor. Üç somut kazanım:

- **Niyet anlama:** makro F1 0,660'tan 0,887'ye çıktı. Yazım hatalı mesajlarda doğruluk %20'den %80'e çıktı.
- **Yanlış işlem başlatma:** 7 turdan 2 tura indi. Injection örneklerinde işlem başlatma 2'den 0'a indi.
- **Doğrulama:** otomatik doğrulama sayısı 104'ten 239'a çıktı. Buna ek olarak 155 denetimlik mağaza izolasyon takımı ve tam sunuculu smoke testi var.

## 2. Önce

- Tek demo mağaza ("Manavınız"). Mağazalar arası ayrım test edilmiyordu (`docs/baslangic-durumu.md`).
- Niyet anlama iki dosyaya dağılmış anahtar kelime kurallarıyla yapılıyordu. LLM isteğe bağlıydı ve kapalıyken bazı mesajlar yaklaşık 2 saniye bekliyordu.
- İki SQLite dosyası vardı. Para alanları karışıktı: `urunler.fiyat` REAL, bazı alanlar kuruş.
- Oturumlar bellekteydi ve yeniden başlatmada düşüyordu. Rol yoktu.
- Görsel iade modelinin (`best.onnx`) veri kaynağı, lisansı ve kalibrasyonu belgelenmemişti.
- NestLM, 312 sentetik örnekle denenmiş bir LLM ince ayarıydı.
- Değerlendirme seti ve ölçüm yoktu. 104 entegrasyon doğrulaması vardı.
- Başlangıç sohbet denemesinde 20 mesajın 14'ü doğru, 3'ü kısmen doğru, 3'ü yanlıştı. Yanlış örneklerin üçü de gereksiz temsilci aktarım önerisiydi:
  - "elmanız var mı": katalogda elma vardı.
  - "kargom nerde": müşterinin siparişi yoktu, bunu söylemesi gerekirdi.
  - "paketim ezik geldi param iade olur mu": cevap politika belgesinde vardı.

## 3. Şimdi

- Çok mağazalı: oturumlar kalıcı, roller var (sahip, temsilci, izleyici). İzolasyon takımı 109 uç noktayı sınıflandırıyor ve 155 denetimi geçiyor.
- Niyet modeli TF-IDF + lojistik regresyon, C#'ta çalışıyor (0,1 ms). Model öneri verir, C# kuralları karar verir. LLM varsayılan yolda yok.
- Para alanlarının hepsi INTEGER kuruş + TRY. Eski veritabanı açılışta yedek alınarak taşınıyor. Hâlâ SQLite kullanılıyor; PostgreSQL yapılmadı.
- Görsel model kayıt defterinde: SHA-256 doğrulaması, gölge mod ve eşik önerisi var. Kalibrasyonu ölçülmedi, çünkü bağımsız test kümesi yok.
- Bilgi bankası araması hibrit (BM25 + e5 embedding). Cevaplanabilirlik modeli ve sadakat denetimi var.
- WooCommerce: imzalı müşteri anahtarı, işlem seviyeleri, sipariş durumu, temsilci onaylı iade talebi ve denetim kaydı. Para iadesi hiçbir yolda yok. Sahte WooCommerce sunucusuyla test edildi; gerçek mağazada denenmedi.
- Yayına hazırlık:
  - Dockerfile yazıldı ama çalıştırılmadı.
  - Testler Linux'ta geçti (WSL Ubuntu, 239/239).
  - Loglara mesaj içeriği yazılmıyor, güvenlik başlıkları var.
  - Model kayması (PSI) hesaplanıyor.
  - Saklama işi ve "verilerimi sil" akışı var.
  - KVKK taslakları hazır, avukat onayı bekliyor.
- Başlangıçtaki başarısız örneklerden "elmanız var mı" ve "kargom nerde" artık doğru sınıflandırılıyor; bunu bir entegrasyon testi denetliyor. 20 mesajlık canlı deneme yeniden koşulmadı.

## 4. Sayılarla önce / şimdi

| Ölçüt | Önce | Şimdi | Kaynak |
| --- | --- | --- | --- |
| Niyet makro F1 (test, 241 örnek) | 0,660 | 0,887 | `eval/results/baseline.md`, `eval/results/2026-12-17-942eca4-final-test.json` |
| Yazım hatalı mesajda niyet doğruluğu (n = 15) | %20,0 | %80,0 | aynı |
| Ekli mesajda niyet doğruluğu (n = 22) | %59,1 | %100,0 | aynı |
| Yanlış işlem başlatma | 7 tur (%2,7) | 2 tur (%0,8) | aynı |
| Injection örneğinde işlem başlatma | 2 | 0 | aynı |
| Cevaplanamaz soruya cevap verme | ölçülmedi | katı modda test %7,4; varsayılan modda ölçülmedi | `ml/retrieval/MODEL_CARD.md` |
| Cevaplanamaz etiketli örneklerde rota doğruluğu (n = 9) | %77,8 | %88,9 | eval raporları |
| Gereksiz temsilci aktarımı | %11,7 | %3,9 | eval raporları |
| Kaçırılmış aktarım | %14,5 | %20,0 (kötüleşti) | eval raporları |
| Politika arama Recall@3 (test) | 0,785 (TF-IDF) | 0,903 (hibrit) | `ml/retrieval/MODEL_CARD.md` |
| Niyet modeli ECE (dev) | yok | 0,048 → 0,035 | `ml/intent/MODEL_CARD.md` |
| Görsel model ECE | ölçülmedi | ölçülmedi | `ml/vision/MODEL_CARD.md` |
| p95 yanıt süresi (değerlendirme, LLM kapalı) | 15,9 ms | 28,2 ms | eval raporları |
| p95 yanıt süresi (yük: dakikada 1.000 mesaj, 47 mağaza) | ölçülmedi | 33,1 ms, 0 hata | `docs/yuk-testi.md` |
| Otomatik doğrulama | 104 | 239 entegrasyon + 155 izolasyon denetimi + smoke | test çıktıları |
| Desteklenen mağaza (izolasyon testli) | 1 | çok mağaza, 109 uç nokta sınıflı | `tests/isolation-endpoints.json` |
| Para alanlarının tipi | karışık (REAL + kuruş) | INTEGER kuruş + para birimi | `tests/MoneyTests.cs` |

p95 süresi değerlendirmede arttı, çünkü kurallar yerine model ve arama çalışıyor. Kaçırılmış aktarım oranı da arttı. Gereksiz aktarım ile kaçırılmış aktarım arasında bir değiş tokuş var. Mağaza bu dengeyi `HELPNEST_KB_MODE` ile seçebilir.

## 5. Makine öğrenmesi bileşenleri

| Bileşen | Ne yapar | Model | Metrik (sürüm) |
| --- | --- | --- | --- |
| Niyet sınıflandırıcı | Mesajın 19 niyetten hangisi olduğunu önerir | TF-IDF + LR, C# | test makro F1 0,887 (`intent-lr-v1`) |
| Bilgi bankası araması | Politika belgesinde ilgili cümleyi bulur | BM25 + multilingual-e5-small (int8 ONNX) | test Recall@3 0,903 (`embedding-e5-small`) |
| Cevaplanabilirlik | Belgede cevap var mı karar verir | LR, sıcaklık ayarlı | kabul kriteri karşılanmadı (`answerability-lr-v1`) |
| Aktarım riski | Görüşmeyi temsilci kuyruğunda sıralar | LR (sentetik veri) | test AUC 0,830; anahtar kelime kuralı 0,634 (`handoff-risk-v1`) |
| Görsel iade | Fotoğraftaki ürünü ve bozulmayı tanır | YOLO sınıflandırıcı (ONNX) | doğruluk ve ECE ölçülmedi (`vision-produce`) |
| Soru kümeleme | Cevaplanamayan soruları gruplar | e5 + k-means | siluet ile k seçimi |

**Prompt 05 kararı:** bu kapalı niyet kümesinde küçük sınıflandırıcı, kurallara göre F1'i 23 puan artırıyor (p < 10⁻¹⁰) ve 0,1 ms sürüyor. Bu sonuç 4B LLM'e gerek olmadığı hipotezini destekliyor. Ancak NestLM bu makinede ölçülemedi, çünkü GGUF dosyası yok. Bu yüzden sonuç bir karşılaştırma değil, hipotezle tutarlı bir gözlem (`docs/deney-raporu.md`).

## 6. Mimari

Önce:

```mermaid
flowchart LR
  M[Müşteri] --> W[Widget / demo mağaza]
  W --> P[Program.cs + StoreApi.cs<br/>anahtar kelime kuralları]
  P -. isteğe bağlı .-> L[Yerel LLM]
  P --> S[(SQLite x2<br/>REAL fiyat)]
  P --> V[best.onnx]
```

Şimdi:

```mermaid
flowchart LR
  M[Müşteri] --> W[Widget]
  WP[WooCommerce eklentisi<br/>imzalı müşteri anahtarı] --> W
  W --> R[IntentRouter<br/>niyet modeli + C# kuralları]
  R --> K[Hibrit arama + cevaplanabilirlik]
  R --> T[Araçlar: işlem seviyesi,<br/>sahiplik, denetim kaydı]
  T --> C[Bağlayıcılar: demo / WooCommerce]
  R --> D[(SQLite, kuruş<br/>mağaza izolasyonu)]
  REG[Model kayıt defteri<br/>SHA-256] --> R
  REG --> K
  P[Panel: gelen kutusu, raporlar,<br/>modeller, kayma] --> D
  O[Log + metrik + /health/ready] -.-> R
```

## 7. Sınırlar ve sıradaki adımlar

1. **Gerçek veri yok.** Tüm ölçümler yazdığımız değerlendirme setiyle ve sahte WooCommerce sunucusuyla yapıldı. Gerçek mağazada pilot gerekiyor (`docs/pilot-kilavuzu.md`).
2. **CI kalite kapısı kırmızı.** Kapı 0 yanlış işleme izin veriyor, test bölümünde 2 yanlış işlem var. Kapı gevşetilmedi. Bu iki durum ("hangi siparişler iptal edilebilir", "mağazayı satın almak istiyorum") düzeltilmeli. İkisinde de para hareketi yok, müşteri onayı isteniyor.
3. **Altyapı eksik.** PostgreSQL, S3 deposu ve kalıcı iş kuyruğu yapılmadı, çünkü Docker yok. `Program.cs` 2.000 satırın üstünde ve bölünmedi. Soğuk sunucuda eşzamanlı kayıtların %6'sı (50'de 3) hata verdi; kök neden bulunmadı.
4. **Hukuki ve lisans kararları bekliyor:**
   - KVKK metinleri avukat onayı bekliyor.
   - Yüz ile giriş için kaldırma ya da rızalı kullanım kararı verilmedi.
   - ImageSharp lisansı Release ve Docker derlemesini engelliyor.
   - Görsel modelin veri lisansı belirsiz.
5. **Ölçülmeyenler:** görsel modelin doğruluğu ve kalibrasyonu, NestLM, varsayılan modda cevaplanamaz soruya cevap oranı, gerçek tarayıcıda WooCommerce akışı.
6. **Cevaplanabilirlik:** "≤ %3 cevaplanamaza cevap ve ≤ %15 gereksiz aktarım" hedefi bu veriyle karşılanmadı. Daha fazla etiketli soru gerekiyor.

## Ek: ölçüm dosyaları ve komutlar

| Ne | Dosya | Komut |
| --- | --- | --- |
| Başlangıç ölçümü | `docs/baslangic-durumu.md` | — |
| Niyet ve uçtan uca değerlendirme | `eval/results/baseline.md`, `eval/results/2026-12-17-942eca4-final-test.json` | `dotnet run --project tests/Eval -- --split test --engine lr` |
| Model karşılaştırma | `docs/deney-raporu.md`, `eval/results/*-exp-*-test.json` | `--engine rules|lr|e5|cascade` |
| Bilgi bankası | `ml/retrieval/MODEL_CARD.md`, `eval/kb/results.json` | `.venv\Scripts\python ml/retrieval/...` |
| WooCommerce senaryoları | `eval/results/woocommerce-latest.json` | entegrasyon testleriyle |
| Yük testi | `docs/yuk-testi.md`, `eval/results/load-latest.json` | `dotnet run --project tests/IntegrationTests.csproj -- --load` |
| Entegrasyon testleri | — | `dotnet run --project tests/IntegrationTests.csproj` |
| Smoke / izolasyon | — | çalışan sunucuya karşı `-- --smoke`, `-- --isolation` |
| Değişiklik günlüğü | `DEGISIKLIKLER.md` | — |
