@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
rem HelpNest demo baslatici: tek tikla NestLM (8080), yerel WordPress (8090) ve HelpNest (5095) acilir.
rem   baslat.bat          -> hepsini baslatir, magazayi ve paneli tarayicida acar
rem   baslat.bat durdur   -> HelpNest ve WordPress'i durdurur (NestLM penceresini kendiniz kapatin)
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"

rem KUR-HEPSI.bat ile kurulduysa her sey bu klasorun icindedir: ayni kurulumun baslaticisi kullanilir.
if exist "%~dp0araclar\kurulum-tamam.txt" (
  if /i "%~1"=="durdur" (powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\kur\demo-durdur.ps1") else (powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\kur\demo-baslat.ps1")
  echo.
  pause
  exit /b
)

if /i "%~1"=="durdur" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\wp-dev\demo\helpnest-baslat.ps1" -Durdur
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\wp-dev\baslat.ps1" -Durdur
  echo HelpNest ve WordPress durduruldu. NestLM penceresini kapatarak dil modelini durdurabilirsiniz.
  exit /b 0
)

if not exist "%USERPROFILE%\wp-helpnest\site\wp-config.php" (
  echo Demo henuz kurulmamis. Once bir kez, internet varken KUR-HEPSI.bat dosyasina cift tiklayin.
  echo WordPress, PHP, MySQL, .NET, Python ve NestLM bu klasorun icine kurulur ^(NestLM ile yaklasik 3,5 GB indirme^).
  pause
  exit /b 1
)

echo [1/3] NestLM ^(yerel dil modeli, 8080^)
powershell -NoProfile -Command "try { Invoke-RestMethod http://127.0.0.1:8080/health -TimeoutSec 3 | Out-Null; exit 0 } catch { exit 1 }"
if errorlevel 1 (
  start "NestLM" cmd /k "%~dp0pencere-2-yerel-model.bat"
  echo       Ayri pencerede aciliyor; model yuklenene kadar bekleniyor ^(en fazla 3 dk^)...
  powershell -NoProfile -Command "for ($i = 0; $i -lt 90; $i++) { try { Invoke-RestMethod http://127.0.0.1:8080/health -TimeoutSec 2 | Out-Null; exit 0 } catch { Start-Sleep 2 } }; exit 1"
  if errorlevel 1 (
    echo       UYARI: NestLM yanit vermedi; HelpNest dil modelsiz calisir. NestLM penceresindeki hataya bakin.
  ) else (
    echo       HAZIR: NestLM sunucusu acildi ^(http://127.0.0.1:8080^).
  )
) else (
  echo       Zaten acik ^(http://127.0.0.1:8080^).
)

echo [2/3] WordPress ^(MySQL 3307 + magaza 8090^)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\wp-dev\baslat.ps1"

echo [3/3] HelpNest ^(panel 5095^)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\wp-dev\demo\helpnest-baslat.ps1"
if errorlevel 1 (
  echo HATA: HelpNest baslatilamadi. Gunluk: .test-runs\demo-veri\err.log
  pause
  exit /b 1
)

echo.
echo Hazir.
echo   Magaza:              http://127.0.0.1:8090
echo   WordPress yonetimi:  http://127.0.0.1:8090/wp-admin/
echo   HelpNest paneli:     http://127.0.0.1:5095
echo Ilk sohbet sorusundan once yaklasik 30 sn bekleyin. Kapatmak icin: baslat.bat durdur
start "" "http://127.0.0.1:8090"
start "" "http://127.0.0.1:5095"
rem WordPress yonetim panelini ayri gizli pencerede ac: boylece musteri oturumu (musteri1) ile admin oturumu cakisip magazaya yonlendirmez.
set "WP_ADMIN_URL=http://127.0.0.1:8090/wp-admin/"
if exist "%ProgramFiles%\Google\Chrome\Application\chrome.exe" (
  start "" "%ProgramFiles%\Google\Chrome\Application\chrome.exe" --incognito "%WP_ADMIN_URL%"
) else if exist "%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe" (
  start "" "%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe" --incognito "%WP_ADMIN_URL%"
) else if exist "%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe" (
  start "" "%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe" --inprivate "%WP_ADMIN_URL%"
) else if exist "%ProgramFiles%\Microsoft\Edge\Application\msedge.exe" (
  start "" "%ProgramFiles%\Microsoft\Edge\Application\msedge.exe" --inprivate "%WP_ADMIN_URL%"
) else (
  start "" "%WP_ADMIN_URL%"
)
endlocal
