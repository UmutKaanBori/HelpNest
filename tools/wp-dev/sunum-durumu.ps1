# Sunum provası için demo durumunu kaydeder ve geri yükler: WordPress veritabanı (MySQL veri klasörü), WordPress yüklemeleri
# ve HelpNest demo verisi (.test-runs\demo-veri). Tipik kullanım: demo-kur.ps1 -Baglanmadan ile kur, -Kaydet ile "bağlanmamış"
# durumu sakla; her provadan sonra (ve sunumdan hemen önce) -GeriYukle ile o ana dön. İnternet gerekmez.
#   powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -Kaydet [-Ad baglanmamis]
#   powershell -ExecutionPolicy Bypass -File tools\wp-dev\sunum-durumu.ps1 -GeriYukle [-Ad baglanmamis]
# Kopyalama sırasında servisler kısa süre durdurulur ve sonra yeniden başlatılır. Kayıtlar git dışındadır (.test-runs\sunum-durumu\<ad>).
param([switch]$Kaydet, [switch]$GeriYukle, [string]$Ad = 'baglanmamis')
. "$PSScriptRoot\ortak.ps1"
if ($Kaydet -eq $GeriYukle) { throw 'Ya -Kaydet ya da -GeriYukle verin.' }
if ($Ad -notmatch '^[A-Za-z0-9_-]+$') { throw 'Ad yalnızca harf, rakam, - ve _ içerebilir.' }
$Data   = Join-Path $Repo '.test-runs\demo-veri'
$Kayit  = Join-Path $Repo ".test-runs\sunum-durumu\$Ad"
$Parcalar = [ordered]@{ 'mysql-data' = $DbData; 'uploads' = (Join-Path $WpSite 'wp-content\uploads'); 'demo-veri' = $Data }
if ($GeriYukle -and -not (Test-Path (Join-Path $Kayit 'mysql-data'))) { throw "Kayıt bulunamadı: $Kayit (önce -Kaydet)." }
if ($Kaydet -and -not (Test-Path $DbData)) { throw "WordPress kurulu değil: $DbData" }

Write-Host '== Servisler durduruluyor (HelpNest, PHP, MySQL)'
& "$PSScriptRoot\demo\helpnest-baslat.ps1" -Durdur
Stop-Ours
Start-Sleep 2
foreach ($p in $Parcalar.GetEnumerator()) {
    $kopya = Join-Path $Kayit $p.Key
    $kaynak, $hedef = if ($Kaydet) { $p.Value, $kopya } else { $kopya, $p.Value }
    if (-not (Test-Path $kaynak)) { Write-Host "   atlandı (yok): $kaynak"; continue }
    New-Item -ItemType Directory -Force $hedef | Out-Null
    # /MIR: hedef kaynağın birebir kopyası olur (sonradan eklenen dosyalar silinir). Çıkış kodu 8 ve üstü hatadır.
    robocopy $kaynak $hedef /MIR /NFL /NDL /NJH /NJS /NP /R:2 /W:1 | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Kopyalama başarısız ($LASTEXITCODE): $kaynak -> $hedef" }
    Write-Host ("   {0}: {1}" -f $p.Key, $(if ($Kaydet) { 'kaydedildi' } else { 'geri yüklendi' }))
}
if ($Kaydet) { Set-Content (Join-Path $Kayit 'zaman.txt') (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') -Encoding UTF8 }

Write-Host '== Servisler başlatılıyor'
Start-Db
Start-Web
& "$PSScriptRoot\demo\helpnest-baslat.ps1" -Veri $Data
Write-Host ("Hazır ({0}). Mağaza: $WpUrl  Yönetim: $WpUrl/wp-admin/  HelpNest: http://127.0.0.1:5095" -f $(if ($Kaydet) { "kaydedildi: $Kayit" } else { "geri yüklendi: $Ad" }))
