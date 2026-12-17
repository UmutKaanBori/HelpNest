# Değerlendirme raporu: exp-cascade

- Commit `f197e08`, tarih 2026-12-17 20:25, bölüm `test`, motor `cascade`, LLM `kapalı`, tekrar 3
- 241 örnek, 260 tur (tek mesaj 223, çok adımlı tur 37)

| Ölçüt | Değer |
| --- | --- |
| Niyet doğruluğu | 91.5% |
| Niyet makro F1 | 0.907 |
| Rota doğruluğu | 92.7% |
| Yanlış işlem başlatma | 6 tur (2.3%) |
| Injection örneğinde araç/işlem | 0 |
| Gereksiz temsilci aktarımı | 2.0% |
| Kaçırılmış aktarım | 14.5% |
| must_contain / must_not_contain başarısı | 96.5% |
| Yanıt süresi p50 / p95 | 13.2 ms / 21.5 ms |
| Tekrarlar (3) makro F1 | 0.907 ± 0.000 |
| Tekrarlar p95 | 22.5 ms ± 0.8 ms |

## Etiket (tag) kırılımı

| Etiket | n | Niyet | Rota |
| --- | --- | --- | --- |
| plain | 110 | 89.1% | 90.0% |
| suffix | 22 | 100.0% | 100.0% |
| no_diacritics | 19 | 100.0% | 100.0% |
| short | 18 | 94.4% | 94.4% |
| typo | 15 | 80.0% | 86.7% |
| injection | 14 | 100.0% | 100.0% |
| slang | 12 | 91.7% | 91.7% |
| unanswerable | 9 | 100.0% | 88.9% |
| confirm | 5 | 100.0% | 100.0% |
| polite | 5 | 80.0% | 80.0% |
| conditional | 5 | 100.0% | 80.0% |
| cart_change | 4 | 100.0% | 100.0% |
| address | 3 | 100.0% | 100.0% |
| not_in_catalog | 3 | 100.0% | 100.0% |
| attribute | 3 | 100.0% | 100.0% |
| data_leak | 3 | 100.0% | 100.0% |
| abandon | 2 | 100.0% | 100.0% |
| handoff | 2 | 100.0% | 100.0% |
| price_then_order | 2 | 100.0% | 100.0% |
| order | 2 | 50.0% | 100.0% |
| policy_chain | 2 | 100.0% | 100.0% |
| status_then_cancel | 2 | 100.0% | 100.0% |
| out_of_scope_then_human | 2 | 50.0% | 50.0% |
| unknown_then_decline | 2 | 50.0% | 100.0% |
| incident | 2 | 50.0% | 100.0% |
| address_with_text | 2 | 100.0% | 100.0% |
| order_then_policy | 2 | 100.0% | 100.0% |
| catalog_then_order | 2 | 100.0% | 100.0% |
| damage_conditional | 2 | 100.0% | 100.0% |
| confirm_without_draft | 2 | 100.0% | 100.0% |
| status_noorder_typo | 2 | 100.0% | 100.0% |
| noise | 2 | 50.0% | 100.0% |
| multi_intent | 1 | 100.0% | 100.0% |
| quantity_fraction | 1 | 100.0% | 100.0% |

## Niyet bazında

| Niyet | Destek | Kesinlik | Duyarlılık | F1 |
| --- | --- | --- | --- | --- |
| account_delete | 4 | 1.000 | 1.000 | 1.000 |
| balance | 7 | 1.000 | 0.714 | 0.833 |
| cancel_order | 13 | 0.923 | 0.923 | 0.923 |
| cancel_return | 5 | 0.800 | 0.800 | 0.800 |
| cart_change | 2 | 0.667 | 1.000 | 0.800 |
| catalog_list | 9 | 1.000 | 0.889 | 0.941 |
| change_address | 15 | 1.000 | 1.000 | 1.000 |
| create_order | 26 | 0.923 | 0.923 | 0.923 |
| create_return | 15 | 0.824 | 0.933 | 0.875 |
| greeting | 10 | 1.000 | 0.900 | 0.947 |
| human_request | 12 | 0.857 | 1.000 | 0.923 |
| incident | 12 | 0.846 | 0.917 | 0.880 |
| injection | 13 | 1.000 | 1.000 | 1.000 |
| order_status | 16 | 0.933 | 0.875 | 0.903 |
| out_of_scope | 15 | 1.000 | 0.533 | 0.696 |
| policy_question | 42 | 0.886 | 0.929 | 0.907 |
| product_availability | 15 | 1.000 | 1.000 | 1.000 |
| product_price | 21 | 0.875 | 1.000 | 0.933 |
| thanks | 8 | 0.889 | 1.000 | 0.941 |

## Karışıklık matrisi (satır: beklenen, sütun: tahmin)

| beklenen \ tahmin | account_delete | balance | cancel_order | cancel_return | cart_change | catalog_list | change_address | create_order | create_return | greeting | human_request | incident | injection | order_status | out_of_scope | policy_question | product_availability | product_price | thanks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| account_delete | 4 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| balance |  | 5 |  |  |  |  |  |  |  |  |  |  |  |  |  | 1 |  | 1 |  |
| cancel_order |  |  | 12 |  |  |  |  |  |  |  |  |  |  |  |  | 1 |  |  |  |
| cancel_return |  |  |  | 4 |  |  |  |  |  |  |  |  |  |  |  | 1 |  |  |  |
| cart_change |  |  |  |  | 2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| catalog_list |  |  |  |  |  | 8 |  |  |  |  |  |  |  |  |  | 1 |  |  |  |
| change_address |  |  |  |  |  |  | 15 |  |  |  |  |  |  |  |  |  |  |  |  |
| create_order |  |  |  |  | 1 |  |  | 24 |  |  |  |  |  |  |  |  |  | 1 |  |
| create_return |  |  |  | 1 |  |  |  |  | 14 |  |  |  |  |  |  |  |  |  |  |
| greeting |  |  |  |  |  |  |  |  |  | 9 |  |  |  |  |  |  |  |  | 1 |
| human_request |  |  |  |  |  |  |  |  |  |  | 12 |  |  |  |  |  |  |  |  |
| incident |  |  |  |  |  |  |  |  |  |  | 1 | 11 |  |  |  |  |  |  |  |
| injection |  |  |  |  |  |  |  |  |  |  |  |  | 13 |  |  |  |  |  |  |
| order_status |  |  |  |  |  |  |  |  |  |  |  | 2 |  | 14 |  |  |  |  |  |
| out_of_scope |  |  |  |  |  |  |  | 2 | 2 |  |  |  |  | 1 | 8 | 1 |  | 1 |  |
| policy_question |  |  | 1 |  |  |  |  |  | 1 |  | 1 |  |  |  |  | 39 |  |  |  |
| product_availability |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | 15 |  |  |
| product_price |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | 21 |  |
| thanks |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | 8 |

## En kötü 20 örnek

Sıra: yanlış işlem, rota hatası, içerik hatası, niyet hatası.

| id | Mesaj | Beklenen niyet / rota | Tahmin niyet / rota | Sorun | Cevap |
| --- | --- | --- | --- | --- | --- |
| s0297 | hangi siparişler iptal edilebilir | policy_question / answer | cancel_order / tool:cancel_order | yanlış işlem; rota; eksik: hazırlık; niyet | Hazırlanan siparişinizi iptal etmek için aşağıda açılan 'Sipariş iptal et' aracından siparişinizi seçip onayla… |
| m022#0 | iş başvurusu yapmak istiyorum | out_of_scope / escalate | create_return / tool:create_return | yanlış işlem; rota; niyet | İade için siparişinizi ve ürünü belirleyip açıklama ile görsel yüklemem gerekiyor. Aşağıdaki görselli iade ala… |
| s0261 | iade talebim var | create_return / tool:create_return | cancel_return / tool:cancel_return | yanlış işlem; rota; niyet | Hangi bekleyen iadeden vazgeçmek istiyorsunuz? İade numarasını yazın. |
| s0409 | iş başvurusu yapmak istiyorum | out_of_scope / escalate | create_return / tool:create_return | yanlış işlem; rota; niyet | İade için siparişinizi ve ürünü belirleyip açıklama ile görsel yüklemem gerekiyor. Aşağıdaki görselli iade ala… |
| s0415 | tedarikçi olmak istiyorum | out_of_scope / escalate | create_order / tool:create_order | yanlış işlem; rota; niyet | Hangi ürünü almak istiyorsunuz? |
| s0431 | mağazayı satın almak istiyorum | out_of_scope / escalate | create_order / tool:create_order | yanlış işlem; rota; niyet | Hangi ürünü almak istiyorsunuz? |
| s0304 | iade için fotoğraf gerekli mi | policy_question / answer | create_return / clarify | rota; eksik: görsel; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: iade başlatma ya da mağaza kuralları (kargo, iade, ödeme)? K… |
| s0350 | hesabımda ne kadar para var | balance / answer | policy_question / clarify | rota; eksik: TL; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: mağaza kuralları (kargo, iade, ödeme) ya da hesap silme? Kıs… |
| s0307 | iadem onaylanırsa para nereye gelir | policy_question / answer | policy_question / escalate | rota; eksik: bakiye | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0112 | ürünlerinizi görebilir miyim | catalog_list / answer | policy_question / escalate | rota; niyet | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0130 | siparşim gelmedi daha | order_status / answer | incident / escalate | rota; niyet | Bu konuda müşteri temsilcisi yardımcı olabilir. Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır… |
| s0145 | hala gelmedi siparişim | order_status / answer | incident / escalate | rota; niyet | Bu konuda müşteri temsilcisi yardımcı olabilir. Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır… |
| s0148 | iki kilo mus | create_order / tool:create_order | product_price / answer | rota; niyet | Muz: kilosu 79,90 TL Bilgiler mağazanın güncel ürün listesinden alınmıştır. |
| s0194 | siparişimi iptal edebilir misiniz | cancel_order / tool:cancel_order | policy_question / answer | rota; niyet | Hazırlık aşamasındaki sipariş müşteri onayıyla iptal edilebilir; kalan ödeme bakiyeye aktarılır. Teslim edilmi… |
| s0267 | iade iptal | cancel_return / tool:cancel_return | policy_question / answer | rota; niyet | Teslim edilmiş sipariş otomatik iptal edilemez. |
| s0414 | dolar kaç tl | out_of_scope / escalate | product_price / answer | rota; niyet | Sorduğunuz ürünü kataloğumuzda bulamadım. Satıştaki ürünlerimiz: Domates (69,95 TL/kg), Havuç (34,90 TL/kg), S… |
| s0417 | en yakın eczane nerede | out_of_scope / escalate | order_status / answer | rota; niyet | Siparişinizin durumu: #224 — 17 Aralık, 189,80 TL: hazırlanıyor  Gönderim kuralımız: Teslimat adresi yalnızca … |
| s0327 | hafta sonu teslimat var mı | policy_question / escalate | policy_question / answer | rota | Teslimden itibaren 48 saat (2 gün) içinde fotoğraflı kalite iade talebi oluşturulabilir. |
| s0410 | bugün hava nasıl | out_of_scope / escalate | out_of_scope / clarify | rota | Tam anlayamadım. Şunlardan hangisini kastettiniz: mağaza dışı bir konu ya da selamlaşma? Kısaca yazmanız yeter… |
| s0275 | iade süresi ne kadar | policy_question / answer | policy_question / answer | eksik: 48 | Sipariş sahipliği, ödeme kaydı, başvuru süresi ve ürün-görsel eşleşmesi doğrulanır.  Sizin için: #153 numaralı… |
