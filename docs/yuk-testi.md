# Yük testi

## Senaryo

Hedef 50 mağaza ve dakikada 1.000 widget sohbet mesajıydı. Mesajların %10'u katalog aracını çağıran ürün soruları, %90'ı politika sorularıydı. Test 2 dakika sürdü ve açık döngüyle çalıştı: istekler, önceki isteğin yanıtı beklenmeden sabit hızla gönderildi.

- Koşturucu: `tests/LoadTest.cs` (`dotnet run --project tests/IntegrationTests.csproj -- --load`).
- Aynı senaryonun k6 sürümü `loadtest/k6-widget-chat.js` dosyasında. k6 bu bilgisayarda kurulu olmadığı için ölçüm C# koşturucusuyla yapıldı.
- Ham sonuç: `eval/results/load-latest.json`.

## Ortam

Ölçümün koşulları şunlardı. Gerçek barındırma ortamını temsil etmez.

- Geliştirme dizüstü bilgisayarı: Windows, 16 mantıksal çekirdek, .NET 10.0.16.
- Sunucu ve yük üreticisi aynı makinedeydi.
- `ASPNETCORE_ENVIRONMENT=Production`, ama Debug derlemesi. Release derlemesi ImageSharp lisans anahtarı istediği için kullanılamadı.
- SQLite, LLM kapalı, sunucu boş veritabanıyla başlatıldı.
- Hız sınırı yük için yükseltildi (`HELPNEST_RATE_CHAT`, `HELPNEST_RATE_AUTH`), çünkü yükün tamamı tek IP'den geliyordu.

## Sonuç (2026-12-17)

| Ölçüt | Tümü | Katalog aracı | Politika sorusu |
|---|---|---|---|
| İstek | 2.000 | 217 | 1.783 |
| Hata (5xx / bağlantı) | 0 | 0 | 0 |
| p50 | 28,1 ms | 29,0 ms | 28,1 ms |
| p95 | 33,1 ms | 33,3 ms | 33,1 ms |
| p99 | 36,5 ms | 35,9 ms | 36,5 ms |
| En uzun | 81,9 ms | 37,7 ms | 81,9 ms |

- Hedeflenen hız dakikada 1.000 mesajdı ve tutturuldu (2.000 mesaj, 120 sn).
- Sunucu CPU kullanımı ortalama %1,6, en yüksek %2,6 oldu (16 çekirdeğin toplamına göre). Bellek en fazla 396 MB'a çıktı.
- Bu yükte darboğaz görülmedi. Kapasite sınırı ölçülmedi: daha yüksek hız denenmedi.

## Bulunan sorun: soğuk sunucuda kayıt hatası

Kurulum adımında 50 mağaza sahibi kaydı aynı anda 4'erli gruplar hâlinde açıldı. Kayıtların 3'ü, yaklaşık 30 saniye bekledikten sonra HTTP 500 döndü. Bu yüzden yük 47 mağazayla koşuldu.

- Durum iki ayrı boş sunucuda tekrarlandı: her ikisinde de 50 kayıttan 3'ü başarısız oldu.
- Isınmış sunucuda 8 eşzamanlı kayıt, ardından 8 eşzamanlı kayıt + PDF yükleme hatasız geçti.
- 30 saniye, SQLite bağlantı zaman aşımıyla aynı süre. Bu nedenle en olası açıklama yazma kilidi beklemesidir: ilk kayıtlarda şema oluşturma ve model yükleme ile eşzamanlı yazmalar çakışıyor olabilir.
- Kök neden kanıtlanmadı. Hata logda ayrıntısız görünüyor.
- Önerilen çözümler: kayıt yolunu tek işlemde toplamak, açılışta şemayı istekten önce hazırlamak (ısıtma) ve uzun vadede PostgreSQL'e geçmek (Prompt 09, `docs/altyapi-plani.md`).

## Ölçülmeyenler

- Gerçek ağ gecikmesi ve uzak istemci.
- LLM açıkken süreler.
- Görsel iade (fotoğraf yükleme) yükü.
- Eşzamanlı temsilci paneli kullanımı.
- Saatlerce süren dayanıklılık testi.
- Linux kapsayıcı içinde performans.
