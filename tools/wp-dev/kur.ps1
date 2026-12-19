# HelpNest yerel WordPress + WooCommerce kurulumu.
#   powershell -ExecutionPolicy Bypass -File tools\wp-dev\kur.ps1
# Kaynak: önce yerel WordPress klasörü ($env:HELPNEST_WP_SOURCE, varsayılan Masaüstü\wordpress) kopyalanır; yoksa resmi
# wordpress.org paketleri indirilir. Kaynak klasör ve onun veritabanı değiştirilmez: kurulum ayrı klasörde, ayrı MySQL
# örneğinde (kendi veri klasörü, port 3307) ve ayrı web portunda (8090) çalışır.
. "$PSScriptRoot\ortak.ps1"
$sw = [Diagnostics.Stopwatch]::StartNew()
if (-not $Php) { throw 'PHP bulunamadı (HELPNEST_PHP ile yolu verin).' }
if (-not $MysqlD) { throw 'mysqld bulunamadı (HELPNEST_MYSQLD ile yolu verin). MySQL 8.x gerekli.' }
if (Test-Path $WpSite) { throw "$WpSite zaten var. Yeniden kurmak için önce tools\wp-dev\sifirla.ps1 çalıştırın." }
New-Item -ItemType Directory -Force $WpRoot, $WpSite | Out-Null

# 1) WordPress ve WooCommerce dosyaları
if (Test-Path (Join-Path $SourceWp 'wp-includes\version.php')) {
    Write-Host "WordPress kaynak klasörden kopyalanıyor: $SourceWp"
    # Kaynağın yapılandırması, yüklemeleri, özel temaları, mu-plugins ve başka projelere ait dosyaları alınmaz.
    robocopy $SourceWp $WpSite /E /NFL /NDL /NJH /NJS /NP /XD (Join-Path $SourceWp 'wp-content') (Join-Path $SourceWp 'opencart') /XF wp-config.php *.log *.txt | Out-Null
    New-Item -ItemType Directory -Force "$WpSite\wp-content\plugins", "$WpSite\wp-content\themes", "$WpSite\wp-content\uploads" | Out-Null
    Copy-Item (Join-Path $SourceWp 'wp-content\index.php') "$WpSite\wp-content\" -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $SourceWp 'license.txt') $WpSite -ErrorAction SilentlyContinue
    foreach ($t in 'twentytwentyfive') { if (Test-Path "$SourceWp\wp-content\themes\$t") { robocopy "$SourceWp\wp-content\themes\$t" "$WpSite\wp-content\themes\$t" /E /NFL /NDL /NJH /NJS /NP | Out-Null } }
    if (Test-Path "$SourceWp\wp-content\languages") { robocopy "$SourceWp\wp-content\languages" "$WpSite\wp-content\languages" /E /NFL /NDL /NJH /NJS /NP | Out-Null }
    if (Test-Path "$SourceWp\wp-content\plugins\woocommerce") { robocopy "$SourceWp\wp-content\plugins\woocommerce" "$WpSite\wp-content\plugins\woocommerce" /E /NFL /NDL /NJH /NJS /NP | Out-Null }
}
if (-not (Test-Path "$WpSite\wp-includes\version.php")) {
    Write-Host 'WordPress indiriliyor (wordpress.org/latest.zip, ~42 MB)'
    $zip = Join-Path $WpRoot 'wordpress.zip'
    Invoke-WebRequest 'https://wordpress.org/latest.zip' -OutFile $zip -UseBasicParsing
    Expand-Archive $zip $WpRoot -Force; robocopy "$WpRoot\wordpress" $WpSite /E /MOVE /NFL /NDL /NJH /NJS /NP | Out-Null; Remove-Item $zip
}
if (-not (Test-Path "$WpSite\wp-content\plugins\woocommerce\woocommerce.php")) {
    Write-Host 'WooCommerce indiriliyor (downloads.wordpress.org, ~17 MB)'
    $zip = Join-Path $WpRoot 'woocommerce.zip'
    Invoke-WebRequest 'https://downloads.wordpress.org/plugin/woocommerce.latest-stable.zip' -OutFile $zip -UseBasicParsing
    Expand-Archive $zip "$WpSite\wp-content\plugins" -Force; Remove-Item $zip
}
Copy-Item "$PSScriptRoot\router.php" $WpRoot -Force

# 2) Ayrı MySQL örneği (şifresiz root yalnızca 127.0.0.1:3307'de; uygulama kendi kullanıcısıyla bağlanır)
if (-not (Test-Path $DbData)) {
    Write-Host "MySQL veri klasörü hazırlanıyor: $DbData"
    & $MysqlD --no-defaults --initialize-insecure "--datadir=$DbData" "--log-error=$WpRoot\mysql-init.err"
    if ($LASTEXITCODE -ne 0) { throw "MySQL veri klasörü hazırlanamadı: $WpRoot\mysql-init.err" }
}
Start-Db
$dbPass = New-Secret
$sql = "CREATE DATABASE IF NOT EXISTS $DbName CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci; " +
       "CREATE USER IF NOT EXISTS '$DbUser'@'127.0.0.1' IDENTIFIED BY '$dbPass'; ALTER USER '$DbUser'@'127.0.0.1' IDENTIFIED BY '$dbPass'; " +
       "GRANT ALL PRIVILEGES ON $DbName.* TO '$DbUser'@'127.0.0.1'; FLUSH PRIVILEGES;"
& $MysqlC --protocol=TCP -h 127.0.0.1 -P $DbPort -u root -e $sql
if ($LASTEXITCODE -ne 0) { throw 'Veritabanı oluşturulamadı.' }

# 3) wp-config.php (rastgele tuzlar, sabit adres)
$salts = 'AUTH_KEY','SECURE_AUTH_KEY','LOGGED_IN_KEY','NONCE_KEY','AUTH_SALT','SECURE_AUTH_SALT','LOGGED_IN_SALT','NONCE_SALT' |
    ForEach-Object { "define( '$_', '$(New-Secret 48)' );" }
$config = @"
<?php
// tools/wp-dev/kur.ps1 tarafından üretildi; git'e girmez.
define( 'DB_NAME', '$DbName' );
define( 'DB_USER', '$DbUser' );
define( 'DB_PASSWORD', '$dbPass' );
define( 'DB_HOST', '127.0.0.1:$DbPort' );
define( 'DB_CHARSET', 'utf8mb4' );
define( 'DB_COLLATE', '' );
$($salts -join "`n")
`$table_prefix = 'wp_';
define( 'WP_HOME', '$WpUrl' );
define( 'WP_SITEURL', '$WpUrl' );
define( 'WP_ENVIRONMENT_TYPE', 'local' );
define( 'WP_DEBUG', true );
define( 'WP_DEBUG_LOG', true );
define( 'WP_DEBUG_DISPLAY', false );
define( 'DISABLE_WP_CRON', true );
define( 'WP_HTTP_BLOCK_EXTERNAL', true ); // yerel test: dış çağrılar (güncelleme, pazar yeri) engellenir; 127.0.0.1 açık
define( 'WP_ACCESSIBLE_HOSTS', 'api.wordpress.org,downloads.wordpress.org' ); // PHP dahili sunucusu Windows'ta tek iş parçacıklı; cron kendine istek atınca kilitlenir. Cron: tools\wp-dev\cron.ps1
if ( ! defined( 'ABSPATH' ) ) { define( 'ABSPATH', __DIR__ . '/' ); }
require_once ABSPATH . 'wp-settings.php';
"@
[IO.File]::WriteAllText("$WpSite\wp-config.php", $config, (New-Object Text.UTF8Encoding $false))

# 4) Eklenti bağlantısı (kopya değil, junction) ve kurulum
& "$PSScriptRoot\eklentiyi-bagla.ps1"
# Sunum demosu basit şifre isteyebilir (demo-kur.ps1); verilmezse rastgele.
$adminPass = if ($env:HELPNEST_WP_ADMIN_SIFRE) { $env:HELPNEST_WP_ADMIN_SIFRE } else { New-Secret 15 }
$env:HELPNEST_WP_URL = $WpUrl
Invoke-WpPhp "$PSScriptRoot\wp-kur.php" @('install', 'HelpNest Manav (geliştirme)', 'admin', $adminPass, 'admin@helpnest.local')
Invoke-WpPhp "$PSScriptRoot\wp-kur.php" @('setup')
$custPass = New-Secret 12
if (-not $env:HELPNEST_SKIP_SEED) {
    $seed = & $Php @PhpArgs "$PSScriptRoot\wp-kur.php" $WpSite seed $custPass | Select-Object -Last 1
    Write-Host "Test verisi (sentetik): $($seed -replace 'sifre=\S+','sifre=***')"
}
[pscustomobject]@{ wpRoot = $WpRoot; url = $WpUrl; dbPort = $DbPort; dbName = $DbName; dbUser = $DbUser; dbPassword = $dbPass } |
    ConvertTo-Json | Set-Content $StateFile -Encoding UTF8
New-Item -ItemType Directory -Force (Split-Path $AdminFile) | Out-Null
$adminText = "url=$WpUrl/wp-admin/`nkullanici=admin`nsifre=$adminPass"
if (-not $env:HELPNEST_SKIP_SEED) { $adminText += "`nmusteri=musteri@helpnest.local`nmusteri_sifre=$custPass" }
$adminText | Set-Content $AdminFile -Encoding UTF8
Start-Web
$sw.Stop()
Write-Host ("Kurulum tamam ({0:N0} sn). Site: $WpUrl  Yönetim: $WpUrl/wp-admin/  Giriş bilgileri: .test-runs\wp-admin.txt" -f $sw.Elapsed.TotalSeconds)
