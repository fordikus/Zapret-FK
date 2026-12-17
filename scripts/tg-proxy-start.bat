@echo off
setlocal EnableExtensions
chcp 65001 >nul
title Zapret FK :: Запуск Telegram Прокси

:: Устанавливает и запускает фоновую службу Telegram MTProto WS Прокси (127.0.0.1:1443)

set "ROOT=%~dp0.."
set "EXE=%ROOT%\app\ZapretFK.exe"

net session >nul 2>&1
if %errorlevel% neq 0 (
    set "ELEVATE_TARGET=%~f0"
    set "ELEVATE_DIR=%~dp0"
    set "ELEVATE_ARGS=%*"
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$target=$env:ELEVATE_TARGET; $dir=$env:ELEVATE_DIR; $a=$env:ELEVATE_ARGS; $cmd=if([string]::IsNullOrWhiteSpace($a)){\"`\"$target`\"\"}else{\"`\"$target`\" $a\"}; Start-Process -FilePath 'cmd.exe' -ArgumentList '/d','/c',$cmd -WorkingDirectory $dir -Verb RunAs"
    exit /b %errorlevel%
)

if not exist "%EXE%" (
    echo [ОШИБКА] Не найден "%EXE%".
    if /i not "%~1"=="--no-pause" pause
    exit /b 1
)

"%EXE%" --tg-start
set "EXIT_CODE=%errorlevel%"
if /i not "%~1"=="--no-pause" (
    echo.
    pause
)
exit /b %EXIT_CODE%
