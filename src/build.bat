@echo off
setlocal EnableExtensions
chcp 65001 >nul
cd /d "%~dp0"

set "DOTNET_BIN=dotnet"
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" (
    "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" --list-sdks 2>nul | findstr /b "8\." >nul 2>&1 && set "DOTNET_BIN=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
)
if "%DOTNET_BIN%"=="dotnet" if exist "%USERPROFILE%\.dotnet\dotnet.exe" (
    "%USERPROFILE%\.dotnet\dotnet.exe" --list-sdks 2>nul | findstr /b "8\." >nul 2>&1 && set "DOTNET_BIN=%USERPROFILE%\.dotnet\dotnet.exe"
)

net session >nul 2>&1
if %errorlevel% equ 0 (
    sc stop ZapretFK_TgProxy >nul 2>&1
    taskkill /F /IM ZapretFK.exe /T >nul 2>&1
    taskkill /F /IM ZapretFK.Cli.exe /T >nul 2>&1
    timeout /t 1 /nobreak >nul
)

echo Building ZapretFK (Release, self-contained)...
if exist "%~dp0..\app" rmdir /s /q "%~dp0..\app"
"%DOTNET_BIN%" publish ZapretFK.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o "%~dp0..\app"
if errorlevel 1 (
    echo [ERROR] Build failed!
    if /i not "%~1"=="--no-pause" pause
    exit /b 1
)

if exist "%~dp0obj" rmdir /s /q "%~dp0obj"
if exist "%~dp0bin" rmdir /s /q "%~dp0bin"

echo Build succeeded: %~dp0..\app\ZapretFK.exe
if /i not "%~1"=="--no-pause" pause
exit /b 0
