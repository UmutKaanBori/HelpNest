# Tek tıkla kurulum (Windows 10/11 x64, internet gerekir). KUR-HEPSI.bat bunu çalıştırır.
# Depo klasörünün içine kurar: araclar\ (.NET SDK, PHP, MySQL, Python), .venv\, wp-helpnest\ (WordPress). Sonra demo-kur.ps1 ile demo siteyi kurar.
param([switch]$Yeniden, [switch]$NestLMsiz)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
. "$PSScriptRoot\ortam.ps1"
New-Item -ItemType Directory -Force $Araclar, "$Araclar\indirilenler" | Out-Null
Start-Transcript -Path "$Araclar\kur.log" -Append | Out-Null
$sw = [Diagnostics.Stopwatch]::StartNew()
function Adim([string]$ad, [scriptblock]$govde) { Write-Host "`n=== $ad" -ForegroundColor Cyan; & $govde }
function Indir([string]$url, [string]$dosya) {
    if (Test-Path $dosya) { return }
    Write-Host "  indiriliyor: $url"
    Invoke-WebRequest $url -OutFile "$dosya.part" -UseBasicParsing
    Move-Item "$dosya.part" $dosya
}
function Cikar([string]$zip, [string]$hedef) {
    New-Item -ItemType Directory -Force $hedef | Out-Null
    tar -xf $zip -C $hedef
    if ($LASTEXITCODE -ne 0) { Expand-Archive $zip $hedef -Force }
}
function Kontrol([string]$ad) { if ($LASTEXITCODE -ne 0) { throw "$ad başarısız (çıkış kodu $LASTEXITCODE). Ayrıntı: $Araclar\kur.log" } }
try {
    $isaret = "$Araclar\kurulum-tamam.txt"
    if ((Test-Path $isaret) -and -not $Yeniden) {
        Write-Host 'Kurulum zaten yapılmış. Başlatmak için DEMO-BASLAT.bat. Sıfırdan kurmak için: KUR-HEPSI.bat -Yeniden' -ForegroundColor Yellow
        return
    }
    # Port çakışması: bu kurulum 3307, 8090, 8092, 5095 ve 8010'u kullanır.
    $busy = 3307, 8090, 8092, 5095, 8010 | Where-Object { Get-NetTCPConnection -LocalPort $_ -State Listen -ErrorAction SilentlyContinue }
    if ($busy -and -not $Yeniden) { Write-Host "Uyarı: şu portlar dolu: $($busy -join ', '). Daha önce başlatılmış bir demo ise DEMO-DURDUR.bat çalıştırın." -ForegroundColor Yellow }

    Adim '1/9 Visual C++ çalışma kitaplığı (MySQL ve PHP için)' {
        $vc = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64' -ErrorAction SilentlyContinue
        if ($vc -and $vc.Installed -eq 1) { Write-Host '  kurulu'; return }
        $exe = "$Araclar\indirilenler\vc_redist.x64.exe"
        Indir 'https://aka.ms/vs/17/release/vc_redist.x64.exe' $exe
        Write-Host '  Yönetici izni isteyebilir (Evet deyin).'
        try { Start-Process $exe -ArgumentList '/install', '/quiet', '/norestart' -Wait -Verb RunAs } catch { Write-Warning "Kurulamadı: $_. MySQL açılmazsa Microsoft'tan 'Visual C++ Redistributable x64' kurun." }
    }
    Adim '2/9 .NET 10 SDK' {
        if (Test-Path "$Araclar\dotnet\dotnet.exe") { Write-Host '  kurulu'; return }
        Indir 'https://dot.net/v1/dotnet-install.ps1' "$Araclar\indirilenler\dotnet-install.ps1"
        & "$Araclar\indirilenler\dotnet-install.ps1" -Channel 10.0 -InstallDir "$Araclar\dotnet" -NoPath
        if (-not (Test-Path "$Araclar\dotnet\dotnet.exe")) { throw '.NET SDK kurulamadı.' }
    }
    Adim '3/9 PHP 8.3' {
        if (Test-Path "$Araclar\php\php.exe") { Write-Host '  kurulu'; return }
        $j = Invoke-RestMethod 'https://downloads.php.net/~windows/releases/releases.json'
        $yol = $j.'8.3'.'nts-vs16-x64'.zip.path
        Indir "https://downloads.php.net/~windows/releases/$yol" "$Araclar\indirilenler\php.zip"
        Cikar "$Araclar\indirilenler\php.zip" "$Araclar\php"
        $ini = Get-Content "$Araclar\php\php.ini-development" -Raw
        $ini = $ini -replace '(?m)^;\s*extension_dir = "ext"', 'extension_dir = "ext"'
        $ini = $ini -replace '(?m)^;(extension=(curl|fileinfo|gd|intl|mbstring|mysqli|openssl|pdo_mysql|sodium|zip|exif))\s*$', '$1'
        $ini += "`r`ndate.timezone = Europe/Istanbul`r`n"
        Set-Content "$Araclar\php\php.ini" $ini -Encoding ASCII
        & "$Araclar\php\php.exe" -m | Out-Null; Kontrol 'PHP'
        Remove-Item "$Araclar\indirilenler\php.zip"
    }
    Adim '4/9 MySQL 8.4 (yalnızca bu klasör için, port 3307)' {
        if (Get-ChildItem "$Araclar\mysql" -Recurse -Filter mysqld.exe -ErrorAction SilentlyContinue) { Write-Host '  kurulu'; return }
        $url = $null
        foreach ($n in 40..0) {
            $u = "https://cdn.mysql.com/Downloads/MySQL-8.4/mysql-8.4.$n-winx64.zip"
            try { Invoke-WebRequest $u -Method Head -UseBasicParsing -TimeoutSec 30 | Out-Null; $url = $u; break } catch { }
        }
        if (-not $url) { throw 'MySQL 8.4 zip paketi bulunamadı (cdn.mysql.com).' }
        Write-Host '  (~280 MB, birkaç dakika sürebilir)'
        Indir $url "$Araclar\indirilenler\mysql.zip"
        Cikar "$Araclar\indirilenler\mysql.zip" "$Araclar\mysql"
        Remove-Item "$Araclar\indirilenler\mysql.zip"
    }
    Adim '5/9 Python 3.12 ve paketler' {
        if (-not (Test-Path "$Araclar\python\python.exe") -and -not (Test-Path "$Repo\.venv\Scripts\python.exe")) {
            $exe = "$Araclar\indirilenler\python-3.12.10-amd64.exe"
            Indir 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-amd64.exe' $exe
            Start-Process $exe -ArgumentList '/quiet', 'InstallAllUsers=0', "TargetDir=$Araclar\python", 'Include_launcher=0', 'Include_test=0', 'Include_doc=0', 'PrependPath=0', 'Shortcuts=0', 'AssociateFiles=0' -Wait
            if (-not (Test-Path "$Araclar\python\python.exe")) { throw 'Python kurulamadı.' }
        }
        if (-not (Test-Path "$Repo\.venv\Scripts\python.exe")) { & "$Araclar\python\python.exe" -m venv "$Repo\.venv"; Kontrol 'venv' }
        $py = "$Repo\.venv\Scripts\python.exe"
        & $py -m pip install --upgrade pip --quiet; Kontrol 'pip'
        & $py -m pip install -r "$Repo\requirements-demo.txt" --quiet; Kontrol 'pip install'
    }
    Adim '6/9 e5 dil modeli (~135 MB) ve HelpNest derlemesi' {
        $py = "$Repo\.venv\Scripts\python.exe"
        & $py "$Repo\ml\retrieval\download_model.py"; Kontrol 'e5 modeli'
        & "$Araclar\dotnet\dotnet.exe" build "$Repo\HelpNest\HelpNest.csproj" --disable-build-servers --nologo -v q; Kontrol 'HelpNest derlemesi'
    }
    Adim '7/9 Türkçe dil dosyası (WordPress)' {
        try {
            $v = (Invoke-RestMethod 'https://api.wordpress.org/core/version-check/1.7/?locale=tr_TR').offers[0].version
            Indir "https://downloads.wordpress.org/translation/core/$v/tr_TR.zip" "$Araclar\indirilenler\tr_TR.zip"
            Cikar "$Araclar\indirilenler\tr_TR.zip" "$env:HELPNEST_WP_SOURCE\wp-content\languages"
        } catch { Write-Warning "Türkçe dil dosyası indirilemedi, yönetim ekranı İngilizce kalabilir: $_" }
    }
    Adim '8/9 NestLM yerel dil modeli (Qwen3-4B tabanlı, ~2,5 GB)' {
        if ($NestLMsiz) { Write-Host '  atlandı (-NestLMsiz)'; return }
        # İnen model SHA-256 ile doğrulanır. İndirilemezse kurulum durmaz: HelpNest dil modeli olmadan da çalışır.
        & "$Repo\pencere-2-yerel-model.bat" indir
        if ($LASTEXITCODE -eq 0) { Set-Content $NestLMIsaret (Get-Date -Format 'yyyy-MM-dd HH:mm') -Encoding ASCII }
        else { Write-Warning 'NestLM indirilemedi. Sonra pencere-2-yerel-model.bat dosyasını açarak tekrar deneyebilirsiniz.' }
    }
    Adim '9/9 Demo site: WordPress, WooCommerce, ürünler, sipariş geçmişi, HelpNest bağlantısı, modeller (~5-8 dk)' {
        . "$PSScriptRoot\ortam.ps1"   # MySQL yolu artık biliniyor
        if (-not $env:HELPNEST_MYSQLD) { throw 'mysqld bulunamadı.' }
        & powershell -NoProfile -ExecutionPolicy Bypass -File "$Repo\tools\wp-dev\demo-kur.ps1" -Sifirla
        Kontrol 'demo-kur.ps1'
    }
    Set-Content $isaret (Get-Date -Format 'yyyy-MM-dd HH:mm') -Encoding ASCII
    Write-Host ("`nKurulum tamam ({0:N0} dk)." -f $sw.Elapsed.TotalMinutes) -ForegroundColor Green
    if (-not $NestLMsiz) { Start-NestLM }
    Write-Host 'Site: http://127.0.0.1:8090   HelpNest: http://127.0.0.1:5095'
    Write-Host 'Hesaplar: .test-runs\wp-demo-hesaplar.txt   Sonraki açılışlarda: DEMO-BASLAT.bat'
} catch {
    Write-Host "`nHATA: $_" -ForegroundColor Red
    Write-Host "Ayrıntı: $Araclar\kur.log. Düzeltip KUR-HEPSI.bat'ı tekrar çalıştırabilirsiniz (tamamlanan adımlar atlanır)." -ForegroundColor Red
    exit 1
} finally { Stop-Transcript | Out-Null }
