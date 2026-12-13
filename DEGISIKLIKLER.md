# HelpNest — Yeniden Tasarım ve ML Katmanı Değişiklikleri

Bu turun hedefi: projenin asıl amacı olan **makine öğrenmesini görünür, ölçülebilir ve açıklanabilir** yapmak; mağaza/iade sürecini gerçek bir işletmenin kullanacağı mantığa oturtmak; arayüzü modern, sade ve göz yormayan hale getirmek.

## 1. Mantık ve kullanışlılık eleştirisi → yapılan düzeltmeler

| Önceki durum | Sorun | Yapılan |
|---|---|---|
| Görüntü modeli tek bir etiket + güven döndürüyordu | Model "kara kutu"ydu; hocaya/jüriye ML'in ne yaptığı gösterilemiyordu | Tüm 24 sınıfın softmax dağılımı, ürün bazında birleştirilmiş olasılıklar, toplam **bozulma olasılığı**, **belirsizlik (normalize entropi)** ve fotoğraf kalitesi (parlaklık, kontrast, Laplace netliği) hesaplanıyor |
| İade reddedildiğinde/temsilciye gittiğinde neden belli değildi | Müşteri de temsilci de kararı anlamıyordu | Her iade 6 kontrolden geçiyor (politika, süre, ödeme, ürün eşleşmesi, bozulma, güven); hangisinin takıldığı hem müşteriye hem temsilciye gösteriliyor ve veritabanına (`iadeler.ml_detail`) yazılıyor |
| Otomatik onay eşiği elle, tahminle seçiliyordu | Eşiğin doğru olup olmadığını ölçmenin yolu yoktu | **Eşik kalibrasyonu**: temsilcinin incelediği her iade "gerçek etiket" sayılıyor; eşik kaydırıldıkça kaç iadenin otomatik onaylanacağı, kaç hatalı onay ve kaç gereksiz temsilci işi çıkacağı canlı hesaplanıyor; tek tıkla uygulanıyor |
| Müşteri fotoğrafı körlemesine gönderiyordu | Yanlış ürün veya bulanık foto → boşuna temsilci işi | Gönderimden önce **ön kontrol**: ürün tanındı mı, seçilen ürünle uyuşuyor mu, foto karanlık/bulanık mı |
| — | Ön kontrol güven skorunu gösterseydi müşteri "eşiği geçene kadar" foto deneyebilirdi | Ön kontrol bilinçli olarak **çürüklük skorunu ve eşiği gizliyor**; sadece kalite ve ürün eşleşmesi söylüyor (test ile güvenceye alındı) |
| Sipariş için adres zorunluydu ama mağazada adres girilecek yer yoktu | Yeni müşteri hiç sipariş veremiyordu (sadece sohbet aracıyla adres kaydedilebiliyordu) | Ödeme onay penceresine adres alanı eklendi; `PUT /me/adres` aynı denetlenen `change_address` aracını kullanıyor |
| Politika modeli sadece cevap veriyordu | Neden o politikayı seçtiği görülemiyordu | Sınıf olasılıkları ve **kararı etkileyen kelimeler** (TF-IDF × ağırlık katkısı) gösteriliyor |
| Politika değişiklik önerileri (`/api/policies/proposals`) için arayüz yoktu | Özellik backend'de vardı ama kullanılamıyordu | Bilgi tabanı sayfasına öneri onay/ret arayüzü eklendi (çakışma uyarısıyla) |
| Bütün ürünler 🥬 ikonlu ve "Manav" kategorili | Katalog gerçekçi değildi | Ürüne özel emoji ve Sebze/Meyve kategorileri; eski veritabanları otomatik güncelleniyor |
| Bazı Türkçe hata mesajları bozuk karakterli (mojibake) | `Oturum aÃ§Ä±n.` gibi | 8 mesaj düzeltildi |

## 2. Yeni ML özellikleri (yönetim konsolu → "ML laboratuvarı")

- **Görsel tazelik modeli deneme alanı**: Herhangi bir fotoğrafı bırakın → ilk 5 sınıf, ürün olasılıkları, bozulma olasılığı, belirsizlik, kalite ölçümleri, gecikme (ms). Altında "Bu fotoğrafla iade gelseydi?" simülasyonu: sipariş edilen ürünü seçip kontrol listesini görün.
- **Destek asistanı modeli**: Soru yazın veya hazır örneklere tıklayın → seçilen politika, softmax olasılıkları, katkı veren kelimeler, dağarcıkta bulunan öznitelik oranı.
- **Eşik kalibrasyonu**: Grafik + güven histogramı + kaydırıcı + "Bu eşiği uygula".
- **Genel bakış**: Destek hunisi, iade otomasyon oranı, ortalama model güveni, model kartları (ONNX dosyaları, boyutları).

Yeni API uçları: `POST /iade/on-analiz` (müşteri), `POST /api/ml/vision/analyze`, `GET /api/ml/overview` (yalnızca mağaza sahibi), `PUT /me/adres`. `/api/model/test` cevabına `explain` alanı eklendi; `/iade` cevabına `kontroller`, `analiz`, `tahminTr`.

**Para kuralı değişmedi:** otomatik iade yine yalnızca iade açık + süre içinde + ödenmiş + "çürük <sipariş edilen ürün>" + güven ≥ eşik olduğunda yapılır.

## 3. Arayüz

- **Ortak tasarım sistemi** (`wwwroot/ui.css`, `ui.js`): açık/koyu tema (sistem tercihine uyar, elle değiştirilebilir), yumuşak yeşil vurgu, tutarlı butonlar, rozetler, olasılık çubukları, halka göstergeler, kontrol listeleri, bildirimler (toast), onay pencereleri, sürükle-bırak foto alanı. Her iki uygulama da aynı sistemi kullanıyor.
- **Mağaza** (`frontend_web`): bölünmüş giriş ekranı, üst menü (cüzdan, sepet, tema), ürün kartları (ürüne göre renkli), adet arttır/azalt, sepet çekmecesi, ödeme öncesi döküm (kargo, ücretsiz kargoya kalan, kalan bakiye, tamamlama önerisi), sipariş durum rozetleri, 3 adımlı iade formu + ön kontrol + "Karar nasıl verildi?" sonuç kartı, mesaj baloncuklu sohbet ve yazıyor göstergesi.
- **Yönetim konsolu** (`HelpNest/wwwroot`): yan menülü düzen (Genel bakış, Destek masası, İade incelemeleri, ML laboratuvarı, Bilgi tabanı ve politika, Mağaza ve widget, Yetkililer), bekleyen iş rozetleri. İade inceleme kartlarında foto, kontrol listesi, modelin gördüğü ürün olasılıkları ve bozulma ölçeği yan yana; onay/ret kararları kalibrasyon verisine dönüşüyor.
- Kullanılmayan eski `wwwroot/styles.css` kaldırıldı.

## 4. Testler

Entegrasyon testleri 63 → **69** doğrulama, hepsi geçiyor. Yeni testler: adres kaydı (kısa adres reddi dahil), iade cevabının hangi kontrolün takıldığını doğru söylemesi, temsilci kuyruğu gerekçesi, ML genel bakışın yalnızca sahibe açık olması, ön kontrolün güven skorunu sızdırmaması.

Tarayıcıda uçtan uca denendi: giriş → sepet → adresli sipariş → çürük ürün fotoğrafıyla iade → konsolda inceleme ve ret → kalibrasyona yansıma; ML laboratuvarında gerçek ONNX modeliyle görüntü analizi ve politika modeli açıklaması.

## Çalıştırma notu

8000 portu doluysa mağaza portunu değiştirin:

```powershell
$env:HELPNEST_SHOP_PORT=8010; dotnet run --project HelpNest/HelpNest.csproj -- --urls "http://127.0.0.1:8010;http://127.0.0.1:5090"
```

Mağaza: http://127.0.0.1:8010 · Yönetim konsolu: http://127.0.0.1:5090
