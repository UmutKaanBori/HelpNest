# Kimlik, roller ve mağaza izolasyonu (Prompt 08)

## Seçim: PBKDF2 hesap tablosu + veritabanında özeti alınmış oturum anahtarları
ASP.NET Core Identity yerine mevcut `users` tablosu (PBKDF2) korundu. Oturum anahtarları `auth_sessions` tablosunda yalnızca SHA-256 özeti olarak saklanır; son kullanma (12 saat; `HELPNEST_SESSION_HOURS` ile değişir, demo betiği 1 yıl kullanır), son görülme ve iptal alanları vardır.
Gerekçe: mevcut şifreler geçiş gerektirmeden çalışır. Widget ve mağaza tarafındaki Bearer belirteç akışı değişmez. Identity'nin şema ve çerez modeli projenin ham SQL yapısına ek bir katman getirirdi. Veritabanı sızsa bile özetten oturum üretilemez.
Mağaza müşterilerinin oturumları da kalıcıdır (`customer_sessions`, mağaza veritabanında, özetli).

## Geçiş adımları (otomatik, tekrar çalıştırılabilir)
1. Uygulama açılışında `Identity.EnsureSchema`, `auth_sessions`, `store_members`, `store_invites` ve `user_totp` tablolarını oluşturur.
2. Her mevcut mağazanın sahibi (`stores.owner_id`), `store_members` tablosuna `owner` rolüyle eklenir (`INSERT OR IGNORE`). Veri silinmez.
3. Eski bellek içi oturumlar geçerliliğini yitirir: kullanıcılar bir kez yeniden giriş yapar. Bundan sonra sunucu yeniden başlasa da oturumlar düşmez (elle doğrulandı; `tests/IdentityTests.cs`).
4. Mevcut şifre özetleri değişmez.

## Roller
| Rol | Okuma | Görüşme yanıtı, üstlenme, kapatma, iade/sipariş incelemesi, niyet etiketi | Ayarlar, belgeler, modeller, ekip |
| --- | --- | --- | --- |
| `viewer` | evet | hayır | hayır |
| `agent` | evet | evet | hayır |
| `owner` | evet | evet | evet |

Kural `RolePolicy` sınıfında: GET herkese, belirli yazma yolları temsilciye, geri kalan **her yazma** (yeni uç noktalar dahil) sahibe. Platform yöneticisi rolü bu sürümde yok; görsel model etkinleştirme şimdilik mağaza sahibinde.

Ekip: `POST /api/team/invites` (7 gün geçerli, tek kullanımlık; e-posta servisi seçilmediği için bağlantı panelde gösterilir), `POST /api/auth/accept-invite`, `PUT/DELETE /api/team/members/{id}` (son sahip çıkarılamaz), `POST /api/team/members/{id}/revoke-sessions`.
İki adımlı doğrulama (TOTP, RFC 6238): `POST /api/auth/totp/setup` ve `/enable`. Açıksa girişte `totp` kodu istenir.

## Kötüye kullanıma karşı
- Hız sınırı (IP başına, dakikada): giriş/kayıt 10, sohbet 60, işlem araçları 30. `HELPNEST_RATE_AUTH`, `HELPNEST_RATE_CHAT`, `HELPNEST_RATE_TOOLS` ile ayarlanır. Aşılınca 429.
- Başarısız girişlerde artan bekleme: kullanıcı adı ve IP için ayrı ayrı, 5. hatadan sonra 2^(n-5) sn, en fazla 15 dk.
- Yerel demo kolaylığı (`/api/merchant/demo-session`) yalnızca `Development` ortamında. `baslat.bat` artık `ASPNETCORE_ENVIRONMENT=Development` ayarlar. Üretimde ortam değişkeni `Production` olmalıdır.

## Mağaza bağlamı
- Yönetim uç noktalarında mağaza yalnızca doğrulanmış üyelikten (`Identity.MembershipOf`) türetilir. Widget uç noktalarında anahtardan veya imzalı widget belirtecinden türetilir. İstek gövdesindeki `storeId`'ye güvenilmez.
- `PanelApi` aynı kuralla `Caller` nesnesi alır.

## İzolasyon test takımı (`tests/IsolationTests.cs`, CI'da zorunlu)
İki mağaza (A ve B), A'ya davetle eklenen temsilci ve izleyici, B'ye bağlı demo mağaza müşterisi ve ikinci bir müşteri kurulur. Bütün uç noktalar `/api/_endpoints`'ten (yalnızca Development) keşfedilir ve her biri `tests/isolation-endpoints.json`'da sınıflandırılmış olmalıdır. Sınıflandırılmamış yeni bir uç nokta testi kırar. Denetimler:
- Kimliksiz erişim reddedilir.
- A'nın oturumuyla B'nin kaynak kimlikleri (görüşme, SSS, sipariş, öneri, kullanıcı) denenir: yanıt 2xx olamaz ve B'ye ait hiçbir işaret içeremez.
- Liste uç noktalarında B verisi görünmez.
- Müşteri X, B müşterisinin siparişine, iadesine ve görüşmesine erişemez.
- A'nın widget anahtarıyla B'nin görüşmesi açılamaz.
- A'nın sohbeti ve bilgi bankası önizlemesi B'nin politika cümlesini aday yapmaz.
- Roller, oturum iptali, giriş beklemesi ve hız sınırı da sınanır.

Son yerel çalıştırma: 101 uç nokta, 145 denetim, hepsi geçti.

## Açık kalanlar (dürüst durum)
- **Demo mağaza tabloları** (`urunler`, `kullanicilar`, `siparisler`, `iadeler`, `ledger`) hâlâ tek mağazalıdır. `siparisler.store_id` var, diğerlerinde `store_id` yok. `CommerceTools.Store()` demo mağazayı tek widget anahtarından bulur. Demo vitrin tek bir mağazanın kendi sitesini temsil ettiği için izolasyon testleri bunu aşmıyor. Yine de Manavınız benzeri birden çok "yerel" mağazanın aynı veritabanını paylaşması için tablolara `store_id` eklenmeli. Bu iş Prompt 09'daki PostgreSQL geçişiyle birlikte yapılacak.
- Dosyalar (iade fotoğrafları, PDF'ler) ve mağaza model dosyaları henüz mağaza önekli klasörlere ayrılmadı (Prompt 09 `IFileStore`).
- Platform yöneticisi rolü yok.
