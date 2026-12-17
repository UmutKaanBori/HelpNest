# Yedekleme ve geri yükleme

HelpNest şu an iki SQLite dosyası kullanır:

| Dosya | Ortam değişkeni | İçerik |
|---|---|---|
| `manav_v2.db` | `MANAV_DB` | Mağaza tarafı: ürünler, siparişler, ledger, iadeler, müşteri oturumları |
| `helpnest.db` | `HELPNEST_DB` | Platform tarafı: mağazalar, üyeler, oturumlar, talepler, bilgi bankası |

İade fotoğrafları `MANAV_DB` klasöründeki `uploads/{mağazaId}/iade/` altında durur (eski kayıtlar `uploads/` kökünde). Mağaza ML dosyaları `HELPNEST_MODELS_DIR` altındadır. Tam yedek bu üç yerin birlikte alınmasıdır.

## Yedek alma

Uygulamayı durdurmaya gerek yoktur. `VACUUM INTO` okuma işlemi olarak çalışır ve tutarlı bir anlık kopya üretir.

```powershell
.venv\Scripts\python scripts/yedek.py yedekle --db manav_v2.db --db helpnest.db --hedef yedekler/
# uploads ve modeller için dosya kopyası:
robocopy uploads yedekler\uploads /E
robocopy helpnest_models yedekler\helpnest_models /E
```

Her yedeğin yanına `.sha256` dosyası yazılır. `yedekler/` klasörü kişisel veri içerir. Bu klasörü depoya eklemeyin, şifreli bir yerde saklayın.

Para sütunu geçişi (REAL → kuruş) çalışmadan önce uygulama kendisi de `<db>.before-kurus-<zaman>.bak` yedeği alır.

## Yedeği doğrulama

```powershell
.venv\Scripts\python scripts/yedek.py dogrula --db manav_v2.db --yedek yedekler\manav_v2-<zaman>.db
```

Betik yedeği geçici bir klasöre kopyalar ve üç kontrol yapar: SHA-256 eşleşmesi, `PRAGMA integrity_check` sonucu, tablo başına satır sayısının kaynakla aynı olması. Kaynak veritabanına yazmaz. Kaynak bu arada değiştiyse satır farkı görünür. Bu durumda doğrulamayı yedeği aldıktan hemen sonra yapın.

## Geri yükleme

1. Uygulamayı durdurun.
2. Mevcut dosyaları kenara alın (silmeyin): `manav_v2.db`, `helpnest.db` ve varsa `-wal` / `-shm` dosyaları.
3. Yedek dosyalarını özgün adlarıyla geri kopyalayın. `uploads/` ve model klasörünü de geri kopyalayın.
4. Uygulamayı başlatın ve `GET /health` yanıtını kontrol edin.
5. Panelde bir siparişi ve bir iade fotoğrafını açarak verinin geldiğini doğrulayın.

## Yapılan deneme

Prompt 09'da geliştirme sunucusunda (`.test-runs/p09-smoke`, Development ortamı) bir kez denendi:

1. Sunucu çalışırken smoke testi koşuldu (mağaza kaydı, PDF yükleme, sipariş, iade, aktarım).
2. `scripts/yedek.py deneme` ile canlı yedek alındı. Sonuç:

   | Dosya | Tablo | Satır | integrity_check | SHA-256 | Fark |
   |---|---|---|---|---|---|
   | manav.db | 17 | 36 | ok | eşleşti | yok |
   | hn.db | 19 | 104 | ok | eşleşti | yok |

3. Sunucu durduruldu. Özgün `.db`, `-wal` ve `-shm` dosyaları silindi, yerlerine yedekler kopyalandı.
4. Sunucu yedekten başlatıldı. `/health` 200 döndü (`durum: hazir`).
5. İzolasyon paketi (`--isolation`, 145 kontrol) geri yüklenmiş veritabanı üzerinde koşuldu. İlk koşuda 1 kontrol kaldı: hız sınırı testi 429 yerine 401 gördü. Muhtemel neden: az önceki smoke koşusunun istekleri aynı 1 dakikalık sayaç penceresine düşüyordu; neden ayrıca doğrulanmadı. 61 saniye bekleyip yeniden koşunca 145 kontrolün tamamı geçti.
6. Smoke paketi geri yüklenen veride ilk kontrollerden sonra "local storefront remains unbound before merchant setup" adımında durdu. Bu adım boş bir veritabanı bekler. Geri yüklenen veride ilk smoke koşusundan kalan mağaza bağlantısı olduğu için beklenen sonuç budur. Veri kaybı göstergesi değildir.

Denenmeyen: üretim ortamında, büyük veriyle ve `uploads/` klasörüyle birlikte tam geri yükleme. PostgreSQL'e geçilince bu belge `pg_dump` / `pg_restore` adımlarıyla güncellenmeli (bkz. `docs/altyapi-plani.md`).
