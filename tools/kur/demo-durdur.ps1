# Bu klasördeki demo sürecini durdurur (yalnızca bu kurulumun PHP, MySQL, NestLM ve HelpNest süreçleri).
. "$PSScriptRoot\ortam.ps1"
. "$Repo\tools\wp-dev\ortak.ps1"
& "$Repo\tools\wp-dev\demo\helpnest-baslat.ps1" -Durdur
Stop-Ours
Stop-NestLM
Write-Host 'Demo durduruldu.'
