# Pilot mağaza sınaması: HelpNest'i geçici veritabanıyla açar, pilot sitenin sayfalarını öğretir, eval/pilot/sorular.jsonl sorularını
# gerçek sohbet ucuna sorar ve "Asistanı sına" ekranının aynı cevabı verdiğini denetler. Gerçek veritabanına dokunmaz.
# Önce derleyin:  dotnet build HelpNest/HelpNest.csproj ; dotnet build tests/IntegrationTests.csproj
# Kullanım:       powershell -File tools/pilot-test.ps1 [--split dev] [--show-test] [--verbose]
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")
$d = Join-Path $PWD (".test-runs/pilot-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force $d | Out-Null
$env:ASPNETCORE_ENVIRONMENT = "Development"; $env:HELPNEST_LLM_MODE = "off"
$env:HELPNEST_SHOP_PORT = "8011"; $env:HELPNEST_RATE_AUTH = "60"; $env:HELPNEST_RATE_CHAT = "100000"
$env:HELPNEST_WOO_SMOKE = "ck_smoke:cs_smoke"   # sahte WooCommerce sunucusunun anahtarı
$env:HELPNEST_SMOKE_ADMIN_URL = "http://127.0.0.1:5096"; $env:HELPNEST_SMOKE_SHOP_URL = "http://127.0.0.1:8011"
$env:HELPNEST_DB = "$d/helpnest.db"; $env:MANAV_DB = "$d/manav.db"; $env:HELPNEST_MODELS_DIR = "$d/models"
$cfg = @(); if ($env:PILOT_CONFIGURATION) { $cfg = @("-c", $env:PILOT_CONFIGURATION) }
$server = Start-Process dotnet -ArgumentList (@("run", "--project", "HelpNest/HelpNest.csproj", "--no-build", "--no-launch-profile") + $cfg + @("--", "--urls", "http://127.0.0.1:8011;http://127.0.0.1:5096")) -PassThru -RedirectStandardOutput "$d/server.log" -RedirectStandardError "$d/server.err"
try {
    $up = $false
    for ($i = 0; $i -lt 60 -and -not $up; $i++) { try { Invoke-RestMethod http://127.0.0.1:5096/health -TimeoutSec 2 | Out-Null; $up = $true } catch { Start-Sleep 1 } }
    if (-not $up) { Get-Content "$d/server.err"; throw "Sunucu açılmadı ($d/server.log)" }
    dotnet run --project tests/IntegrationTests.csproj --no-build @cfg -- --pilot @args
    $code = $LASTEXITCODE
} finally {
    # "dotnet run" uygulamayı alt süreç olarak açar; yalnızca bu betiğin başlattığı süreç ağacı kapatılır.
    if ($env:OS -eq "Windows_NT") { taskkill /PID $server.Id /T /F | Out-Null } else { Stop-Process -Id $server.Id -Force }
}
exit $code
