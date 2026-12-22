# HelpNest yerel WordPress ortamı: ortak ayarlar. Diğer betikler bunu nokta kaynakla yükler (. "$PSScriptRoot\ortak.ps1").
# Ortam değişkenleriyle değiştirilebilir. Var olan başka bir WordPress sitesine ve veritabanına dokunulmaz:
# ayrı klasör, ayrı MySQL örneği (kendi veri klasörü ve portu), ayrı web portu.
$ErrorActionPreference = 'Stop'
$Repo      = (Resolve-Path "$PSScriptRoot\..\..").Path
$WpRoot    = if ($env:HELPNEST_WP_ROOT) { $env:HELPNEST_WP_ROOT } else { Join-Path $env:USERPROFILE 'wp-helpnest' }
$WpSite    = Join-Path $WpRoot 'site'
$WpPort    = if ($env:HELPNEST_WP_PORT) { [int]$env:HELPNEST_WP_PORT } else { 8090 }   # 8080 NestLM'e ayrılmış
$WpUrl     = "http://127.0.0.1:$WpPort"
$DbPort    = if ($env:HELPNEST_WP_DB_PORT) { [int]$env:HELPNEST_WP_DB_PORT } else { 3307 } # 3306'daki mevcut MySQL'e dokunulmaz
$DbData    = Join-Path $WpRoot 'mysql-data'
$DbName    = 'helpnest_wp'
$DbUser    = 'helpnest_wp'
$StateFile = Join-Path $WpRoot 'kurulum.json'     # veritabanı şifresi burada (git dışı)
$AdminFile = Join-Path $Repo '.test-runs\wp-admin.txt'
$SourceWp  = if ($env:HELPNEST_WP_SOURCE) { $env:HELPNEST_WP_SOURCE } else { Join-Path $env:USERPROFILE 'Desktop\wordpress' }
$PluginSrc = Join-Path $Repo 'adapters\woocommerce-plugin\helpnest'

function Find-Exe([string[]]$candidates, [string]$name) {
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return (Resolve-Path $c).Path } }
    $cmd = Get-Command $name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}
$Php     = Find-Exe @($env:HELPNEST_PHP, (Join-Path $env:USERPROFILE 'tools\php83\php.exe')) 'php'
$MysqlD  = Find-Exe @($env:HELPNEST_MYSQLD, 'C:\Program Files\MySQL\MySQL Server 8.4\bin\mysqld.exe') 'mysqld'
$MysqlC  = if ($MysqlD) { Join-Path (Split-Path $MysqlD) 'mysql.exe' } else { $null }

function Read-State { if (Test-Path $StateFile) { Get-Content $StateFile -Raw | ConvertFrom-Json } else { $null } }
function New-Secret([int]$bytes = 18) {
    $b = New-Object byte[] $bytes; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    return ([Convert]::ToBase64String($b) -replace '[+/=]', 'x')
}
function Test-Port([int]$port) { [bool](Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) }
function Wait-Port([int]$port, [int]$seconds = 40) {
    for ($i = 0; $i -lt $seconds * 2; $i++) { if (Test-Port $port) { return $true }; Start-Sleep -Milliseconds 500 }
    return $false
}

# PHP sunucusu ayarları: PDF yükleme için 12 MB; php.ini değiştirilmez, bağımsız değişkenle verilir.
$PhpArgs = @('-d', 'zend_extension=opcache', '-d', 'opcache.enable=1', '-d', 'opcache.enable_cli=0', '-d', 'upload_max_filesize=12M', '-d', 'post_max_size=16M', '-d', 'memory_limit=512M', '-d', 'max_execution_time=120')

function Start-Db {
    if (Test-Port $DbPort) { return }
    Start-Process -FilePath $MysqlD -ArgumentList "--no-defaults", "--datadir=`"$DbData`"", "--port=$DbPort", "--bind-address=127.0.0.1", "--mysqlx=OFF",
        "--character-set-server=utf8mb4", "--collation-server=utf8mb4_unicode_ci", "--log-error=`"$WpRoot\mysql.err`"" -WindowStyle Hidden `
        -RedirectStandardOutput "$WpRoot\mysql-out.log" -RedirectStandardError "$WpRoot\mysql-stderr.log"   # konsol çıktısını devralıp betiği bekletmesin
    if (-not (Wait-Port $DbPort 60)) { throw "MySQL $DbPort portunda başlamadı; $WpRoot\mysql.err dosyasına bakın." }
}
function Start-Web {
    # Demo oturumları: yönetici ve müşteri ayrı çerez kullanır, girişler 1 yıl geçerlidir. Sunucu açıkken de güncellenir.
    New-Item -ItemType Directory -Force "$WpSite\wp-content\mu-plugins" | Out-Null
    Copy-Item "$PSScriptRoot\demo\helpnest-demo-oturum.php" "$WpSite\wp-content\mu-plugins\" -Force
    if (Test-Port $WpPort) { return }
    # Yönlendirici depodan her başlatmada yenilenir; kurulumdaki eski kopya düzeltmeleri kaçırmasın.
    Copy-Item "$PSScriptRoot\router.php" $WpRoot -Force
    Start-Process -FilePath $Php -ArgumentList ($PhpArgs + @('-S', "127.0.0.1:$WpPort", '-t', "`"$WpSite`"", "`"$WpRoot\router.php`"")) `
        -WorkingDirectory $WpSite -WindowStyle Hidden -RedirectStandardOutput "$WpRoot\php-out.log" -RedirectStandardError "$WpRoot\php-err.log"
    if (-not (Wait-Port $WpPort 20)) { throw "PHP sunucusu $WpPort portunda başlamadı." }
    # İkinci PHP sunucusu (WpPort+2): HelpNest'in WooCommerce REST çağrıları için (HELPNEST_WOO_TRANSPORT). PHP'nin dahili sunucusu
    # Windows'ta tek iş parçacıklı; Hesabım'dan gelen istek sürerken HelpNest'in geri çağrısı aynı süreçte beklerdi.
    $api = $WpPort + 2
    if (-not (Test-Port $api)) {
        Start-Process -FilePath $Php -ArgumentList ($PhpArgs + @('-S', "127.0.0.1:$api", '-t', "`"$WpSite`"", "`"$WpRoot\router.php`"")) `
            -WorkingDirectory $WpSite -WindowStyle Hidden -RedirectStandardOutput "$WpRoot\php-api-out.log" -RedirectStandardError "$WpRoot\php-api-err.log"
        Wait-Port $api 20 | Out-Null
    }
}
function Stop-Ours {
    # Yalnızca bu kurulumun süreçleri: komut satırında bu klasör geçen php/mysqld.
    Get-CimInstance Win32_Process | Where-Object { $_.Name -in 'php.exe', 'mysqld.exe' -and $_.CommandLine -and $_.CommandLine.Contains($WpRoot) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}
function Invoke-WpPhp([string]$script, [string[]]$scriptArgs = @()) {
    & $Php @PhpArgs $script $WpSite @scriptArgs
    if ($LASTEXITCODE -ne 0) { throw "PHP betiği başarısız: $script" }
}
