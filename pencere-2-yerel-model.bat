@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
rem 0. Arka uc secimi: NVIDIA ekran karti ve llama.cpp CUDA surumu varsa CUDA (-ngl 99, baglam 4096), yoksa CPU (-ngl 0, baglam 2048).
rem    CUDA paketi KENDILIGINDEN INDIRILMEZ (dosya adi ve boyut kullaniciya sorulmadan indirme yapilmaz); asagidaki klasorlerden birine acin:
rem    %~dp0.test-runs\llama-cuda\  veya  %~dp0llama-cuda\  veya LLAMA_SERVER_CUDA ortam degiskeni.
rem    Kaynak: https://github.com/ggml-org/llama.cpp/releases  (llama-*-bin-win-cuda-*-x64.zip + ayni surumun cudart-llama-bin-win-cuda-*-x64.zip)
rem    Port 8080 (WordPress yerel sitesi 8090, HelpNest 5095/8010 kullanir; cakisma yok).
set "LLAMA_BACKEND=cpu"
set "NGL=0"
set "CTX=2048"
where nvidia-smi >nul 2>nul
if not errorlevel 1 (
  if defined LLAMA_SERVER_CUDA if not exist "%LLAMA_SERVER_CUDA%" set "LLAMA_SERVER_CUDA="
  if not defined LLAMA_SERVER_CUDA if exist "%~dp0.test-runs\llama-cuda\llama-server.exe" set "LLAMA_SERVER_CUDA=%~dp0.test-runs\llama-cuda\llama-server.exe"
  if not defined LLAMA_SERVER_CUDA if exist "%~dp0llama-cuda\llama-server.exe" set "LLAMA_SERVER_CUDA=%~dp0llama-cuda\llama-server.exe"
  if defined LLAMA_SERVER_CUDA (
    set "LLAMA_BACKEND=cuda"
    set "NGL=99"
    set "CTX=4096"
  ) else (
    echo NVIDIA ekran karti bulundu ama llama.cpp CUDA surumu yok; CPU surumu kullanilacak.
    echo CUDA surumunu su klasore acarsaniz sonraki acilista kullanilir: %~dp0.test-runs\llama-cuda\
  )
)
rem Blok icinde %LLAMA_SERVER_CUDA% bos okunur (cmd blogu bastan acar) ve CPU surumune dusulurdu; bu yuzden blok disinda atanir.
if "%LLAMA_BACKEND%"=="cuda" set "LLAMA_SERVER=%LLAMA_SERVER_CUDA%"

rem 1. llama-server.exe konumunu bul (yerel klasorler -> PATH -> otomatik indir)
if defined LLAMA_SERVER if not exist "%LLAMA_SERVER%" set "LLAMA_SERVER="
if not defined LLAMA_SERVER if exist "%~dp0.test-runs\llama-cpu\llama-server.exe" set "LLAMA_SERVER=%~dp0.test-runs\llama-cpu\llama-server.exe"
if not defined LLAMA_SERVER if exist "%~dp0llama-cpu\llama-server.exe" set "LLAMA_SERVER=%~dp0llama-cpu\llama-server.exe"
if not defined LLAMA_SERVER for /f "delims=" %%I in ('where llama-server.exe 2^>nul') do if not defined LLAMA_SERVER set "LLAMA_SERVER=%%I"

if not defined LLAMA_SERVER (
  echo llama-server.exe bulunamadi; resmi llama.cpp Windows CPU surumu indiriliyor...
  powershell -NoProfile -ExecutionPolicy Bypass -Command ^
    "$ErrorActionPreference='Stop';" ^
    "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12;" ^
    "$dir = Join-Path (Get-Location) '.test-runs\llama-cpu';" ^
    "New-Item -ItemType Directory -Force -Path $dir | Out-Null;" ^
    "$rels = Invoke-RestMethod -Uri 'https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10' -Headers @{'User-Agent'='HelpNest'};" ^
    "$asset = $rels | ForEach-Object { $_.assets } | Where-Object { $_.name -match 'bin-win-cpu-x64\.zip$' } | Select-Object -First 1;" ^
    "if (-not $asset) { throw 'Windows x64 CPU paketi bulunamadi.' }" ^
    "$zip = Join-Path (Get-Location) '.test-runs\llama-cpu.zip';" ^
    "Write-Host ('Indiriliyor: ' + $asset.name);" ^
    "Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zip -UseBasicParsing;" ^
    "Expand-Archive -Path $zip -DestinationPath $dir -Force;" ^
    "Remove-Item $zip -Force -ErrorAction SilentlyContinue"
  if exist "%~dp0.test-runs\llama-cpu\llama-server.exe" set "LLAMA_SERVER=%~dp0.test-runs\llama-cpu\llama-server.exe"
)

if not defined LLAMA_SERVER (
  echo.
  echo HATA: llama-server.exe bulunamadi ve otomatik indirilemedi.
  echo Internet baglantinizi kontrol edin veya llama.cpp Windows x64 CPU surumunu
  echo su klasore acin: %~dp0.test-runs\llama-cpu\
  goto failed
)

rem 2. Temel GGUF modelini bul (proje koku -> model\ -> Masaustu\NestLM -> Hugging Face otomatik indir)
set "NESTLM_HF_URL=https://huggingface.co/UmutKaanBori/nestlm-base-gguf/resolve/main/nestlm-base-Q4_K_M.gguf"
if defined NESTLM_BASE if not exist "%NESTLM_BASE%" set "NESTLM_BASE="
if not defined NESTLM_BASE if exist "%~dp0nestlm-base-Q4_K_M.gguf" set "NESTLM_BASE=%~dp0nestlm-base-Q4_K_M.gguf"
if not defined NESTLM_BASE if exist "%~dp0model\nestlm-base-Q4_K_M.gguf" set "NESTLM_BASE=%~dp0model\nestlm-base-Q4_K_M.gguf"
if not defined NESTLM_BASE if exist "%USERPROFILE%\Desktop\NestLM\nestlm-base-Q4_K_M.gguf" set "NESTLM_BASE=%USERPROFILE%\Desktop\NestLM\nestlm-base-Q4_K_M.gguf"
if not defined NESTLM_BASE if exist "%USERPROFILE%\OneDrive\Desktop\NestLM\nestlm-base-Q4_K_M.gguf" set "NESTLM_BASE=%USERPROFILE%\OneDrive\Desktop\NestLM\nestlm-base-Q4_K_M.gguf"

if not defined NESTLM_BASE (
  echo nestlm-base-Q4_K_M.gguf bulunamadi; Hugging Face uzerinden indiriliyor ^(~2.33 GB^)...
  if not exist "%~dp0model" mkdir "%~dp0model"
  if exist "%SystemRoot%\System32\curl.exe" (
    "%SystemRoot%\System32\curl.exe" -L --fail --retry 3 -C - -o "%~dp0model\nestlm-base-Q4_K_M.gguf.part" "%NESTLM_HF_URL%"
    if errorlevel 1 (
      del /f /q "%~dp0model\nestlm-base-Q4_K_M.gguf.part" >nul 2>&1
      "%SystemRoot%\System32\curl.exe" -L --fail --retry 3 -o "%~dp0model\nestlm-base-Q4_K_M.gguf.part" "%NESTLM_HF_URL%"
    )
  ) else (
    powershell -NoProfile -ExecutionPolicy Bypass -Command ^
      "$ErrorActionPreference='Stop';" ^
      "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12;" ^
      "$wc = New-Object System.Net.WebClient;" ^
      "$wc.DownloadFile('%NESTLM_HF_URL%', (Join-Path (Get-Location) 'model\nestlm-base-Q4_K_M.gguf.part'))"
  )
  if exist "%~dp0model\nestlm-base-Q4_K_M.gguf.part" (
    echo Indirilen modelin SHA-256 butunlugu dogrulaniyor...
    powershell -NoProfile -ExecutionPolicy Bypass -Command ^
      "$ErrorActionPreference='Stop';" ^
      "$part = Join-Path (Get-Location) 'model\nestlm-base-Q4_K_M.gguf.part';" ^
      "$dest = Join-Path (Get-Location) 'model\nestlm-base-Q4_K_M.gguf';" ^
      "$manifestPath = Join-Path (Get-Location) 'model\gguf_manifest.json';" ^
      "$expected = 'da407ca1f3ad060c34fce5d6c853b90271d4dedd66cc913bfd0616560d5c1971';" ^
      "if (Test-Path $manifestPath) { $m = Get-Content $manifestPath -Raw | ConvertFrom-Json; if ($m.base_sha256) { $expected = $m.base_sha256.ToLower() } };" ^
      "$actual = (Get-FileHash -Path $part -Algorithm SHA256).Hash.ToLower();" ^
      "if ($actual -ne $expected) { Remove-Item $part -Force -ErrorAction SilentlyContinue; throw ('SHA-256 uyusmadi! Beklenen: ' + $expected + ', Bulunan: ' + $actual) };" ^
      "Move-Item -Path $part -Destination $dest -Force"
  )
  if exist "%~dp0model\nestlm-base-Q4_K_M.gguf" set "NESTLM_BASE=%~dp0model\nestlm-base-Q4_K_M.gguf"
)

if not defined NESTLM_BASE (
  echo.
  echo HATA: Temel model dosyasi ^(nestlm-base-Q4_K_M.gguf^) bulunamadi ve otomatik indirilemedi.
  echo Internet baglantinizi kontrol edin veya dosyayi su adresten indirip model\ klasorune koyun:
  echo https://huggingface.co/UmutKaanBori/nestlm-base-gguf
  goto failed
)

rem "pencere-2-yerel-model.bat indir": yalnizca llama.cpp ve modeli indirir, sunucuyu acmaz (KUR-HEPSI.bat kullanir).
if /i "%~1"=="indir" (
  echo NestLM dosyalari hazir.
  exit /b 0
)

rem 3. LoRA adaptorunu bul (istege bagli; varsa eklenir)
if defined NESTLM_ADAPTER if not exist "%NESTLM_ADAPTER%" set "NESTLM_ADAPTER="
if not defined NESTLM_ADAPTER if exist "%~dp0nestlm-adapter-f16.gguf" set "NESTLM_ADAPTER=%~dp0nestlm-adapter-f16.gguf"
if not defined NESTLM_ADAPTER if exist "%~dp0model\nestlm-adapter-f16.gguf" set "NESTLM_ADAPTER=%~dp0model\nestlm-adapter-f16.gguf"
if not defined NESTLM_ADAPTER if exist "%USERPROFILE%\Desktop\NestLM\nestlm-adapter-f16.gguf" set "NESTLM_ADAPTER=%USERPROFILE%\Desktop\NestLM\nestlm-adapter-f16.gguf"
if not defined NESTLM_ADAPTER if exist "%USERPROFILE%\OneDrive\Desktop\NestLM\nestlm-adapter-f16.gguf" set "NESTLM_ADAPTER=%USERPROFILE%\OneDrive\Desktop\NestLM\nestlm-adapter-f16.gguf"

echo Sunucu : %LLAMA_SERVER%
echo Model  : %NESTLM_BASE%
if defined NESTLM_ADAPTER (
  echo Adaptor: %NESTLM_ADAPTER%
) else (
  echo UYARI  : nestlm-adapter-f16.gguf bulunamadi; temel model LoRA olmadan baslatiliyor.
)
echo NestLM yukleniyor. Ilk acilis birkac saniye surebilir...
echo Arka uc : %LLAMA_BACKEND%  ^(-ngl %NGL%, baglam %CTX%^)
echo Hazir oldugunda adres: http://127.0.0.1:8080/health
title NestLM Yukleniyor...
if not exist "%~dp0model" mkdir "%~dp0model"
>"%~dp0model\.llm-backend" echo %LLAMA_BACKEND%

rem Sunucu /health uzerinden hazir oldugunda konsolda belirgin uyari + ses + Windows bildirimi goster.
start "" /b powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ok=$false; for($i=0;$i -lt 120;$i++){ Start-Sleep -Milliseconds 1500; try{ Invoke-RestMethod 'http://127.0.0.1:8080/health' -TimeoutSec 2 | Out-Null; $ok=$true; break }catch{} };" ^
  "if($ok){ try{ $Host.UI.RawUI.WindowTitle='NestLM HAZIR - http://127.0.0.1:8080' }catch{};" ^
  "  Write-Host ''; Write-Host '============================================================' -ForegroundColor Green;" ^
  "  Write-Host '  NESTLM SUNUCUSU ACILDI VE HAZIR! (http://127.0.0.1:8080)' -ForegroundColor Green;" ^
  "  Write-Host '============================================================' -ForegroundColor Green; Write-Host '';" ^
  "  try{ [console]::Beep(880,150); [console]::Beep(1175,200) }catch{};" ^
  "  try{ Add-Type -AssemblyName System.Windows.Forms; $n=New-Object System.Windows.Forms.NotifyIcon; $n.Icon=[System.Drawing.SystemIcons]::Information; $n.Visible=$true; $n.ShowBalloonTip(5000,'NestLM Hazir','Yerel dil modeli sunucusu (8080) acildi ve kullanima hazir.',[System.Windows.Forms.ToolTipIcon]::Info); Start-Sleep 6; $n.Dispose() }catch{} }"

if defined NESTLM_ADAPTER (
  "%LLAMA_SERVER%" -m "%NESTLM_BASE%" --lora "%NESTLM_ADAPTER%" --alias helpnest --host 127.0.0.1 --port 8080 --ctx-size %CTX% -ngl %NGL% -lv 1
) else (
  "%LLAMA_SERVER%" -m "%NESTLM_BASE%" --alias helpnest --host 127.0.0.1 --port 8080 --ctx-size %CTX% -ngl %NGL% -lv 1
)

del "%~dp0model\.llm-backend" >nul 2>nul
if errorlevel 1 (
  echo.
  echo HATA: Yerel model sunucusu baslatilamadi. Yukaridaki mesaji kontrol edin.
  goto failed
)
exit /b 0

:failed
if /i "%~1"=="indir" exit /b 1
echo.
echo Pencereyi kapatmak icin bir tusa basin.
pause >nul
exit /b 1
