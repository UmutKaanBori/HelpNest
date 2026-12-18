# Anlamsal ürün arama: ölçüm raporu (eklenti seti Prompt 06)

## Yöntem
- Dizin: ürün adı, kısa ve uzun açıklama, kategori, etiketler ve (varsa) Prompt 05'te öğrenilen ürün sayfası metni. **Fiyat ve stok dizine girmez**; her sonuçta WooCommerce REST'ten canlı okunur.
- Arama: BM25 + e5 (`HybridRetriever`, doğrusal birleşim, ağırlık 0,5). Büyük dil modeli yok.
- Yazım hatası: sorgu kelimesi ürün adındaki bir kelimeye düzenleme uzaklığıyla yakınsa (4–6 harfte 1, 7+ harfte 2) sözcük eşleşmesi sayılır ve sıralamada öne çıkar.
- Sorgu anlama (kurallar): miktar ("2 kilo"), olumsuzluk ("acı olmayan", "çekirdeksiz" olumsuzluk sayılmaz, özellik etiketidir), fiyat sınırı ("50 TL altı"). Fiyat sınırı canlı API fiyatıyla süzülür.
- Bulundu/bulunamadı: sözcük eşleşmesi varsa bulundu. Yoksa kosinüs ≥ 0,86 ise bulundu, 0,82–0,86 arasıysa "Şunu mu demek istediniz: …?", altındaysa "bulamadım". Eşikler dev bölümünde seçildi (nDCG@5 + "katalogda yok" doğruluğu).
- Stokta olmayan ürün "(stokta yok)" diye işaretlenir. Canlı kaydı olmayan ürün gösterilmez. En fazla 5 sonuç.

## Soru seti
- 150 sorgu (`sorgular.jsonl`, üreteç `sorgular_uret.py`): ad, yazım hatası, kullanım amacı, özellik, olumsuzluk/fiyat (her biri 25) ve katalogda olmayan ürün (25). Dev ve test dönüşümlü (75/75).
- Her sorgu için ilgili ürünler derecelendirildi (2 tam uygun, 1 kısmen).
- **Sorgular ve ilgi dereceleri geliştirme asistanı (bir dil modeli) tarafından, katalog görülerek yazıldı.** Bu yüzden sonuçlar iyimser olabilir. Ekipten birinin körlemesine yazacağı 30 sorgu **beklemede**.
- Taban yöntem: bugünkü anahtar kelime araması (her sorgu kelimesi ad ya da açıklamada geçmeli).

## Sonuçlar (test bölümü, 12 sorgu/tür)
Yeniden üretmek için: `dotnet run --project tests/IntegrationTests.csproj -- --product-eval` (`results.json`).

| Tür | Taban Recall@5 | Model Recall@5 | Taban MRR | Model MRR | Taban nDCG@5 | Model nDCG@5 |
|---|---|---|---|---|---|---|
| ad | 0,833 | 0,875 | 0,854 | 0,917 | 0,840 | 0,902 |
| yazım hatası | 0,250 | **1,000** | 0,250 | 1,000 | 0,250 | 1,000 |
| kullanım amacı | 0,188 | **0,721** | 0,333 | 0,958 | 0,273 | 0,807 |
| özellik | 0,307 | **0,844** | 0,667 | 1,000 | 0,385 | 0,898 |
| olumsuzluk/fiyat | 0,083 | **0,796** | 0,083 | 0,850 | 0,083 | 0,792 |
| **hepsi (cevaplanabilir 60)** | **0,332** | **0,847** | 0,438 | 0,945 | 0,366 | **0,880** |

- "Katalogda olmayan ürün" (12 sorgu): ikisi de 9/12 doğru "bulamadım" dedi (%75). Modelin bu konuda tabandan iyi olduğu söylenemez. Hatalar: "beyaz peynir" → karnabahar/karpuz, "çay" → nane, "hindistan cevizi" → ceviz. Bunlar "yakın ama aynı değil" örnekleri; "Şunu mu demek istediniz" biçiminde sunulması daha doğru olabilir. Eşik bu 12 sorguya göre ayarlanmadı.
- Gecikme (150 sorgu, canlı fiyat çağrısı hariç): p50 7,5 ms, p95 9,1 ms. Dizin kurulumu 0,6 sn (46 ürün).
- Dev bölümünde de benzer: model nDCG@5 0,881, "katalogda yok" doğruluğu %92,3.

## Sınırlar
- 12 sorgu/tür küçük örnek; türe göre farklar tek sorgu kadar oynayabilir. Tür bazında sonuçlar yön gösterir, kesin değildir.
- Katalog 46 ürün. Binlerce ürünlü mağazada gecikme ve doğruluk ayrıca ölçülmeli (eşikler yeniden seçilmeli).
- Yazım hatası kuralı ad kelimelerine bakar; açıklama kelimelerindeki yazım hataları yakalanmaz.
