@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo HelpNest demo kurulumu: .NET, PHP, MySQL, Python, WordPress, WooCommerce ve NestLM bu klasorun icine kurulur.
echo Internet gerekir; toplam indirme yaklasik 3,5 GB ^(2,5 GB kadari NestLM modeli^).
echo Kurulum 15-25 dakika, NestLM indirmesi internet hiziniza gore ek sure alir.
echo NestLM olmadan kurmak icin: KUR-HEPSI.bat -NestLMsiz
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\kur\kur-hepsi.ps1" %*
echo.
pause
