# Altyapı durumu ve plan (Prompt 09)

Bu belge Prompt 09'da yapılanları ve yapılamayanları ayırır. Yapılamayanların nedeni çoğunlukla aynıdır: bu bilgisayarda Docker ve PostgreSQL kurulu değil (`docker` ve `psql` komutları bulunamadı). Kurulum kararı kullanıcıya bırakıldı.

## 1. Para: yapıldı

- Tüm tutarlar `INTEGER` kuruş ve `para_birimi = 'TRY'` olarak tutulur: `urunler.fiyat_kurus`, `siparisler.toplam_kurus` / `kargo_kurus`, `siparis_kalemleri.birim_fiyat_kurus`, ledger ve politika eşikleri.
- Eski `REAL` sütunlu veritabanı açıldığında `CommerceTools.MigrateMoneyToKurus` çalışır. Önce `VACUUM INTO` ile yedek alır, sonra değerleri `ROUND(x*100)` ile kuruşa çevirir ve eski sütunları siler.
- Gösterim tek yerden yapılır: `CommerceTools.Tl(kuruş)`.
- `tests/MoneyTests.cs` dosyasındaki testler şunları kontrol eder: 0,1 + 0,2 toplamının tam 30 kuruş olması, kalemler + kargo = toplam = ledger borcu eşitliği, iade ve iptalin ödenen tutarı aşmaması, hiçbir para sütununun REAL kalmaması.

## 2. Dosya deposu: yerel yapıldı, S3 yazılmadı

- `HelpNest/FileStore.cs` dosyasında `IFileStore` arayüzü ve `LocalFileStore` uygulaması var. Yerleşim `uploads/{mağazaId}/{kategori}/{ad}` şeklindedir. Dosya adında yol geçişi (`..`, `/`) reddedilir. `Sign` / `Verify` ile mağazaya ve dosya adına bağlı, süreli HMAC belirteci üretilir. Anahtar `HELPNEST_FILE_SIGNING_KEY` değişkeninden okunur, verilmezse her açılışta rastgele üretilir.
- İade fotoğrafları bu depodan kaydedilir, okunur ve silinir. Hesap silmede fotoğraflar hem önekli hem eski düz yerleşimden silinir. Eski `uploads/{ad}` dosyaları okunmaya devam eder.
- Politika PDF'leri dosya olarak saklanmaz. Metin ve parçalar veritabanına yazılır, bu yüzden depoya taşınacak PDF dosyası yoktur. Mağaza ML dosyaları hâlâ `HELPNEST_MODELS_DIR` altında doğrudan diskte durur.
- S3 uyumlu uygulama (R2, MinIO, Azure Blob) yazılmadı. MinIO ile yerel test için Docker gerekir. Önerilen yol: `AWSSDK.S3` ile `S3FileStore : IFileStore`, `Sign` için S3 presigned URL. Mevcut `LocalFileStore` testleri aynı arayüz sözleşmesine karşı ikinci uygulamada da çalıştırılmalı.

## 3. Arka plan işleri: süreç içi kuyruk var, kalıcı kuyruk yok

- Bugünkü durum: `KnowledgeService.QueueWarm` tek işçili bir `Channel` kuyruğudur. PDF yükleme isteği metin çıkarımı, parçalama ve politika modeli eğitimini istek içinde yapar. Embedding vektörleri ve arama indeksi kuyruğa alınır. İşçi "database is locked" hatasında artan beklemeyle 5 kez dener.
- Durum: `GET /api/knowledge/index-status` uç noktası `sirada`, `indeksleniyor`, `hazir`, `hata` veya `bilinmiyor` döndürür. Panel PDF yükledikten sonra bu durumu sorgular ve düğmede "İndeksleme sırada…" / "İndeksleniyor…" gösterir. Smoke testi PDF yüklendikten sonra durumun `hazir` olduğunu doğrular.
- Eksikler:
  - Kuyruk bellekte tutulur, yeniden başlatmada kaybolur. Indeks bir sonraki istekte yeniden kurulduğu için veri kaybı olmaz.
  - Çok sunuculu çalışmada her sunucu kendi kuyruğunu işler.
  - Politika modeli eğitimi, soru kümeleme ve saklama süresi silme işleri kuyruğa alınmadı.
- PostgreSQL'e geçince önerilen yapı: `platform.jobs(id, store_id, kind, payload jsonb, state, attempts, run_after, locked_by, locked_at, error)` tablosu ve bunu `SELECT … FOR UPDATE SKIP LOCKED` ile işleyen bir `BackgroundService`. Hangfire yerine bu seçildi. Ek bağımlılık getirmez ve mevcut ham SQL yapısına uyar.

## 4. PostgreSQL: yapılmadı, plan

Neden yapılmadı: Docker ve PostgreSQL kurulu değil. Testcontainers da Docker ister. Kurulum kullanıcının kararıdır.

Önerilen tasarım:

- **Tek veritabanı, iki şema:** `commerce` (bugünkü `manav_v2.db`) ve `platform` (bugünkü `helpnest.db`, kodda `hn.` öneki). Gerekçe: bugünkü `ATTACH … AS hn` sorguları `hn.tablo` yazımıyla zaten iki ad alanı kullanıyor. `hn.` → `platform.` değişimi sorguları en az değiştirir. Şemalar arası JOIN'ler (ör. hesap silmede `hn.ticket_messages`) tek veritabanında çalışmaya devam eder.
- **Migration aracı: DbUp.** Gerekçe: kod ham SQL kullanıyor. DbUp sürümlü `.sql` dosyalarını sırayla çalıştırır ve EF Core modeli gerektirmez. `CREATE TABLE IF NOT EXISTS` ve çalışma anındaki `ALTER TABLE` blokları `db/migrations/0001_baslangic.sql`, `0002_kurus.sql` vb. dosyalara taşınır.
- **Veri taşıma betiği:** her tabloyu SQLite'tan okuyup `COPY` ile PostgreSQL'e yazar, ardından iki doğrulama yapar: tablo başına satır sayısı eşitliği ve kullanıcı başına `sum(ledger)` eşitliği. `scripts/yedek.py` içindeki satır sayımı bu doğrulamanın temelidir.
- **Row Level Security:** mağaza verisi taşıyan her tabloda `store_id` sütunu ve `USING (store_id = current_setting('app.store_id')::bigint)` politikası. Her istek bağlantısında `SET LOCAL app.store_id = …` çalıştırılır. Uygulama rolü `NOBYPASSRLS` olmalı. Bugünkü izolasyon paketi (147 kontrol) bu katmanın üstünde değişmeden çalışmalı.
- **SQLite'a özgü yazımlar:** `datetime('now')`, `INSERT OR IGNORE`, `last_insert_rowid()`, `PRAGMA` sorguları, `sqlite_master` kontrolleri. Bunlar taşımada değişecek yerlerdir.

Gereken karar: Docker Desktop mı, yerel PostgreSQL kurulumu mu?

## 5. Modüler kod: yapılmadı

Bugünkü boyutlar: `Program.cs` 2052 satır, `StoreApi.cs` 1602, `PdfKnowledgeService.cs` 1016, `PolicyMlEngine.cs` 665 satır. Kabul kriterleri `Program.cs` için 300, diğer dosyalar için 600 satır sınırı koyuyor.

Neden yapılmadı: `Program.cs` üst düzey ifadelerle yazılmış. Uç noktalar `RequireAuth`, `OpenDb`, `GetStoreByOwner`, `modelCache` gibi yerel fonksiyon ve değişkenleri kapanış (closure) olarak kullanıyor. Bölmek için önce bunları bir `AppServices` nesnesine toplamak, sonra uç nokta gruplarını `Endpoints/*.cs` altında `MapX(this WebApplication, AppServices)` uzantılarına taşımak gerekir. Bu, yüzlerce satırın taşınması demek ve her adımda tam test koşusu ister. Prompt 10–12 öncesinde bu riski almak yerine ayrı bir iş olarak bırakıldı.

Önerilen sıra (her adım ayrı commit, her adımda 183 test + smoke + izolasyon):

1. `AppServices` (veritabanı yolları, `RequireAuth`, `GetStoreByOwner`, model önbelleği).
2. `Endpoints/Auth.cs`, `Endpoints/Knowledge.cs`, `Endpoints/Models.cs`, `Endpoints/Inbox.cs`, `Endpoints/Widget.cs`.
3. `StoreApi.cs` → `Endpoints/Orders.cs`, `Endpoints/Returns.cs`, `Endpoints/Customer.cs`.
4. `Domain/Money.cs`, `Domain/Returns.cs`: saf kurallar, veritabanı yok.
5. `ML/` ve `Infrastructure/` klasörlerine dosya taşıma (yalnızca ad alanı değişir).
