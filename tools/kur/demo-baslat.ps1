# Kurulu demo sistemi baştan sona başlatır: MySQL (3307), WordPress (8090, 8092), NestLM (8080, indirildiyse), HelpNest (5095, 8010). DEMO-BASLAT.bat çağırır.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\ortam.ps1"
if (-not (Test-Path "$Araclar\kurulum-tamam.txt")) { Write-Host 'Önce KUR-HEPSI.bat ile kurulum yapılmalı.' -ForegroundColor Red; exit 1 }
try {
    . "$Repo\tools\wp-dev\ortak.ps1"
    Write-Host 'Veritabanı başlatılıyor...'; Start-Db
    Write-Host 'WordPress başlatılıyor...'; Start-Web
    Start-NestLM
    Write-Host 'HelpNest başlatılıyor (ilk açılışta derleme yapabilir)...'
    & "$Repo\tools\wp-dev\demo\helpnest-baslat.ps1"
    # İlk isteği önceden gönder: tarayıcı açıldığında ilk sayfa yavaş görünmesin.
    try { Invoke-WebRequest "$WpUrl/" -UseBasicParsing -TimeoutSec 120 | Out-Null } catch { }
    Write-Host "`nHazır." -ForegroundColor Green
    Write-Host "  Site (müşteri)        : $WpUrl"
    Write-Host "  WordPress yönetimi    : $WpUrl/wp-admin   (kullanıcı: admin)"
    Write-Host '  HelpNest paneli       : http://127.0.0.1:5095'
    Write-Host '  Hesaplar ve şifreler  :' (Join-Path $Repo '.test-runs\wp-demo-hesaplar.txt')
    Write-Host '  Durdurmak için        : DEMO-DURDUR.bat'
    Start-Process "$WpUrl/"; Start-Process "$WpUrl/wp-admin"
} catch {
    Write-Host "HATA: $_" -ForegroundColor Red; exit 1
}
