@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "LLAMA_SERVER=%~dp0.test-runs\llama-cpu\llama-server.exe"
set "NESTLM_BASE=%~dp0nestlm-base-Q4_K_M.gguf"
set "NESTLM_ADAPTER=%USERPROFILE%\Desktop\NestLM\nestlm-adapter-f16.gguf"
if not exist "%LLAMA_SERVER%" goto missing
if not exist "%NESTLM_BASE%" goto missing
if not exist "%NESTLM_ADAPTER%" goto missing
echo NestLM yerel model sunucusu: http://127.0.0.1:8080
"%LLAMA_SERVER%" -m "%NESTLM_BASE%" --lora "%NESTLM_ADAPTER%" --alias helpnest --host 127.0.0.1 --port 8080 --ctx-size 2048 -ngl 0
exit /b %errorlevel%
:missing
echo Model sunucusu veya GGUF dosyalari bulunamadi.
echo Sunucu: %LLAMA_SERVER%
echo Temel model: %NESTLM_BASE%
echo Adapter: %NESTLM_ADAPTER%
exit /b 1
