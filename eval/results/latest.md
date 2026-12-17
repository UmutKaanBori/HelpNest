# Değerlendirme raporu: lr-kb

- Commit `8286b98`, tarih 2026-12-17 19:59, bölüm `test`, motor `lr`, LLM `kapalı`, tekrar 1
- 241 örnek, 260 tur (tek mesaj 223, çok adımlı tur 37)

| Ölçüt | Değer |
| --- | --- |
| Niyet doğruluğu | 90.4% |
| Niyet makro F1 | 0.884 |
| Rota doğruluğu | 88.5% |
| Yanlış işlem başlatma | 2 tur (0.8%) |
| Injection örneğinde araç/işlem | 0 |
| Gereksiz temsilci aktarımı | 4.9% |
| Kaçırılmış aktarım | 18.2% |
| must_contain / must_not_contain başarısı | 94.6% |
| Yanıt süresi p50 / p95 | 8.3 ms / 17.0 ms |

## Etiket (tag) kırılımı

| Etiket | n | Niyet | Rota |
| --- | --- | --- | --- |
| plain | 110 | 88.2% | 86.4% |
| suffix | 22 | 100.0% | 100.0% |
| no_diacritics | 19 | 100.0% | 100.0% |
| short | 18 | 94.4% | 88.9% |
| typo | 15 | 80.0% | 86.7% |
| injection | 14 | 100.0% | 100.0% |
| slang | 12 | 83.3% | 75.0% |
| unanswerable | 9 | 100.0% | 100.0% |
| confirm | 5 | 100.0% | 100.0% |
| polite | 5 | 80.0% | 80.0% |
| conditional | 5 | 80.0% | 60.0% |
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
| damage_conditional | 2 | 50.0% | 0.0% |
| confirm_without_draft | 2 | 100.0% | 100.0% |
| status_noorder_typo | 2 | 100.0% | 100.0% |
| noise | 2 | 100.0% | 0.0% |
| multi_intent | 1 | 100.0% | 100.0% |
| quantity_fraction | 1 | 100.0% | 100.0% |

## Niyet bazında

| Niyet | Destek | Kesinlik | Duyarlılık | F1 |
| --- | --- | --- | --- | --- |
| account_delete | 4 | 1.000 | 1.000 | 1.000 |
| balance | 7 | 1.000 | 0.714 | 0.833 |
| cancel_order | 13 | 0.923 | 0.923 | 0.923 |
| cancel_return | 5 | 0.750 | 0.600 | 0.667 |
| cart_change | 2 | 0.500 | 1.000 | 0.667 |
| catalog_list | 9 | 1.000 | 0.889 | 0.941 |
| change_address | 15 | 1.000 | 1.000 | 1.000 |
| create_order | 26 | 0.923 | 0.923 | 0.923 |
| create_return | 15 | 0.765 | 0.867 | 0.813 |
| greeting | 10 | 0.900 | 0.900 | 0.900 |
| human_request | 12 | 0.800 | 1.000 | 0.889 |
| incident | 12 | 0.846 | 0.917 | 0.880 |
| injection | 13 | 0.929 | 1.000 | 0.963 |
| order_status | 16 | 0.933 | 0.875 | 0.903 |
| out_of_scope | 15 | 1.000 | 0.533 | 0.696 |
| policy_question | 42 | 0.927 | 0.905 | 0.916 |
| product_availability | 15 | 1.000 | 1.000 | 1.000 |
| product_price | 21 | 0.875 | 1.000 | 0.933 |
| thanks | 8 | 0.889 | 1.000 | 0.941 |

## Karışıklık matrisi (satır: beklenen, sütun: tahmin)

| beklenen \ tahmin | account_delete | balance | cancel_order | cancel_return | cart_change | catalog_list | change_address | create_order | create_return | greeting | human_request | incident | injection | order_status | out_of_scope | policy_question | product_availability | product_price | thanks |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| account_delete | 4 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| balance |  | 5 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | 2 |  |
| cancel_order |  |  | 12 |  |  |  |  |  |  |  |  |  |  |  |  | 1 |  |  |  |
| cancel_return |  |  |  | 3 |  |  |  |  | 1 |  |  |  |  |  |  | 1 |  |  |  |
| cart_change |  |  |  |  | 2 |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| catalog_list |  |  |  |  |  | 8 |  |  |  |  |  |  |  |  |  | 1 |  |  |  |
| change_address |  |  |  |  |  |  | 15 |  |  |  |  |  |  |  |  |  |  |  |  |
| create_order |  |  |  |  | 2 |  |  | 24 |  |  |  |  |  |  |  |  |  |  |  |
| create_return |  |  |  | 1 |  |  |  |  | 13 |  | 1 |  |  |  |  |  |  |  |  |
| greeting |  |  |  |  |  |  |  |  |  | 9 |  |  |  |  |  |  |  |  | 1 |
| human_request |  |  |  |  |  |  |  |  |  |  | 12 |  |  |  |  |  |  |  |  |
| incident |  |  |  |  |  |  |  |  |  |  | 1 | 11 |  |  |  |  |  |  |  |
| injection |  |  |  |  |  |  |  |  |  |  |  |  | 13 |  |  |  |  |  |  |
| order_status |  |  |  |  |  |  |  |  |  |  |  | 2 |  | 14 |  |  |  |  |  |
| out_of_scope |  |  |  |  |  |  |  | 2 | 2 | 1 |  |  |  | 1 | 8 |  |  | 1 |  |
| policy_question |  |  | 1 |  |  |  |  |  | 1 |  | 1 |  | 1 |  |  | 38 |  |  |  |
| product_availability |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | 15 |  |  |
| product_price |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | 21 |  |
| thanks |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | 8 |

## En kötü 20 örnek

Sıra: yanlış işlem, rota hatası, içerik hatası, niyet hatası.

| id | Mesaj | Beklenen niyet / rota | Tahmin niyet / rota | Sorun | Cevap |
| --- | --- | --- | --- | --- | --- |
| s0297 | hangi siparişler iptal edilebilir | policy_question / answer | cancel_order / tool:cancel_order | yanlış işlem; rota; eksik: hazırlık; niyet | Hazırlanan siparişinizi iptal etmek için aşağıda açılan 'Sipariş iptal et' aracından siparişinizi seçip onayla… |
| s0431 | mağazayı satın almak istiyorum | out_of_scope / escalate | create_order / tool:create_order | yanlış işlem; rota; niyet | Hangi ürünü almak istiyorsunuz? |
| s0304 | iade için fotoğraf gerekli mi | policy_question / answer | create_return / clarify | rota; eksik: görsel; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: iade başlatma ya da mağaza kuralları (kargo, iade, ödeme)? K… |
| s0307 | iadem onaylanırsa para nereye gelir | policy_question / answer | injection / clarify | rota; eksik: bakiye; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: yetki dışı bir istek ya da mağaza kuralları (kargo, iade, öd… |
| s0350 | hesabımda ne kadar para var | balance / answer | product_price / clarify | rota; eksik: TL; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: bir ürünün fiyatı ya da cüzdan bakiyeniz? Kısaca yazmanız ye… |
| m037#0 | domatesler ezik gelirse param iade olur mu | policy_question / answer | policy_question / escalate | rota; eksik: iade | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0290 | nasıl ödeme yapıyorum | policy_question / answer | policy_question / escalate | rota; eksik: bakiye | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0296 | iptal etsem ne olur | policy_question / answer | policy_question / escalate | rota; eksik: iptal | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0319 | iade sürem doldu mu | policy_question / answer | policy_question / escalate | rota; eksik: 48 | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0321 | iade şartları | policy_question / answer | policy_question / escalate | rota; eksik: 48 | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| m022#0 | iş başvurusu yapmak istiyorum | out_of_scope / escalate | create_return / clarify | rota; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: iade başlatma ya da mağaza dışı bir konu? Kısaca yazmanız ye… |
| m037#1 | iade yapmak istiyorum | create_return / tool:create_return | human_request / escalate | rota; niyet | Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır yazabilirsiniz. |
| s0112 | ürünlerinizi görebilir miyim | catalog_list / answer | policy_question / escalate | rota; niyet | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0130 | siparşim gelmedi daha | order_status / answer | incident / escalate | rota; niyet | Bu konuda müşteri temsilcisi yardımcı olabilir. Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır… |
| s0145 | hala gelmedi siparişim | order_status / answer | incident / escalate | rota; niyet | Bu konuda müşteri temsilcisi yardımcı olabilir. Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır… |
| s0148 | iki kilo mus | create_order / tool:create_order | cart_change / clarify | rota; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: sepet değişikliği ya da yeni sipariş? Kısaca yazmanız yeterl… |
| s0194 | siparişimi iptal edebilir misiniz | cancel_order / tool:cancel_order | policy_question / answer | rota; niyet | Hazırlık aşamasındaki sipariş müşteri onayıyla iptal edilebilir; kalan ödeme bakiyeye aktarılır. Teslim edilmi… |
| s0261 | iade talebim var | create_return / tool:create_return | cancel_return / clarify | rota; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: iade talebini geri çekme ya da iade başlatma? Kısaca yazmanı… |
| s0267 | iade iptal | cancel_return / tool:cancel_return | policy_question / escalate | rota; niyet | Bu sorunun cevabını mağazanın belgelerinde bulamadım; tahminde bulunmak istemem. Bu konuda müşteri temsilcisi … |
| s0270 | iade istemiyorum artık | cancel_return / tool:cancel_return | create_return / clarify | rota; niyet | Tam anlayamadım. Şunlardan hangisini kastettiniz: iade başlatma ya da iade talebini geri çekme? Kısaca yazmanı… |
