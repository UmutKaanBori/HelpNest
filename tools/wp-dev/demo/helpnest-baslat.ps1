# Demo için HelpNest'i (Development) başlatır: panel 5095, örnek mağaza 8010. Veri klasörü git dışıdır.
#   powershell -ExecutionPolicy Bypass -File tools\wp-dev\demo\helpnest-baslat.ps1 [-Veri .test-runs\demo-veri] [-Llm cascade] [-Durdur]
# -Llm: cascade+rephrase (varsayılan) | off | cascade | rephrase. Açıksa NestLM 8080'de çalışıyor olmalı (pencere-2-yerel-model.bat).
param([string]$Veri = '', [string]$Llm = 'cascade+rephrase', [double]$Tau = 0.9, [switch]$Durdur)
$Repo = (Resolve-Path "$PSScriptRoot\..\..\..").Path
if (-not $Veri) { $Veri = Join-Path $Repo '.test-runs\demo-veri' }
Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match '8010;http://127.0.0.1:5095' -or $_.Name -eq 'HelpNest.exe' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
if ($Durdur) { return }
New-Item -ItemType Directory -Force $Veri | Out-Null
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:HELPNEST_SHOP_PORT = '8010'
$env:HELPNEST_DB = Join-Path $Veri 'helpnest.db'
$env:MANAV_DB = Join-Path $Veri 'manav.db'
$env:HELPNEST_MODELS_DIR = Join-Path $Veri 'models'
$env:HELPNEST_RATE_AUTH = '120'
# Demo: panel oturumu 1 yıl açık kalır (varsayılan 12 saat).
$env:HELPNEST_SESSION_HOURS = '8760'
$env:HELPNEST_LLM_MODE = $Llm
if ($Llm -ne 'off') {
    $env:HELPNEST_LLM_BACKEND = 'llamacpp'; $env:HELPNEST_LLM_URL = 'http://127.0.0.1:8080'; $env:HELPNEST_LLM_MODEL = 'helpnest'
    $env:HELPNEST_LLM_TAU = $Tau.ToString([Globalization.CultureInfo]::InvariantCulture)
    try { Invoke-RestMethod http://127.0.0.1:8080/health -TimeoutSec 3 | Out-Null } catch { Write-Warning 'NestLM 8080 portunda yanıt vermiyor; önce pencere-2-yerel-model.bat çalıştırın. Model yoksa HelpNest dil modelsiz yanıt verir.' }
}
# WordPress'in tek iş parçacıklı PHP sunucusu geri çağrıda kilitlenmesin: HelpNest REST çağrıları ikinci sunucudan (8092) yapılır (yalnızca yerel).
$env:HELPNEST_WOO_TRANSPORT = 'http://127.0.0.1:8090=http://127.0.0.1:8092'
Remove-Item Env:HELPNEST_WOO_SMOKE -ErrorAction SilentlyContinue
Start-Process dotnet -ArgumentList @('run', '--project', 'HelpNest/HelpNest.csproj', '--disable-build-servers', '--', '--urls', 'http://127.0.0.1:8010;http://127.0.0.1:5095') `
    -WorkingDirectory $Repo -RedirectStandardOutput (Join-Path $Veri 'out.log') -RedirectStandardError (Join-Path $Veri 'err.log') -WindowStyle Hidden
# NestLM ısınması: ilk sohbet sorusunda model soğukken giriş cümlesi zaman aşımına düşmesin diye kısa bir istek gönderilir.
function Warm-NestLM {
    if ($Llm -eq 'off') { return }
    try {
        $body = @{ model = 'helpnest'; max_tokens = 8; messages = @(@{ role = 'system'; content = 'Bir mağaza destek asistanısın.' }, @{ role = 'user'; content = 'Merhaba' }) } | ConvertTo-Json -Depth 5
        Invoke-RestMethod -Method Post -Uri http://127.0.0.1:8080/v1/chat/completions -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body)) -TimeoutSec 60 | Out-Null
        Write-Host 'NestLM ısındı.'
    } catch { Write-Warning 'NestLM ısınma isteği yanıtsız kaldı; ilk soru yavaş olabilir.' }
}
$ProgressPreference = 'SilentlyContinue'
for ($i = 0; $i -lt 150; $i++) {
    Start-Sleep 2
    try { if ((Invoke-WebRequest -UseBasicParsing http://127.0.0.1:5095/health -TimeoutSec 3).StatusCode -eq 200) { Write-Host 'HelpNest hazır: http://127.0.0.1:5095'; Warm-NestLM; return } } catch { }
}
throw 'HelpNest başlamadı; ' + (Join-Path $Veri 'err.log') + ' dosyasına bakın.'
