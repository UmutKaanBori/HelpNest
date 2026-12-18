# Yerel WordPress'i başlatır (MySQL 3307 + PHP 8090). Kurulum yoksa sessizce çıkar (-Sessiz) ya da uyarır.
param([switch]$Sessiz, [switch]$Durdur)
. "$PSScriptRoot\ortak.ps1"
if ($Durdur) { Stop-Ours; Write-Host 'Durduruldu.'; return }
if (-not (Test-Path "$WpSite\wp-config.php")) {
    if (-not $Sessiz) { Write-Host 'Yerel WordPress kurulu değil: tools\wp-dev\kur.ps1' }
    return
}
Start-Db
Start-Web
Write-Host "WordPress: $WpUrl  (yönetim: $WpUrl/wp-admin/)"
