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
