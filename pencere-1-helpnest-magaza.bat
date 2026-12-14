@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "HELPNEST_LLM_BACKEND=llamacpp"
set "HELPNEST_LLM_URL=http://127.0.0.1:8080"
set "HELPNEST_LLM_MODEL=helpnest"
call "%~dp0baslat.bat"
