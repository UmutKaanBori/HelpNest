@echo off
chcp 65001 >nul
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
rem Yerel demo kolayliklari (otomatik magaza paneli oturumu, gelistirme izleri) yalnizca Development ortaminda acilir.
if not defined ASPNETCORE_ENVIRONMENT set "ASPNETCORE_ENVIRONMENT=Development"
rem Yerel NestLM sunucusu (pencere-2-yerel-model.bat) aciksa otomatik baglanir; kapaliysa kural/politika akisina duser.
if not defined HELPNEST_LLM_BACKEND set "HELPNEST_LLM_BACKEND=llamacpp"
if not defined HELPNEST_LLM_URL set "HELPNEST_LLM_URL=http://127.0.0.1:8080"
if not defined HELPNEST_LLM_MODEL set "HELPNEST_LLM_MODEL=helpnest"
rem NestLM sunumda kullanilir: kural/politika cevaplarini dogallastirir (rephrase). Siparis/iade araclari NestLM ile secilmez.
if not defined HELPNEST_LLM_MODE set "HELPNEST_LLM_MODE=rephrase"
rem Yerel WooCommerce anahtari Git'e girmez; varsa yalnizca bu sunucu surecine yuklenir.
if exist ".test-runs\woocommerce-local-secret.txt" set /p HELPNEST_WOO_CREDENTIALS=<".test-runs\woocommerce-local-secret.txt"
if exist ".test-runs\models" set "HELPNEST_MODELS_DIR=%CD%\.test-runs\models"
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
echo Yerel Manavınız demosu: http://localhost:8000
echo Magaza yonetimi: http://localhost:8000/magaza-yonetim
rem Yerel WordPress (tools\wp-dev): kuruluysa arka planda baslatilir, kurulu degilse sessizce gecilir.
if exist "%USERPROFILE%\wp-helpnest\site\wp-config.php" start "" /min powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\wp-dev\baslat.ps1" -Sessiz
echo HelpNest yonetimi: http://localhost:5090
echo Gercek WooCommerce magazasi WordPress Studio'da ayri baslatilir.
if not exist "HelpNest\obj\project.assets.json" (
  echo Ilk kurulum icin NuGet paketleri hazirlaniyor...
  dotnet restore HelpNest/HelpNest.csproj
  if errorlevel 1 exit /b 1
)
dotnet run --project HelpNest/HelpNest.csproj --no-launch-profile --no-restore -- --urls "http://127.0.0.1:8000;http://127.0.0.1:5090"
