@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo HelpNest demo kurulumu: .NET, PHP, MySQL, Python, WordPress ve WooCommerce bu klasorun icine kurulur.
echo Internet gerekir; toplam indirme yaklasik 1 GB, sure 15-25 dakika.
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\kur\kur-hepsi.ps1" %*
echo.
pause
