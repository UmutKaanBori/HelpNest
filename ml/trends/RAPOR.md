# Soru eğilimleri: ölçüm raporu (eklenti seti Prompt 07)

> **Sayılar SENTETİK sayım serileriyle ölçüldü**; aşırı yayılım ve artışlar bilerek konuldu. Gerçek mağazada yanlış alarm ve yakalama oranları pilotta ölçülecek.

## Yöntem
- Müşteri mesajları `PiiMasker` ile maskelenir, e5 ile vektörlenir.
- **Kararlı kümeler:** ilk 40 mesajda k-means (k = 3–8, siluet) ile merkezler kurulur ve saklanır. Sonrasında her yeni mesaj en yakın merkeze atanır; merkezler **kımıldamaz**, yani konu haftadan haftaya kaymaz. Hiçbir merkeze yeterince yakın olmayan mesajlar maskelenmiş olarak biriktirilir; en az 12 tane ve birbirine yakınsa "yeni konu ekleyelim mi?" önerisi çıkar (sahip onaylar).
- Küme adı: küme içinde sık, diğer kümelerde seyrek en çok 2 kelime; örnek olarak merkeze en yakın 3 mesaj. Sahip adı değiştirebilir.
- Mesaj metni saklanmaz; yalnızca günlük sayımlar ve (atanamayanlar için) maskelenmiş metin tutulur.
- **Artış tespiti:** bir kümenin son 7 günlük sayımı, önceki 8 haftanın 7 günlük sayılarına göre Poisson üst kuyruk olasılığıyla sınanır. Sinyal koşulları: olasılık < eşik, sayım ≥ 5 ve tabanın ≥ 1,5 katı. Aşırı yayılım için negatif binom (α, geçmiş varyanstan ve 0,15 önselinden) da denendi.
- Her sinyalin yanında dayandığı sayılar yazılır: "'Kapıda ödeme' soruları bu hafta 3,5 kat arttı (8 haftalık ortalama 3,8, bu hafta 13)".
- **Taban yöntem:** "sayım ≥ 2 × geçen haftanın sayımı ve ≥ 5".
- Cevaplanamayan oranı (≥ %40 ve en az 5 mesaj) yüksek kümede "Bunu asistana öğretin" düğmesi Asistanı eğit ekranına götürür; kümenin cevaplanma oranının son 4 hafta / önceki 4 hafta değişimi gösterilir. "Cevaplanamadı" ölçütü: asistanın cevabında "bulamadım", "yanıtlayamadım", "temsilci" gibi ifadeler (yaklaşım).

## Ölçüm düzeni
- 8 küme, 12 hafta, haftalık oranlar `eval/conversations.jsonl` mesajlarının niyet dağılımından (`rates.json`, 0,6–4,8 mesaj/hafta). Sayımlar negatif binom (α = 0,15).
- 9–12. haftalara her seride 5 artış enjekte edildi: 1,5×, 2×, 3×, 5× büyüklüğünde; tek haftalık ya da 3 haftada basamak basamak büyüyen ("yükselen").
- **Dev:** 100 seri (tohum 0–99): yöntem ve eşik seçildi. **Test:** 200 seri (tohum 100–299), 1.000 artış.
- Seçim: 2× kuralının dev yanlış alarm bütçesini aşmadan en yüksek yakalama (adil karşılaştırma). Seçilen: Poisson, eşik 0,1. Negatif binom dev'de daha az yakaladı.

## Sonuçlar (test, SENTETİK)
| | Yakalama (tüm artışlar) | 1,5× | 2× | 3× | 5× | Haftalık yanlış alarm | Yükselen artışta gecikme |
|---|---|---|---|---|---|---|---|
| **Poisson testi** | **0,318** | 0,123 | 0,202 | 0,375 | 0,589 | **0,149** | 1,06 hafta |
| "2 katı" kuralı | 0,283 | 0,116 | 0,184 | 0,317 | 0,531 | 0,168 | 1,00 hafta |

- Aynı yanlış alarm bütçesinde (haftada yaklaşık 0,15, yani 8 kümede ~7 haftada bir yanlış alarm) Poisson testi artışları biraz daha çok yakalıyor (+3,5 puan); fark özellikle 3× ve 5× artışlarda (+6 puan). 1,5× ve 2× artışlarda fark yok.
- **Yakalama oranı düşük** (%32). Nedeni sinyal koşulları ve gürültü: küçük kümelerde (haftada 1–2 mesaj) en az 5 sayım şartı artışı görünmez kılar, aşırı yayılımlı sayımlarda 2× artış doğal dalgalanmadan ayrılamaz. Sayım şartı yanlış alarmı sınırlıyor; gevşetilirse yanlış alarm artar. Bu sınırlar çok küçük mağazalar için de geçerli.
- Gecikme: yükselen artışlarda ilk sinyal ortalama 1,06 hafta sonra (kural 1,00). İlk haftada sinyal hiç gelmeyenler dahil değil; ölçü yalnızca yakalananlar için.

## Atama eşiği (e5 kosinüs)
e5 vektörlerinin kosinüsleri yüksektir: ilk denemede 0,80 eşiğinde alan dışı mesajların **tamamı** bir kümeye atanıyordu (entegrasyon testi yakaladı). `assign_eval.py` ile dev'de eşik seçildi (alan dışı ≤ %10 atanan en küçük eşik): **0,92**. Test (5 tohum): alan içi mesajların %81,3'ü bir kümeye atanıyor, alan dışının %8,5'i. Atanamayan alan içi mesajlar bekleme alanında birikir ve yeni konu önerisine dönüşebilir.

## Sınırlar
- Küme adları, kümedeki sık kelimelerden otomatik üretilir; yazım hatalı mesajlarda tuhaf olabilir ("Salatalık atne"). Sahip adı değiştirebilir.
- Kümelerin kalitesi (siluet, saflık) gerçek mağaza mesajlarıyla ölçülmedi; entegrasyon testi niyet verisinden 6 konu × 60 mesajla çalışıyor (7 merkez kuruldu, sonraki 180 mesajın 163'ü atandı).
- Gerçek veride yanlış alarm oranı bilinmiyor; sahibin "uyarı yerindeydi/yersizdi" geri bildirimi bu ekrana henüz eklenmedi (Prompt 04'teki uyarılarda var).
