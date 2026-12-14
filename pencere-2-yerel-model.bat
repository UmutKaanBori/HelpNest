@echo off
chcp 65001 >nul
cd /d "%~dp0"
if not defined LLAMA_SERVER set "LLAMA_SERVER=%~dp0.test-runs\llama-cpu\llama-server.exe"
if not defined NESTLM_BASE set "NESTLM_BASE=%~dp0nestlm-base-Q4_K_M.gguf"
if not defined NESTLM_ADAPTER set "NESTLM_ADAPTER=%USERPROFILE%\Desktop\NestLM\nestlm-adapter-f16.gguf"
if not exist "%LLAMA_SERVER%" (
  echo HATA: llama-server.exe bulunamadi: %LLAMA_SERVER%
  goto failed
)
if not exist "%NESTLM_BASE%" (
  echo HATA: Temel model bulunamadi: %NESTLM_BASE%
  goto failed
)
if not exist "%NESTLM_ADAPTER%" (
  echo HATA: LoRA adaptoru bulunamadi: %NESTLM_ADAPTER%
  goto failed
)
echo NestLM yukleniyor. Ilk acilis birkac saniye surebilir...
echo Hazir oldugunda adres: http://127.0.0.1:8080/health
"%LLAMA_SERVER%" -m "%NESTLM_BASE%" --lora "%NESTLM_ADAPTER%" --alias helpnest --host 127.0.0.1 --port 8080 --ctx-size 2048 -ngl 0 -lv 1
if errorlevel 1 (
  echo.
  echo HATA: Yerel model sunucusu baslatilamadi. Yukaridaki mesaji kontrol edin.
  goto failed
)
exit /b 0
:failed
echo Pencereyi kapatmak icin bir tusa basin.
pause >nul
exit /b 1
