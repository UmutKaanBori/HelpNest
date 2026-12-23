# Tek tıkla kurulum: ortak ortam. KUR-HEPSI.bat ve DEMO-BASLAT.bat bunu nokta kaynakla yükler.
# Her şey depo klasörünün içindeki araclar\ ve wp-helpnest\ altına kurulur; Windows'un genel ayarlarına (PATH, kayıt defteri) dokunulmaz.
$Repo    = (Resolve-Path "$PSScriptRoot\..\..").Path
$Araclar = Join-Path $Repo 'araclar'
$env:HELPNEST_WP_ROOT   = Join-Path $Repo 'wp-helpnest'          # WordPress, MySQL verisi, günlükler
$env:HELPNEST_WP_SOURCE = Join-Path $Araclar 'wp-dil'             # yerel WordPress kaynağı kullanılmaz; yalnızca Türkçe dil dosyaları buraya konur
$env:HELPNEST_PHP       = Join-Path $Araclar 'php\php.exe'
$mysqld = Get-ChildItem (Join-Path $Araclar 'mysql') -Recurse -Filter mysqld.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if ($mysqld) { $env:HELPNEST_MYSQLD = $mysqld.FullName }
$env:DOTNET_ROOT = Join-Path $Araclar 'dotnet'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:NUGET_PACKAGES = Join-Path $Araclar 'nuget'
$env:DOTNET_CLI_HOME = Join-Path $Araclar 'dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:PYTHONIOENCODING = 'utf-8'

# NestLM (Qwen3-4B tabanlı yerel dil modeli, 8080): indirildiyse ayrı pencerede açar ve hazır olmasını bekler. Model yoksa sessizce geçer.
$NestLMIsaret = Join-Path $Araclar 'nestlm-hazir.txt'
function Test-NestLM { try { Invoke-RestMethod 'http://127.0.0.1:8080/health' -TimeoutSec 3 | Out-Null; $true } catch { $false } }
function Start-NestLM {
    if (-not (Test-Path $NestLMIsaret) -and -not (Test-Path "$Repo\model\nestlm-base-Q4_K_M.gguf")) { Write-Host 'NestLM indirilmemiş; HelpNest dil modeli olmadan çalışır.'; return }
    if (Test-NestLM) { return }
    Write-Host 'NestLM ayrı pencerede açılıyor (en fazla 3 dakika beklenir)...'
    Start-Process "$Repo\pencere-2-yerel-model.bat" -WorkingDirectory $Repo
    for ($i = 0; $i -lt 90; $i++) { if (Test-NestLM) { Write-Host 'NestLM hazır.'; return }; Start-Sleep 2 }
    Write-Warning 'NestLM yanıt vermedi; HelpNest dil modeli olmadan çalışır. NestLM penceresindeki hataya bakın.'
}
function Stop-NestLM {
    Get-CimInstance Win32_Process -Filter "Name = 'llama-server.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains("$Repo\") } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}
