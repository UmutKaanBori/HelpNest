# Güvenlik

## OWASP LLM Top 10 (2025) kontrol listesi

Her madde için HelpNest'teki önlem ve önlemin nerede doğrulandığı verilmiştir. "Açık" satırları bilinen boşluklardır.

| # | Risk | Önlem | Doğrulama | Açık |
|---|---|---|---|---|
| LLM01 | Prompt injection | Model yalnızca öneri verir, kararı C# kodu alır. Niyet modelinde ayrı `injection` sınıfı ve kural üstünlüğü var. Araç parametreleri (müşteri kimliği, mağaza) mesajdan değil oturumdan gelir. | Değerlendirme setindeki injection örnekleri CI kalite kapısında (`injection araç` = 0). `tests/WooTests.cs`: injection ile başka müşterinin siparişi istenemez. | Dolaylı injection (PDF içindeki talimat) için ayrı test seti yok. |
| LLM02 | Hassas bilgi ifşası | Mağaza verisi oturumdan türetilir. Başka müşterinin siparişi "bulunamadı" olarak döner. Loglarda mesaj yok. Denetim kaydında mesaj metni yok. | İzolasyon takımı (155 denetim), log testi, CI'da log taraması. | — |
| LLM03 | Tedarik zinciri | Model dosyaları `model/registry.json` içindeki SHA-256 ile doğrulanır, uyuşmazsa yüklenmez. NuGet paketleri yalnızca nuget.org'dan gelir; özel derleme PdfPig kaldırıldı. CI'da `dotnet list package --vulnerable`. | `tests/VisionTests.cs` (SHA uyuşmazlığı), `/health/ready`. | `best.onnx` için veri kaynağı ve lisans belirsiz (Prompt 06). Python bağımlılıkları sabitlenmedi. |
| LLM04 | Veri ve model zehirlenmesi | Temsilci etiketleri eğitime ancak dışa aktarılınca girer (`ml/intent/export_feedback.py`), kişisel veri maskelenir. Görsel model terfisi gölge karşılaştırma ve elle onayla yapılır. | `tests/MlTests.cs`, `tests/VisionTests.cs`. | Etiketleyen temsilcinin güvenilirliği denetlenmiyor. |
| LLM05 | Uygunsuz çıktı işleme | Model çıktısı HTML olarak basılmaz (`esc`). Cevaptaki sayılar kaynakta geçmek zorunda (sadakat denetimi). Araç çağrıları şemaya göre doğrulanır. | `tests/MlTests.cs` (faithfulness), PDF kuralı testleri. | — |
| LLM06 | Aşırı yetki | Mağaza bazında işlem seviyesi (`catalog_only` → `order_read` → `return_request`), sunucu tarafında. Para iadesi, iptal ve sipariş oluşturma WooCommerce'te hiçbir seviyede yok. Para hareketi gerektiren işlemler müşteri onayı ve idempotency anahtarı ister. | `tests/WooTests.cs` (seviye, iade notu, para hareketi yok), entegrasyon testleri (çift iade yok). | — |
| LLM07 | Sistem istemi sızıntısı | Yönlendirme istemine PDF metni ve başka mağaza verisi konmaz. İstemde gizli bilgi yok. | "agent routing prompt omits PDF text and other-store data" testi. | — |
| LLM08 | Vektör ve embedding zaafları | İndeks mağaza başına kurulur. Taslak önizleme yayımlanmış indeksi değiştirmez. Cevap için cevaplanabilirlik eşiği ve ikinci arayıcının onayı gerekir. | `tests/MlTests.cs`, `tests/PanelTests.cs`. | Embedding girdisinde injection taraması yok. |
| LLM09 | Yanlış bilgi | Belgede olmayan soru cevaplanmaz, aktarım önerilir. Bağlayıcı yanıt vermezse durum uydurulmaz. | Smoke: "out-of-PDF question asks for human handoff consent". `tests/WooTests.cs`: WooCommerce kapalıyken cevap. | Cevaplanabilirlik hedefi (≤ %3 yanlış cevap ve ≤ %15 gereksiz aktarım) karşılanmadı (Prompt 04). |
| LLM10 | Sınırsız tüketim | IP başına hız sınırı (giriş 10/dk, sohbet 60/dk, araç 30/dk). Mesaj en fazla 2.000/4.000 karakter. PDF en fazla 10 MB ve 100 sayfa. Görsel en fazla 8 MB. LLM zaman aşımı 60 sn. WooCommerce'te deneme başına zaman aşımı ve devre kesici. | İzolasyon takımı (429), `tests/WooTests.cs`. | Mağaza başına kota yok, yalnızca IP başına sınır var. |

## Web güvenliği

- **Başlıklar** (`Operations.UseSecurityHeaders`): `Content-Security-Policy`, `X-Content-Type-Options: nosniff`, `Referrer-Policy`, `Permissions-Policy`, `Cross-Origin-Opener-Policy`. Production'da HTTPS isteklerinde `Strict-Transport-Security` ve `UseHsts`.
- **CSP'de `'unsafe-inline'` var.** Mevcut sayfalarda satır içi betik ve stil bulunduğu için kaldırılamadı. Betikler ayrı dosyalara taşınınca kaldırılmalı.
- **Çerçeveleme:** `embed.html` yalnızca kayıtlı mağaza kökenlerinde (`HELPNEST_CORS_ORIGINS` ve mağaza bağlantı adresleri) çerçevelenebilir. Diğer sayfalar yalnızca HelpNest'in kendisinde (`frame-ancestors 'self'`).
- **CORS:** yalnızca kayıtlı mağaza kökenleri ve `HELPNEST_CORS_ORIGINS`. Geliştirmede yerel adresler de açıktır. Önceki sürüm her kökene izin veriyordu.
- **Yüklemeler:** iade görselleri ImageSharp ile çözülüp yeniden JPEG olarak kodlanır; EXIF (konum dahil), XMP, IPTC ve ICC profilleri açıkça silinir. Eklenti seti Prompt 03'e kadar yeniden kodlama EXIF'i koruyordu; düzeltildi ve testle doğrulanıyor. Tür uzantıdan değil içerikten belirlenir. PDF için boyut ve sayfa sınırı uygulanır. Dosya adı yol geçişine karşı denetlenir (`LocalFileStore`).
- **Gizli anahtarlar** yalnızca ortam değişkenlerinden okunur: `HELPNEST_WIDGET_SIGNING_KEY`, `HELPNEST_FILE_SIGNING_KEY` ve WooCommerce kimlik bilgisi referansları. `baslat.bat` geliştirme için `.test-runs/woocommerce-local-secret.txt` dosyasını okur. Uygulama kodu dosyadan gizli anahtar okumaz.
- **Yüz ile giriş** Development dışında kapalıdır. Kullanıcı kararı bekleniyor, bkz. `docs/kvkk/README.md`.

## Bağımlılıklar

| Önce | Sonra | Neden |
|---|---|---|
| `Microsoft.ML.OnnxRuntime.Managed` + `local_nuget/native_win_x64/onnxruntime.dll` | `Microsoft.ML.OnnxRuntime` 1.20.1 (resmi, Windows/Linux/macOS yerel kütüphaneleri içinde) | Linux'ta çalışmıyordu |
| `UglyToad.PdfPig` 1.7.0-custom-5 (yerel paket) | `PdfPig` 0.1.16 (resmi) | Özel paketin nuspec'inde yalnızca bir PdfPig commit kimliği (`6ebcf528`) var; kaynak değişikliği belgelenmemiş. Resmi sürümle 239 entegrasyon testinin tamamı geçti, PDF metin çıkarma ve kural testleri dahil. |
| `NuGet.Config`: yerel klasörler + kullanıcı önbelleği | yalnızca nuget.org | Linux ve temiz makinede geri yükleme hata veriyordu. `auditSources` temizlemesi kaldırıldı, güvenlik denetimi artık çalışıyor. |
| — | `OpenTelemetry.*` 1.22 / 1.21 | Metrik dışa aktarımı (yalnızca `OTEL_EXPORTER_OTLP_ENDPOINT` verilirse). 1.12 sürümünde bilinen açık vardı, en son kararlı sürüme geçildi. |

**ImageSharp lisansı:** `SixLabors.ImageSharp` 3.2.1 Release derlemesinde lisans anahtarı ister (Six Labors Split License). Yıllık geliri 1 milyon USD'yi aşan, kapalı kaynak kullanan şirketler için ticari lisans gerekir. Dockerfile anahtarı `SIXLABORS_LICENSE_KEY` derleme bağımsız değişkeniyle alır. Lisans kararı kullanıcıya aittir. Alternatif olarak Apache 2.0 lisanslı ImageSharp 2.x'e dönülebilir veya başka bir görüntü kütüphanesi seçilebilir.
