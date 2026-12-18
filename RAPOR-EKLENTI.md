# HelpNest WooCommerce eklentisi: final raporu (önce / şimdi)

Tarih: 19 Aralık 2026. "Önce" değerleri `docs/eklenti-baslangic.md` dosyasından alınmıştır (değiştirilmedi). Her sayının yanında kaynak dosya yazılıdır. Ölçülmeyen yerde "ölçülmedi" yazar. **Sentetik** etiketli sayılar sentetik veriyle ölçülmüştür ve gerçek mağaza sonucu değildir.

## 1. Özet
HelpNest, kurulum öncesinde yalnızca özel bir demo mağazaya bağlanabiliyordu. Bu sette WooCommerce için bir WordPress eklentisi, site içeriğini öğrenen asistan, ürün arama ve öneri, fotoğraflı iade önerisi, iade kötüye kullanım uyarısı ve bir İçgörüler ekranı eklendi; hepsi tek komutla kurulan demo sitede uçtan uca çalışıyor. Başlangıçtaki 10 mesajdan doğru cevaplananlar 2'den 6'ya çıktı (1'i yanlış, 3'ü kısmen). En önemli sayılar: ürün aramada Recall@5 0,332 → 0,847 (sentetik), site öğrenmede doğru cevap %31 → %69 (sentetik), yanlış işlem 0 ve injection 0 (kalite kapısı geçiyor). İki önemli sınır: modellerin çoğu sentetik veriyle ölçüldü, görsel iade modeli için bağımsız test seti ve NestLM modeli olmadığından bunların başarısı ölçülmedi.

![Taban ve model](docs/img/rapor-model-taban.png)

## 2. Ürün
**Türkçe, uydurmayan, fotoğraflı iade yapabilen, taze gıda mağazaları için WooCommerce asistanı.**
- **Müşteri:** sitedeki sohbette soru sorar (kargo, iade, ürün), ürün önerisi alır ve sepete ekler, fotoğraflı iade talebi açar, Hesabım'da durumu görür. Kaynak linkli cevap alır; bilmediğinde uydurmaz, temsilciye yönlendirir.
- **Mağaza sahibi:** WordPress yönetiminde Kurulum, İade talepleri (model önerisi ve gerekçesi, kötüye kullanım uyarısı, onay/ret), İçgörüler ve Modeller ekranlarını görür. İadeyi WooCommerce'te kendisi yapar.
- **HelpNest:** modelleri çalıştırır, öneri üretir, kuralları uygular, sahibin kararını kaydeder. Para hareket ettirmez.

## 3. Mimari
```mermaid
flowchart LR
  M[Müşteri tarayıcısı] -->|sohbet widget'ı, imzalı sepet belirteci| E
  S[Mağaza sahibi] --> E
  subgraph WP[WordPress + WooCommerce]
    E[HelpNest eklentisi, PHP, ince]
    W[WooCommerce]
  end
  E <-->|imzalı kanal: HMAC, nonce, manage_woocommerce| H
  subgraph HN[HelpNest, C#]
    H[API ve kurallar: karar burada]
    ML[Modeller: niyet, site arama, görsel, kötüye kullanım,<br/>ürün arama, öneri, içgörü, tahmin]
    H --- ML
  end
  H -->|yalnızca okuma + sipariş notu| W
  W -->|webhook: sipariş, iade| H
  S -. "onay ve iade: insan" .-> W
  ML -. "model yalnızca önerir" .-> H
```
İlke: model önerir; kararı C# kuralları ve insan verir. HelpNest WooCommerce iade API'sini çağırmaz; iade sahibin WooCommerce'teki işlemidir (`tests/wp-e2e/prova.py` adım 8b bunu denetler).

## 4. Önce / şimdi
| Ölçüt | Önce (`docs/eklenti-baslangic.md`) | Şimdi | Kaynak (şimdi) |
|---|---|---|---|
| Entegrasyon testi | 244 doğrulama | **418** doğrulama, 0 başarısız | `.test-runs/p09-int.txt` (çalıştırma çıktısı) |
| İzolasyon testi | 109 uç nokta sınıflı | 150 uç nokta, **207** denetim geçti | `tests/isolation-endpoints.json`, çalıştırma çıktısı |
| Eklenti PHP testleri, lint | yok | 19 test geçti; 13 PHP dosyasında sözdizimi hatası 0 | `tests/php/plugin-tests.php` |
| Yerel WordPress uçtan uca | yok | prova 3/3 çalıştırmada hatasız (13 adım) | `docs/sunum-prova.json` |
| Ana değerlendirme (test, lr, 241 örnek) | niyet %91,2, yanlış işlem 0, injection 0 | aynı: niyet %91,2, makro F1 0,890, yanlış işlem 0, injection 0, kapı geçti | `eval/results/baseline.json`, `.test-runs/p09-gate.txt` |
| Yanıt süresi (değerlendirme) | p50 39,2 / p95 77,2 ms (makine meşguldü) | p50 10,9 / p95 20,0 ms | `.test-runs/p09-gate.txt`; iki ölçüm aynı koşulda değil |
| Demo site kurulumu | yok | tek komut, 279,6 sn (hedef 600) | `.test-runs/demo-kur-sure.json` |
| Özellikler | ürün önerisi, site öğrenme, soru eğilimi, fotoğraflı WooCommerce iadesi yok | hepsi var (bölüm 5) | |
| Kurulum adım sayısı | ölçülmedi | ölçülmedi (yalnızca toplam süre ölçüldü) | |

**Başlangıçtaki 10 mesaj** (LLM kapalı; önce: özel demo mağaza, şimdi: WooCommerce demo sitesi, sentetik veri). Değerlendirmeyi tek kişi elle verdi (`docs/on-sonra-degerlendirme.json`), ham cevaplar `docs/on-sonra-10-mesaj.json`.

| # | Mesaj | Önce | Şimdi | Şimdiki cevap (kısa) |
|---|---|---|---|---|
| 1 | salata için ne alayım | Yanlış | Doğru | salatalık, marul, dereotu… kartlarıyla, canlı fiyat |
| 2 | çocuklar için tatlı bir meyve | Yanlış | Doğru | muz, armut, kuru kayısı, mandalina |
| 3 | domates alırsam yanına ne önerirsin | Yanlış | Kısmen | domates bulundu; birlikte alınan öneri yalnızca sepete eklemeden sonra geliyor |
| 4 | kargo hangi günler geliyor | Yanlış | Doğru | Kargo sayfasından cevap, kaynak linkiyle (güven %41) |
| 5 | hakkınızda bilgi verir misiniz | Yanlış | **Yanlış** | "güvenle yanıtlayamadım", temsilciye yönlendirdi |
| 6 | elmalar ezik geldi | Doğru | Doğru | fotoğraflı iade formu |
| 7 | iade fotoğrafını nereden yüklerim | Kısmen | Kısmen | iade formu açıldı |
| 8 | mercimek çorbası için ne lazım | Yanlış | Kısmen | mercimek, domates, pırasa… ürünleri; tarif sayfası kaynak gösterilmedi |
| 9 | muz kaç para | Doğru | Doğru | canlı katalogdan fiyat |
| 10 | bu hafta en çok ne soruldu (sahip) | Yok | Doğru | İçgörüler: haftalık özet ve soru artışı sayılarla |

Toplam: doğru 2 → 6, kısmen 1 → 3, yanlış/yok 7 → 1 (`docs/img/rapor-10-mesaj.png`). Not: müşteri hesabı farklı (şimdi giriş yapmış demo müşteri, önce siparişsiz yeni müşteri); 5. mesajın cevabı uydurma değil ama eksik.

## 5. ML modülleri
Metrikler test bölümünde, eşikler dev bölümünde seçildi. Soru ve etiketlerin çoğu geliştirme asistanı tarafından yazıldı, bu yüzden sonuçlar iyimser olabilir.

| Modül | Görev | Yöntem | Taban | Metrik | Taban sonucu | Model sonucu | Veri | Kaynak |
|---|---|---|---|---|---|---|---|---|
| Niyet | 19 sınıflı niyet | TF-IDF + LR, kalibrasyon, eşikler | kurallar | doğruluk | %67,7 | **%91,2** (makro F1 0,890) | şablon ve artırma ile üretilmiş Türkçe örnekler (sentetik), gerçek müşteri mesajı yok | `ml/intent/MODEL_CARD.md`, `eval/results/baseline.json` |
| Site öğrenme | siteden cevap | sayfa parçaları, BM25 + e5, sadakat denetimi | yalnız PDF | doğru cevap / uydurmama | %31,1 / %93,3 | **%68,9 / %100** (yanlış cevap %6,7) | sentetik demo sayfaları, 60 soru | `ml/site/results.json` |
| Görsel iade | ürün ve çürük tahmini | YOLO sınıflandırma, ONNX | | doğruluk, hatalı çürük önerisi | | **ölçülmedi** (bağımsız test seti yok) | eğitim verisi kaynağı ve lisansı belirsiz | `ml/vision/MODEL_CARD.md` |
| Kötüye kullanım: fotoğraf | aynı fotoğraf tekrarı | pHash, Hamming ≤ 12 | SHA-256 | duyarlılık (yanlış alarm) | 0,003 (0) | **0,806** (%0,92); kırpılmış fotoğrafta 0,38 | sentetik görüntü çiftleri | `ml/fraud/hash_results.json` |
| Kötüye kullanım: iade oranı | olağandışı iade oranı | ampirik Bayes | ham oran > %75 | kesinlik (az siparişli dürüstte yanlış alarm) | 0,317 (%2,02) | **0,702** (%0,13) | sentetik müşteri geçmişi | `ml/fraud/rate_results.json` |
| Ürün arama | doğal dille ürün | BM25 + e5, yazım toleransı | anahtar kelime | Recall@5 / nDCG@5 | 0,332 / 0,366 | **0,847 / 0,880** | 46 ürün, 60 sorgu (sentetik, tek yazar) | `ml/product_search/results.json` |
| Birlikte alınanlar | sepete öneri | birliktelik kuralları | popülerlik | Hit@3 | 0,383 | **0,595** | sentetik siparişler (7.074); birliktelik üreteçte konmuş | `model/recommend/rules.json`, `ml/recommend/RAPOR.md` |
| Soru eğilimi | artış sinyali | Poisson testi, sabit kümeler | "2 katı" kuralı | yakalama (haftalık yanlış alarm) | 0,283 (0,168) | 0,318 (0,149) | sentetik | `ml/trends/results.json` |
| Yorum analizi | duygu ve konu | TF-IDF + LR | sözlük | duygu makro F1 / konu mikro F1 | 0,558 / 0,714 | 0,620 / 0,832 (**duygu zayıf**) | 800 sentetik yorum | `ml/reviews/results.json` |
| Talep tahmini | 1–7 gün satış | gradyan artırma (Poisson), ONNX, NB aralığı | mevsimsel naif | WAPE (P10–P90 kapsama) | 0,536 | **0,420** (0,869) | sentetik siparişler; az satılan ürünlerde model tabandan kötü, seçimle 1,00 | `ml/forecast/results.json` |
| NestLM | niyet / doğallaştırma | dil modeli | lr | | | **ölçülmedi** (model dosyası yok) | | `ml/nestlm/RAPOR.md` |

## 6. NestLM kararı
**Kullanılmıyor; varsayılan kapalı (`HELPNEST_LLM_MODE=off`).** Sebep: `nestlm-base-Q4_K_M.gguf` bu bilgisayarda yok, doğruluk, gecikme, bellek ve maliyet **ölçülmedi** ve hiçbir NestLM sayısı yazılmadı. Kademeli mod (lr belirsizse dil modeli) ve cevap doğallaştırma kodlandı ve sahte LLM ile test edildi; LLM yokken çıktı `lr` ile bire bir aynı. Ek risk: NestLM `route_message` eylem yönlendirmesi için eğitildi, niyet sınıflandırıcısı olarak ölçülmedi (`llm_training/MODEL_CARD.md`). Sunum bilgisayarında GPU belleğinin 6,7 / 8,15 GB'ı başka programlarca doluydu (`docs/sunum-bilgisayari.md`). Model gelince `llm_training/OLCUM.md` adımlarıyla ölçülmeli.
Model hariç sunum yükü: 5 eşzamanlı sohbet + fotoğraf analizinde hata 0, sohbet p95 364 ms, RAM toplamı ~1,3 GB (`docs/sunum-olcum.json`).

## 7. Güvenlik ve KVKK
- **Para hareketi yok:** HelpNest iade yapmaz, WooCommerce iade API'sini çağırmaz. Prova, WooCommerce'e yapılan çağrıları denetler: iade yok, yazma yalnızca sipariş notu.
- **İmzalı kanallar:** eklenti ↔ HelpNest HMAC ve nonce; sepet belirteci imzalı, süreli, tek kullanımlık, fiyat taşımaz; yönetim uçları `manage_woocommerce` ister (`tests/php/plugin-tests.php`).
- **İzolasyon:** 150 uç nokta sınıflı, mağaza A'nın belirteci mağaza B verisine ulaşmaz (207 denetim).
- **Fotoğraf saklama:** WooCommerce iade fotoğrafı karardan 180 gün sonra silinir (`docs/kvkk/veri-envanteri.md`). Mesajlar maskelenir.
- **Otomatik karar yok:** uyarı ve içgörüler talep durumunu, fiyatı, stoğu ya da kampanyayı değiştirmez; müşteriye kara liste profili yoktur.
- **Hukuki onay bekleyenler:** aydınlatma metni (örnektir), mağazalar arası fotoğraf özeti karşılaştırması (kapalı), soru eğilimi bekleyen mesajların saklama süresi (belirlenmeli), eğitim verisi lisansı.

## 8. Sınırlar
- Ölçümlerin çoğu **sentetik** veriyle. Soru ve etiketleri geliştirme asistanı yazdı; ekipten birinin yazacağı 30 site ve 30 ürün sorusu, yorum veri seti kararı ve Cohen kappa **beklemede**.
- Görsel model 12 ürün sınıfını kapsar (24 sınıflı çıktı: taze/çürük); bağımsız doğruluğu **ölçülmedi**. Demo görselleri çizimdir, gerçek fotoğraf değildir.
- pHash kırpılmış (0,38) ve ekrandan çekilmiş (0,45) kopyaların çoğunu kaçırır.
- Yorum duygusu makro F1 0,62 (zayıf). Az satılan ürünlerde talep modeli tabandan iyi değil.
- Öneri modeli demo kurulumunda yeniden eğitimde `shadow_rejected` verdi (test penceresinde 5 sepet, en az 30 gerekir); kural doğru, ama canlı öğrenme demoda gösterilemez.
- Bilinen kusur: "domates alırsam yanına ne önerirsin" cümlesi birlikte alınan öneriyi tetiklemiyor; "hakkınızda" sorusu cevapsız.
- Ağ gerçekten kapatılarak deneme yapılmadı (tarayıcıda dış istek engellenip sayıldı: 0). Kurulum betiği başka temiz makinede denenmedi. Gerçek WooCommerce sitesinde pilot yapılmadı.
- Gece çalışmasında kullanıcı kararı gereken adımlar atlandı: NestLM dosyaları, CUDA paketi onayı, gerçek fotoğraflar.

## 9. Pilot planı (2–4 hafta, gerçek bir WooCommerce manav sitesi)
1. Gerçek müşteri sorularıyla cevaplanma ve uydurmama oranı; cevapsızdan öğretme akışı.
2. Gerçek iade fotoğraflarıyla görsel model doğruluğu, hatalı çürük/taze önerisi, kapsam dışı (önce bağımsız test seti kurulur).
3. Model önerisi ile sahip kararı uyuşması (Modeller ekranı) ve kötüye kullanım uyarısının "yerindeydi" oranı.
4. Öneri bekletme grubu deneyi (oturumların %10'u): sepete ekleme oranı, Wilson aralığıyla.
5. Talep tahmininin gerçek WAPE değeri ve aralık kapsaması; modelin az satılan ürünlerde tabandan farkı.
6. KVKK: aydınlatma metni hukuki onayı, saklama süreleri.

## 10. Yol haritası
Pilot → WordPress eklenti dizini başvurusu → abonelik ve ölçekleme → PostgreSQL (SQLite yerine) → diğer platformlar (Shopify vb., `IStoreConnector` sözleşmesiyle) → NestLM ölçümü ve kademeli modun kararı.
