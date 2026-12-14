# Yerel kabul kontrolü

1. `baslat.bat` ile başlatın. Yönetim panelinde kayıt/giriş yapın; Şirket Politikaları bölümünden mağazayı bağlayın ve işlem kurallarını yükleyin.
2. Mağazada müşteri hesabı açın. Widget'a “Bakiyem ne kadar?” ve “Muz almak istiyorum” yazın. Kayıtlı adres yoksa istenen adresi girip kaydedilmesini onaylayın.
3. Widget'a “İki kilo muz istiyorum” yazın; kargo önerisini ve güncel toplamı inceleyip siparişi onaylayın. Bakiye düşümünü kontrol edin.
4. Sipariş kalemine açıklama ve ürün fotoğrafıyla iade açın. Model ve politika uygunluğuna göre otomatik onay/bakiye iadesini veya temsilci kuyruğunu kontrol edin.
5. Bekleyen iadeden vazgeçin; temsilci artık bu kaydı onaylayamamalı. Yeni taleple tekrar deneyin; yönetim panelinden görseli inceleyip onaylayın.
6. Hazırlanan siparişi iptal edin. Daha önce iade edilmiş tutar ikinci kez eklenmemeli.
7. Başka müşteri hesabıyla önceki hesabın sipariş, iade, görsel ve görüşmesine erişilemediğini doğrulayın.
8. Metin içeren PDF politika yükleyin; politika test ekranında ilgili soruyu deneyin.
9. Yüz profilini şifreli oturumda yeniden kaydedin. Kullanıcı adı ve farklı kamera kareleriyle giriş deneyin. Yüz bulunmayan veya birden çok yüz içeren kareler reddedilmeli.

Otomatik kontrol: `dotnet run --project tests/IntegrationTests.csproj`. Test verileri üretim veritabanlarından ayrıdır. Kamera ile gerçek kullanıcı kabul/red ve tarayıcı erişilebilirlik kontrolleri manuel kabul aşamasının parçasıdır.
