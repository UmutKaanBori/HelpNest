# Yerel çalıştırma

PowerShell'de iki terminali de `HelpNest Main` klasöründe açın. .NET 11 SDK ve üst klasördeki Python sanal ortamı kullanılır.

```powershell
& ..\.venv\Scripts\python.exe -m uvicorn backend.main:app --port 8000
```

```powershell
& ..\.venv\Scripts\python.exe -m streamlit run frontend/app.py --server.address 127.0.0.1
```

Tarayıcıda http://localhost:8501 adresini açın. API, ASP.NET Core cüzdan servisini kendi başlatır. C# kaynakları değişirse sunucuyu kapatıp `dotnet build Commerce` çalıştırın.

1. Bir kullanıcı adı ve şifreyle kaydolun. Eski hesaplar e-postalarıyla giriş yapabilir.
2. Başlangıç bakiyesi 1.000 TL'dir. Bir domates sipariş edin. İade Talebi ekranında proje kökündeki `test.jpg` dosyasını yükleyin. Model sonucu ve iade kararı ekranda görünür. Sonraki ekran geçişinde bakiye tekrar 1.000 TL olmalıdır.
3. Yönetici hesabıyla giriş yapıp Yönetici Paneli içinden passkey işlemini başlatın. İlk kayıtta API terminalindeki tek kullanımlık kurulum kodunu girin. Cihaz doğrulamasından sonra mağaza sekmesine dönüp doğrulamayı kontrol edin. Sonraki oturumlarda kayıtlı anahtar kullanılır. Passkey sayfası bu yerel sürümde http://localhost:8000 adresine bağlıdır.
4. Destek ekranında “Fatura gerekli mi?” sorun. “Temsilci” yazınca konuşma geçmişi yönetici kuyruğuna gelir. Temsilcinin cevabı açık destek ekranına yansır. “Sorunum çözüldü” bir AI görüşmesini çözüldü olarak işaretler. Oylar ve bu sonuçlar yönetici panelinde gösterilir.

Yerel deneme sitesinde destek kutusunu eklemek için:

```html
<script src="http://localhost:8000/widget.js"></script>
```

Otomatik işlem testi yeni kullanıcı, sipariş ve iade kaydı oluşturur. Bir test kopyasının API'si çalışırken:

```powershell
& ..\.venv\Scripts\python.exe test_commerce.py http://localhost:8000 .\test.jpg
```
