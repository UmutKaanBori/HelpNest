# Yerel WordPress kurulumunu siler: yalnızca HELPNEST_WP_ROOT (varsayılan %USERPROFILE%\wp-helpnest) klasörü ve
# .test-runs\wp-admin.txt. Kaynak WordPress klasörüne ve 3306'daki MySQL'e dokunmaz. Eklenti kaynağı junction olduğu için korunur.
param([switch]$Onayla)
. "$PSScriptRoot\ortak.ps1"
if (-not $Onayla) { Write-Host "Silinecek: $WpRoot`nOnaylamak için: sifirla.ps1 -Onayla"; return }
if ((Test-Path $WpRoot) -and -not (Test-Path (Join-Path $WpRoot 'kurulum.json')) -and -not (Test-Path (Join-Path $WpRoot 'router.php'))) { throw "$WpRoot bu betikle kurulmuş görünmüyor (kurulum.json yok); silinmedi." }
Stop-Ours
Start-Sleep 2
$junction = Join-Path $WpSite 'wp-content\plugins\helpnest'
if (Test-Path $junction) { (Get-Item $junction -Force).Delete() }   # junction'ı kaldır, hedefi silme
if (Test-Path $WpRoot) { Remove-Item $WpRoot -Recurse -Force }
if (Test-Path $AdminFile) { Remove-Item $AdminFile -Force }
Write-Host 'Silindi.'
