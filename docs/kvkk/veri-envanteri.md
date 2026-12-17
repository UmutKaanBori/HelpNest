# Veri envanteri (taslak, avukat onayı gerekir)

Kaynak: kod ve veritabanı şeması (Prompt 11). "Nerede" sütunu bugünkü kurulum içindir. Barındırma kararı verilince güncellenmeli.

| Veri | Kimin | Neden | Nerede | Ne kadar süre |
|---|---|---|---|---|
| Ad soyad, kullanıcı adı, şifre özeti (PBKDF2) | Mağaza sahibi ve ekip | Hesap ve yetkilendirme | `helpnest.db` → `users` | Hesap silinene kadar |
| Oturum belirteci özeti (SHA-256), TOTP sırrı | Mağaza ekibi | Oturum ve iki adımlı doğrulama | `helpnest.db` → `auth_sessions`, `users` | Oturum süresi / hesap silinene kadar |
| Yüz şablonu (embedding) | Mağaza yetkilisi | Yüz ile giriş (Development dışında kapalı) | `helpnest.db` → `store_authorized_faces` | Silinene kadar (**karar bekliyor**) |
| Ad, e-posta, adres, şifre özeti | Demo mağaza müşterisi | Sipariş ve teslimat | `manav_v2.db` → `kullanicilar`, `siparisler.adres` | "Verilerimi sil" ile silinir |
| Sipariş tutarı, kalemler, ledger | Demo mağaza müşterisi | Muhasebe ve iade hesabı | `manav_v2.db` → `siparisler`, `siparis_kalemleri`, `ledger` | Silmede anonimleştirilir; **yasal süre belirlenmeli** |
| İade fotoğrafı ve açıklaması | Müşteri | İade kararı, model iyileştirme | `uploads/{mağaza}/iade/`, `iadeler` | 6 ay (saklama işi), silmede hemen |
| Görüşme mesajları | Müşteri ve temsilci | Destek, temsilci aktarımı, raporlar | `helpnest.db` → `tickets`, `ticket_messages` | Kapandıktan 12 ay sonra |
| Niyet ve güven bilgisi | Görüşme | Model izleme (kayma) ve raporlar | `ticket_messages.meta` | Mesajla birlikte |
| Temsilci niyet etiketi (maskelenmiş mesaj) | Görüşme | Niyet modelini iyileştirme | `intent_feedback` | Süre belirlenmedi |
| WooCommerce müşteri kimliği, e-posta özeti (SHA-256) | WooCommerce müşterisi | Widget görüşmesini doğrulanmış müşteriye bağlama | `widget_customer_bindings` | 2 saat geçerli; görüşmeyle birlikte silinir |
| Denetim kaydı (araç, kaynak, sonuç; mesaj yok) | Müşteri, temsilci, sistem | Güvenlik ve hesap verebilirlik | `audit_log` | 24 ay |
| İade talebi (maskelenmiş neden) | WooCommerce müşterisi | Temsilci onayı | `return_requests` | Süre belirlenmedi |
| İstek logu (rota, durum, süre, istek kimliği) | — | İşletim ve hata ayıklama | Sunucu konsolu / log toplayıcı | Log altyapısına bağlı (belirlenmedi) |

Bu verilerin hiçbiri reklam veya üçüncü tarafla paylaşım için kullanılmaz. Yerel LLM (llama.cpp) aynı sunucuda çalışır. Mesajlar harici bir LLM servisine gönderilmez.
