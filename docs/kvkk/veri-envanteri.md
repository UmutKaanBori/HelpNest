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
| WooCommerce iade fotoğrafı ve maskelenmiş açıklama | WooCommerce müşterisi | İade kararı (sahip) | `uploads/{mağaza}/woo-iade/`, `woo_returns` | Karardan 180 gün sonra fotoğraf silinir |
| İade fotoğrafının algısal özeti (pHash/dHash, 64 bit; fotoğraf değil) | WooCommerce müşterisi | Aynı fotoğrafın başka talepte tekrar kullanılmasını sahibe bildirmek (Prompt 04) | `woo_return_photo_hashes` | Fotoğrafla birlikte silinir |
| Kötüye kullanım uyarısı ve sahibin geri bildirimi | WooCommerce müşterisi (talep üzerinden) | Sahibe inceleme önerisi; uyarı kesinliğini ölçmek | `woo_return_alerts` | Süre belirlenmedi (talep kaydıyla birlikte) |
| Site sayfası metni (yayımlanmış sayfa, yazı, ürün açıklaması) | Mağaza (herkese açık içerik) | Asistanın siteden öğrenmesi (Prompt 05) | `site_pages`, `site_chunks`, `site_products` | Sayfa silinince ya da hariç tutulunca silinir. Sepet/ödeme/hesap, şifreli, taslak, özel ve noindex sayfalar alınmaz |
| Öneri ve sepet olayları (görüşme, ürün, tür, zaman; müşteri yalnızca mağazaya özel 16 karakterlik özet) | WooCommerce müşterisi | Satış katkısı raporu ve bekletme grubu deneyi (Prompt 06) | `rec_events`, `rec_attributions` | Süre belirlenmedi (rapor için aylık) |
| Öneri modeli eğitim verisi (sipariş tarihi + ürün kimlikleri; ad, adres, e-posta alınmaz) | WooCommerce müşterisi | Birlikte alınanlar modelini yeniden eğitmek | Kalıcı saklanmaz; eğitim sırasında geçici CSV, sonra silinir. Çıktı yalnızca ürün tablosudur | Eğitimden sonra silinir |
| Soru eğilimi: günlük küme sayımları ve kümelere atanamayan mesajların maskelenmiş metni + vektörü (Prompt 07) | Müşteri (mesajlardan) | Soru eğilimi ve yeni konu önerisi | `qt_centers`, `qt_counts`, `qt_pending` | Sayımlar 70 gün; bekleyen mesajlar kümeye girene ya da 30 gün sonra silinir (silme işi henüz yok, süre **belirlenmeli**) |
| Ürün yorumu metni (maskelenmiş, yorumcu adı alınmaz) | WooCommerce müşterisi | Yorum analizi | Kalıcı saklanmaz; her ekran açılışında WooCommerce'ten okunur | Saklanmaz |
| İstek logu (rota, durum, süre, istek kimliği) | — | İşletim ve hata ayıklama | Sunucu konsolu / log toplayıcı | Log altyapısına bağlı (belirlenmedi) |

Bu verilerin hiçbiri reklam veya üçüncü tarafla paylaşım için kullanılmaz. Yerel LLM (llama.cpp) aynı sunucuda çalışır. Mesajlar harici bir LLM servisine gönderilmez.

## İade kötüye kullanımı uyarıları (eklenti seti Prompt 04)
- Uyarılar **otomatik karar değildir** (KVKK m.11): talebin durumunu değiştirmez, müşteriye gösterilmez. Yalnızca sahip ve temsilci görür, kararı sahip verir. Müşteri profili, puanı ya da kara liste tutulmaz. Oran sinyali her talepte WooCommerce sipariş sayılarından yeniden hesaplanır ve saklanmaz; yalnızca gerekçe metni uyarıda kalır.
- **Mağazalar arası özet karşılaştırması: KAPALI. Karar: beklemede.** Açılırsa yalnızca 64 bitlik özetler karşılaştırılır; fotoğraf ve müşteri bilgisi paylaşılmaz. Yine de başka bir veri sorumlusunun (diğer mağazanın) müşterisine ait bir sinyalin işlenmesi anlamına gelir. Bu nedenle açık rıza ya da meşru menfaat değerlendirmesi, aydınlatma metni güncellemesi ve mağazalar arası sözleşme gerekir. Ürün sahibi ve avukat karar verene kadar kod bu karşılaştırmayı yapmaz (mağaza izolasyonu testle doğrulanıyor).
