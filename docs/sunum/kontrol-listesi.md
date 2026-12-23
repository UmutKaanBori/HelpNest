# Sunum öncesi kontrol listesi

Senaryo: `docs/sunum-senaryosu.md`. Bilgisayar ölçümü ve kapatılacak programların gerekçesi: `docs/sunum-bilgisayari.md`.

## Sunumdan 1 saat önce
- [ ] Güç adaptörü takılı, pil tasarruf modu kapalı. Windows bildirimleri kapalı (Odak yardımı).
- [ ] **Kapatılacak programlar:** oyunlar ve ekran kartı kullanan her program, gereksiz Chrome/Edge pencereleri, Telegram, Claude masaüstü uygulaması, NVIDIA Overlay, gerekmiyorsa kod düzenleyici.
- [ ] İnternet gerekmez. Wi-Fi kapalıyken de çalışmalı (kurulum WordPress'te dış istekleri engeller; `tests/wp-e2e/prova.py` dış isteği engelleyip sayar). Gerçek "ağ kapalı" denemesi **beklemede** (bkz. `DEGISIKLIKLER.md` Prompt 09).
- [ ] Yedek video USB'de ve bilgisayarda; kaydedilmiş klipler açılıyor.

## Başlatma sırası
1. Veritabanı ve WordPress (PHP 8090 ve 8092): `. .\tools\wp-dev\ortak.ps1; Start-Db; Start-Web`
2. HelpNest: `powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo\helpnest-baslat.ps1` (LLM kapalı başlar).
3. Kontrol: `http://127.0.0.1:5095/health` açılıyor ve `llm.mode: off`; `http://127.0.0.1:8090` mağaza açılıyor.
4. **Isıtma:** bir kez `tests/wp-e2e/prova.py` çalıştır (yaklaşık 1 dakika). İlk sohbet, ilk fotoğraf analizi ve ilk içgörü isteği sunum sırasında yavaş görünmesin. Prova yeni sipariş ve iade talebi üretir; sunumdan önce temiz görünüm istenirse `demo-kur.ps1 -Sifirla` (yaklaşık 5 dakika) ile siteyi baştan kur.
5. Tarayıcıda yalnızca iki sekme: mağaza ve WordPress yönetimi. İkisinde de oturum açılmış olsun (müşteri ve admin için ayrı pencere ya da gizli pencere).
6. NestLM'li sunum **yapılmayacak** (model dosyası yok). `HELPNEST_LLM_MODE` kapalı kalır.

## Sunum sırasında olabilecekler
| Sorun | Ne yapılır |
|---|---|
| Sohbet cevap vermiyor | `/health` kontrol, gerekirse `helpnest-baslat.ps1` yeniden; yedek video |
| İlk istek yavaş | Isıtma adımı atlanmış; bir kez soru sor, devam et |
| Bir adım takılıyor | `.test-runs/prova/` ekran görüntüsünü ya da ilgili video klibi göster |

## Test hesapları
Şifreler **bu listede yok**. Hepsi git dışındaki `.test-runs/wp-demo-hesaplar.txt` dosyasında:
- `musteri1` … `musteri5` (`musteriN@helpnest.local`): müşteri hesapları
- `helpnest_sahip`: HelpNest mağaza hesabı
- `wordpress_yonetici` (`admin`): WordPress yönetici

Yönetici bilgileri için ayrıca `.test-runs/wp-admin.txt`.

## Son kontrol (sunum sabahı)
- [ ] Prova 3 kez hatasız (`docs/sunum-prova.json`, `basarisiz: 0`).
- [ ] `engellenen_dis_istek: 0` (sayfalar dışarıya istek yapmıyor).
- [ ] Yedek video güncel senaryoyla uyumlu.
