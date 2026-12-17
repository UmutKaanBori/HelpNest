# Model kartı: bilgi bankası arama ve cevaplanabilirlik (1.0.0)

## Bileşenler
| Bileşen | Ne yapar | Dosya |
| --- | --- | --- |
| BM25 | Kelime tabanlı arama; Türkçe ASCII katlama + 5 harflik önek kökü, k1 = 1,2, b = 0,75 | `HelpNest/KnowledgeRetrieval.cs` |
| Yoğun vektör | `intfloat/multilingual-e5-small` (MIT), int8 ONNX, 384 boyut, `query:`/`passage:` önekleri, ortalama havuzlama | `HelpNest/EmbeddingModel.cs`, `model/embedding/` (Git dışı, `ml/retrieval/download_model.py`, SHA-256) |
| Belirteçleyici | XLM-R SentencePiece Unigram, C#'ta yeniden yazıldı (`tokenizer.json`), NFKC normalleştirme | `UnigramTokenizer` |
| Birleştirme | Doğrusal: `0,1 × BM25/maks + 0,9 × kosinüs` (dev'de seçildi) | `HybridRetriever` |
| Cevaplanabilirlik | "İlk cümle soruyu cevaplıyor mu?" lojistik regresyon, iki değişken (embedding'li / yalnız BM25) | `model/answerability/answerability-lr-v1.json`, `ml/retrieval/train_answerability.py` |
| Sadakat | Cevaptaki her sayı/tutar/süre/tarih kaynak cümlede veya veritabanı değerlerinde geçmeli | `Faithfulness` |

Cümle vektörleri mağaza belgesi yüklenince arka planda hesaplanır ve `store_sentence_vectors` tablosunda (model sürümüyle) saklanır. Embedding modeli yoksa veya özeti uyuşmazsa sistem BM25 + BM25 cevaplanabilirlik değişkeniyle çalışır; `/api/ml/health` bunu gösterir.

## Değerlendirme verisi (`eval/kb/`)
3 belge (Manavınız politikası + iki kurgusal mağaza: "Yeşil Bakkal" SSS üslubu, "Kuruyemiş Evi" sözleşme üslubu), toplam 243 soru (81/81/81), %25–26'sı belgede olmayan yakın konu. Eş anlamlı, dolaylı ve yazım hatalı sorular var. dev 123 / test 120. Sorular ve cevap cümleleri elle yazıldı (tek etiketleyici).

## Arama sonuçları (cevaplanabilir sorular, `eval/kb/results.json`)
| Yöntem | dev Recall@3 | dev MRR | test Recall@3 | test MRR |
| --- | --- | --- | --- | --- |
| TF-IDF (bugünkü yaklaşım, kök bulmasız) | 0,775 | 0,728 | 0,785 | 0,635 |
| BM25 | 0,865 | 0,780 | 0,871 | 0,776 |
| Yalnız yoğun (e5) | 0,798 | 0,713 | 0,785 | 0,720 |
| Hibrit RRF (k = 60) | 0,854 | 0,778 | 0,871 | 0,749 |
| **Hibrit doğrusal (w = 0,9)** | **0,888** | **0,835** | **0,903** | **0,800** |

Birleştirme seçimi dev'de: doğrusal ağırlık 0,0–1,0 (0,1 adım) ve RRF denendi; en yüksek dev Recall@3 (eşitlikte MRR) w = 0,9. Test Recall@3 artışı TF-IDF'e göre **+11,8 puan**.
p95 arama + öznitelik + olasılık: 6,8 ms (belge başına ≤ 18 cümle); 500 cümlelik yapay indekste 4,8 ms (`tests/MlTests.cs`).

## Cevaplanabilirlik
Öznitelikler: BM25 skoru, kosinüs, sorudaki köklerin ilk cümlede karşılanma oranı, ilk 3 cümlede en yüksek karşılanma, belgede hiç geçmeyen soru kökleri oranı, soru tipi (sayı / evet-hayır), cümlede sayı, sayı eşleşmesi, ilk iki aday arasındaki fark, BM25 ve yoğun aramanın ilk cümlede uyuşması. Etiket: ilk cümle altın cevap mı. Eğitim yalnızca dev; eşik 5 katlı çapraz tahminlerle seçildi.

| Çalışma noktası | Bölüm | Cevaplanamaza cevap | Gereksiz devretme | Yanlış cümleyle cevap |
| --- | --- | --- | --- | --- |
| Katı (embedding'li, eşik 0,77) | dev / **test** | %2,9 / **%7,4** | %55,1 / **%53,8** | %4,5 / %6,5 |
| Katı (yalnız BM25, eşik 0,75) | dev / **test** | %2,9 / **%0,0** | %61,8 / **%68,8** | %2,2 / %3,2 |
| Ürün ("veto", gereksiz devretme ≤ %15) | dev / test | %44,1 / %33,3 | %13,5 / %12,9 | %13,5 / %23,7 |

**Kabul kriteri karşılanmadı:** "cevaplanamaza cevap ≤ %3" ile "gereksiz devretme ≤ %15" aynı anda sağlanamadı. Bu verideki 89 cevaplanabilir + 34 cevaplanamaz dev sorusuyla öznitelikler iki sınıfı ayıramıyor. Katı eşikte cevaplanabilir soruların yarısı devrediliyor.

## Sohbete bağlanış (`KnowledgeService`, `HELPNEST_KB_MODE`)
| Mod | Kural | dev uçtan uca: rota / gereksiz aktarım / kaçırılmış aktarım |
| --- | --- | --- |
| `off` | Eski davranış (GroundedAnswerer kavram eşleşmesi) | %95,8 / %0,0 / %19,0 |
| `strict` | Katı eşik | %94,0 / %7,1 / %1,7 |
| `agreement` | Katı eşik; ya da veto üstü + iki arama aynı cümlede | %95,4 / %4,4 / %3,4 |
| **`loose` (varsayılan)** | Katı eşik; ya da GroundedAnswerer'ın cümlesi hibrit ilk 3'te | **%96,8 / %0,9 / %10,3** |

Varsayılan dev'deki uçtan uca rota doğruluğuna göre seçildi. Test (`eval/results/2026-12-17-8286b98-lr-kb-test.json`, Prompt 03 ile karşılaştırma): kaçırılmış aktarım %21,8 → %18,2, gereksiz aktarım %2,0 → %4,9, rota %89,6 → %88,5, `must_not_contain` ihlali 0. Belgede olmayan konuyu soran müşteriyi temsilciye göndermek ile belgedeki konuyu soranı göndermemek arasında bir değiş tokuş var. Mağaza bu dengeyi `HELPNEST_KB_MODE` ile seçebilir; `strict` uydurma riskini en aza indirir.

## Sınırlar
- Belgeler kısa (16–18 cümle); 500 cümlelik gerçek belgede arama kalitesi ölçülmedi, yalnızca süresi ölçüldü.
- Yoğun model tek başına BM25'ten zayıf (test Recall@3 0,785 vs 0,871); katkısı birleştirmede.
- C# (ORT 1.20) ve Python (ORT 1.32) embedding vektörleri int8 çekirdek farkı yüzünden en az 0,9974 kosinüsle eşleşiyor; belirteçleyici 200 metnin 199'unda birebir aynı (fark: `ﬁ` gibi uyumluluk karakterlerinde NFKC yaklaşığı).
- Cevaplanabilirlik verisi küçük; daha fazla gerçek "belgede yok" sorusu toplanmalı (temsilciye aktarılan sorular, Prompt 07 kümeleri).
