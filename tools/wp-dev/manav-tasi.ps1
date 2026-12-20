# Var olan demo WordPress sitesine (127.0.0.1:8090) baslat.bat'taki eski "Manavınız" mağaza deneyimini uygular; veri silmez, tekrar çalıştırılabilir.
#   powershell -ExecutionPolicy Bypass -File tools\wp-dev\manav-tasi.ps1
# Ne yapar: demo bakiye ile ödeme (yeni ve eski hesaplara 1.000 TL), kargo 49,90 TL / 250 TL üstü ücretsiz, HOSGELDIN25 ve KAL30 kuponları,
# yalnızca görsel modelin tanıdığı 12 ürün (diğerleri silinir) ve gerçek fotoğrafları (tools\wp-dev\demo\fotograflar), "Bir tanesi bile çürük çıkarsa, o ürünün tamamı bizden" bandı. Sıfırdan kurulumda demo-kur.ps1 bunu zaten yapar.
. "$PSScriptRoot\ortak.ps1"
if (-not (Test-Path "$WpSite\wp-config.php")) { throw "WordPress kurulu değil ($WpSite). Önce: tools\wp-dev\demo-kur.ps1" }
Start-Db
$env:HELPNEST_WP_URL = $WpUrl
# Mağaza Türkçesi (mu-plugin) güncel sürümüyle; demo-gorunum adımını yeniden çalıştırmadan kopyalanır.
Copy-Item "$PSScriptRoot\demo\helpnest-demo-tr.php" "$WpSite\wp-content\mu-plugins\helpnest-demo-tr.php" -Force
# Mağazada yalnızca fotoğraflı iadede görsel modelin tanıdığı 12 ürün kalır (kapsam dışı ürünler silinir; önce yedek alın).
& $Php @PhpArgs "$PSScriptRoot\wp-kur.php" $WpSite demo-urunler "$Repo\adapters\woocommerce-plugin\sample-products.csv" "$PSScriptRoot\demo\gorseller"
if ($LASTEXITCODE) { throw 'demo-urunler adımı başarısız' }
& $Php @PhpArgs "$PSScriptRoot\wp-kur.php" $WpSite demo-manav "$PSScriptRoot\demo\fotograflar"
if ($LASTEXITCODE) { throw 'demo-manav adımı başarısız' }
# Resmî Türkçe dil paketleri (internet varsa; yoksa uyarıyla geçer). İnen dosyalar kalır, sunum internetsiz çalışır.
& $Php @PhpArgs "$PSScriptRoot\wp-kur.php" $WpSite dil-paketi
Start-Web
Write-Host "Hazır. Mağaza: $WpUrl  (müşteri hesabıyla giriş yapınca üst barda bakiye görünür)"
