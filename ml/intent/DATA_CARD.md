# Veri kartı: intent v1 (`ml/intent/data/v1/`)

| Alan | Değer |
| --- | --- |
| Boyut | 5.350 eğitim satırı (`train.jsonl`), 258 doğrulama satırı (`val.jsonl` = eval dev) |
| Sınıflar | 19 niyet, her biri ≥ 200 (en büyük: `create_order` 652, `product_availability` 493) |
| Dil | Türkçe; aksanlı/aksansız, yazım hatalı, argo, kısa mesajlar |
| Kişisel veri | Yok. Şablon adresleri kurgusal; gerçek müşteri mesajı yok |

## Kaynaklar (`stats.json`)
| Kaynak | Satır |
| --- | --- |
| Elle yazılmış şablonlar (`generate_data.py`, ürün/miktar yuvalı) | 1.364 |
| Şablonların artırılmış kopyaları | 1.874 |
| Şablonların ön/son ek sarmalanmış kopyaları (az örnekli niyetleri 200'e tamamlamak için) | 863 |
| NestLM senaryoları (`llm_training/build_dataset.py`, eylem → niyet) + artırma/sarma | 588 |
| eval **dev** bölümü + artırma/sarma | 661 |

## Artırma
Aksan kaldırma, klavye komşu tuş, harf düşmesi, harf ikilenmesi, yer değiştirme, argo kısaltma (`istiyorum→istiyom`, `nerede→nerde`, `bir→bi`). Kaynak satır başına 2 kopya. Etkisi `MODEL_CARD.md`'de (bu sürümde dev makro F1'i yükseltmedi).

## Sızıntı önlemi
- eval **test** bölümündeki her mesaja eşit veya yakın (normalleştirilmiş metinde Levenshtein ≤ 1, 8 karakterden uzunsa ≤ 2) tüm şablon ve artırma satırları çıkarılır (218 kaynak + 4 artırma satırı).
- `eval/check_leakage.py` CI'da çalışır; kesişim 0.
- eval dev/test ayrımı, normalleştirilmiş hâli aynı mesajları aynı bölüme koyar (`eval/build_eval.py`).

## Bilinen önyargılar
- Tek mağaza türü (manav) ve 7 ürünlü katalog; ürün adları şablonlarda baskın.
- Şablonları ve eval setini aynı kişi yazdı; ifade tarzları benzer olabilir. Gerçek müşteri verisi yok.
- Kapsam dışı ve injection örnekleri sınırlı çeşitlilikte.

## Sürümleme
Veri `generate_data.py` ile deterministik üretilir (`seed=7`). Yeni sürüm `data/v2/` olarak açılır; model kaydı `model/registry.json`'da veri kartına bağlanır.
Temsilci etiketleri (`intent_feedback`) `export_feedback.py` ile `data/feedback/` altına çıkar ve elle gözden geçirildikten sonra bir sonraki veri sürümüne eklenir.
