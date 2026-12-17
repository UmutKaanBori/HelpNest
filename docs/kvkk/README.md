# KVKK belgeleri (taslak)

> **Bu klasördeki tüm metinler taslaktır.** Yazılımcı tarafından, kodun gerçekte ne yaptığına bakılarak hazırlandı. Hukuki görüş değildir. Yayımlanmadan, mağazalarla paylaşılmadan veya sözleşmeye eklenmeden önce **KVKK alanında yetkin bir avukatın onayı gerekir.** Saklama süreleri (özellikle muhasebe kayıtları) mali müşavir ve avukatla birlikte belirlenmelidir.

| Belge | Amaç |
|---|---|
| [veri-envanteri.md](veri-envanteri.md) | Hangi veri, neden, ne kadar süre, nerede tutuluyor |
| [aydinlatma-metni.md](aydinlatma-metni.md) | Widget'ta bağlantısı verilen müşteri aydınlatma metni şablonu (`/aydinlatma.html`) |
| [veri-isleyen-sozlesmesi.md](veri-isleyen-sozlesmesi.md) | HelpNest (veri işleyen) ile mağaza (veri sorumlusu) arasındaki sözleşme şablonu |

## Kodda uygulananlar

- **Saklama işi** (`RetentionJob`, günde bir): kapalı görüşmeler 12 ay, iade fotoğrafları 6 ay, denetim kaydı 24 ay sonra silinir. Süreler `HELPNEST_RETENTION_TICKET_DAYS`, `HELPNEST_RETENTION_PHOTO_DAYS` ve `HELPNEST_RETENTION_AUDIT_DAYS` ortam değişkenleriyle değiştirilir. Testi `tests/OpsTests.cs` dosyasında.
- **Verilerimi sil** (`DELETE /me`, şifreyle yeniden doğrulama): ad, e-posta, adres, şifre, görüşmeler, oturumlar, iade fotoğrafları ve açıklamaları silinir. Sipariş tutarları ve ledger, kişiyle bağı koparılarak tutulur. Yanıtta silinenler ve tutulanlar listelenir. Sohbette "hesabımı sil" yazan müşteri bu akışa yönlendirilir. Testi `tests/Program.cs` dosyasında.
- **Loglar:** yalnızca yöntem, rota şablonu, durum, süre ve istek kimliği yazılır. Mesaj, sorgu dizgesi ve yol değerleri yazılmaz. Birim testi var, CI'da sunucu logu taranır.
- **ML verisi:** temsilci niyet etiketlerinde mesaj kişisel veriden arındırılarak (`PiiMasker`) saklanır.
- **Yüz ile giriş:** biyometrik veri özel nitelikli kişisel veridir. Kullanıcı kararı gelene kadar Development dışında kapalıdır (`HELPNEST_FACE_LOGIN`). Kayıtlı yüz şablonlarını listeleme ve silme açık kalır.

## Açık konular (karar ve hukuki onay bekliyor)

1. **Yüz ile giriş:** (a) tamamen kaldırılması ya da (b) varsayılan kapalı + açık rıza + şablonların şifreli saklanması. Bugün şablonlar veritabanında şifrelenmeden duruyor.
2. **İade fotoğraflarının model eğitiminde kullanımı:** etiket kuyruğu (Prompt 06) fotoğrafları kullanıyor. Ayrı rıza metni ve rıza kaydı henüz yok.
3. **Barındırma yeri:** sunucu yurt dışındaysa yurt dışına aktarım hükümleri uygulanır. Barındırma kararı verilmedi.
4. **Muhasebe kayıtlarının saklama süresi:** ledger ve sipariş tutarları süresiz tutuluyor. Yasal süre belirlenip saklama işine eklenmeli.
5. **WooCommerce müşterisinin silme talebi:** HelpNest tarafındaki kayıtlar (bağlantı, iade talebi, görüşme) mağaza sahibinin talebiyle silinebilir olmalı. WordPress'in kişisel veri silme aracıyla bütünleşme yapılmadı.
