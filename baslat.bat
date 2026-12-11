@echo off
chcp 65001 >nul
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
set NUGET_PACKAGES=%~dp0.packages
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
echo Magaza: http://localhost:8000
echo HelpNest: http://localhost:5090
dotnet run --project HelpNest/HelpNest.csproj --no-launch-profile -- --urls "http://127.0.0.1:8000;http://127.0.0.1:5090"
