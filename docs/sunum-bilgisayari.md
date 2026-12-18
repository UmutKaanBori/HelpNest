# Sunum bilgisayarı: eşzamanlı yük ölçümü

> **NestLM (dil modeli) bu ölçümde YOK**: `nestlm-base-Q4_K_M.gguf` bu bilgisayarda bulunmuyor (`ml/nestlm/RAPOR.md`, beklemede). Aşağıdaki sayılar WordPress, HelpNest, görüntü modeli ve e5 için; NestLM eklenince RAM/GPU belleği ve gecikme yeniden ölçülmeli.

## Ortam
- Geliştirme dizüstü bilgisayarı: 31,1 GB RAM, NVIDIA GeForce RTX 5070 Laptop (8 GB; sürücü 621.47), AMD Radeon grafik, Windows.
- Çalışanlar: yerel WordPress + WooCommerce (PHP 8090/8092, MySQL 3307), HelpNest (Development, Debug derleme), görüntü modeli (ONNX, CPU), e5 (ONNX int8, CPU). Aynı bilgisayarda yük üreticisi.
- **Ölçüm sırasında bilgisayarda başka yoğun programlar açıktı** (aşağıda "Ölçüm anındaki durum"); sayılar bu gerçek duruma aittir, temiz bir sunum makinesinde daha iyi olması beklenir.

## Senaryo ve sonuçlar
Senaryo: 5 eşzamanlı sohbet (her biri 8 mesaj: politika ve ürün soruları, 40 mesaj) ve aynı anda fotoğraflı iade analizi (3 fotoğraf). Araç: `tools/olcum/sunum_yuku.py`, ham sonuç: `docs/sunum-olcum.json`.

| Ölçüt | Değer |
|---|---|
| İstek hatası | 0 |
| Sohbet cevap süresi (40 mesaj) | p50 150 ms, p95 364 ms, en uzun 379 ms |
| Fotoğraf analizi (3 istek, eşzamanlı) | 56, 38, 38 ms |
| Toplam süre | 1,5 sn |
| **Soğuk başlangıç** (sunucu yeni açıldıktan sonraki ilk istekler) | ilk sohbet 137 ms, ilk görüntü analizi 388 ms |
| RAM (ilgili süreçlerin toplamı) | 1.317 MB boşta, 1.323 MB tepe: HelpNest 391–397 MB, MySQL 506 MB, PHP 209 MB, dotnet 211 MB |
| İşlemci (toplam) | boşta %15,3, tepe %25,9 |
| Ekran kartı belleği | **6.805 MB / 8.151 MB, ölçümden önce zaten dolu** (HelpNest ve görüntü modeli GPU kullanmıyor; CPU'da çalışıyor) |

- Soğuk başlangıç sorunu görülmedi: e5 ve görüntü modeli ilk istekte yüklense de gecikme yarım saniyenin altında kaldı. Bu yüzden açılışta model ısıtma adımı **eklenmedi**. NestLM için model yükleme süresi ölçülemedi; eklendiğinde `llama-server`'ın açılışta bir kez çağrılıp ısıtılması gerekebilir (ilk istek gecikmesi ölçülmeli).
- Bu, `docs/yuk-testi.md`'deki (50 mağaza, dakikada 1.000 mesaj, p95 33 ms) senaryoyla aynı sunucu kodudur; buradaki p95 daha yüksek çünkü 5 sohbet aynı anda çok daha az zamana sıkıştı ve ilk istekler soğuktu, ve makinede başka yoğun programlar çalışıyordu.

## Ölçüm anındaki durum (NestLM için kritik)
- **Ekran kartı belleğinin 6,7–6,8 GB'ı başka programlarca kullanılıyordu ve GPU kullanımı %100'dü.** `nvidia-smi` listesinde bir oyun (Backrooms, ~2,6 GB RAM), Chrome, Telegram, Claude masaüstü uygulaması, Edge WebView ve Windows kabuk süreçleri vardı.
- NestLM Q4_K_M (4B parametre) için kabaca 2,5 GB ağırlık + bağlam belleği gerekir (**tahmin, ölçülmedi**). Ölçüm anında boş GPU belleği yaklaşık 1,3–1,4 GB'dı: **tam GPU yüklemesi (`-ngl 99`) sığmazdı**; sunucu bellek yetersizliğiyle ya başlamaz ya da CPU'ya düşer.
- RAM: 31,1 GB'tan ölçüm anında yaklaşık 7,9 GB boştu (Chrome 4,7 GB, Kiro 3,4 GB, oyun 2,6 GB, Edge WebView 1,6 GB, Claude 1,4 GB). CPU'da NestLM çalıştırmak için de yeterli, ama başka programlarla rekabet edecektir.

## Sunumdan önce kapatılması önerilen programlar
1. **Oyunlar ve ekran kartı kullanan her program** (ölçümde Backrooms açıktı).
2. Tarayıcı sekmeleri: Chrome ve Edge'de gereksiz pencereler (Chrome tek başına ~4,7 GB RAM + GPU belleği kullanıyordu). Sunumda yalnızca WordPress ve HelpNest sekmeleri açık kalsın.
3. Mesajlaşma ve yardımcı uygulamalar: Telegram, Claude masaüstü uygulaması ve NVIDIA Overlay gibi arka plan uygulamaları.
4. Gerekmiyorsa kod düzenleyici (Kiro/VS Code ~3,4 GB RAM).
5. Pil tasarruf modunu kapatın, güç adaptörünü takın (ölçümde GPU 79 °C ve 71/72 W sınırındaydı; dizüstü bilgisayarda yüksek ısı GPU hızını kısar).

## Sunum günü kontrol listesi
1. `tools\wp-dev\baslat.ps1` (WordPress), HelpNest'i başlat; `http://127.0.0.1:5095/health` → `llm.mode: off`, `llm.backend: yok` (NestLM yoksa) görünür.
2. NestLM'li sunum yapılacaksa: `pencere-2-yerel-model.bat`; `/health` → `llm.backend` değeri `cuda` olmalı, değilse sunumda `HELPNEST_LLM_MODE` kapalı kalmalı (varsayılan zaten kapalı).
3. İlk soruyu sunumdan önce bir kez sorun (soğuk başlangıç gecikmesi sunum sırasında görünmesin).
4. `nvidia-smi` ile boş GPU belleğini görün; NestLM için ≥ 4 GB boş bellek hedefleyin.

## Yeniden ölçüm
```
HelpNest çalışırken:  .venv\Scripts\python.exe tools\olcum\sunum_yuku.py
NestLM ile:           önce pencere-2-yerel-model.bat, sonra HELPNEST_LLM_MODE=cascade+rephrase ile HelpNest, sonra aynı komut
```
Betik RAM (süreç türüne göre), işlemci, GPU belleği/kullanımı ve cevap sürelerini yazar; `llama-server` süreci RAM listesine otomatik dahil edilir.
