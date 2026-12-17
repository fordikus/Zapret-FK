@echo off
setlocal EnableExtensions
chcp 65001 >nul
title ZapretFK

:: Главная точка входа ZapretFK (интерактивное меню)
:: Поддерживаемые аргументы: --no-splash, --status, --start, --stop, --tg-start, --tg-stop, --tg-status

set "ROOT=%~dp0"
set "EXE=%ROOT%app\ZapretFK.exe"

if /i "%~1"=="--help" goto :run_direct
if /i "%~1"=="-h" goto :run_direct
if /i "%~1"=="--status" goto :run_direct
if /i "%~1"=="--tg-status" goto :run_direct

net session >nul 2>&1
if %errorlevel% neq 0 (
    set "ELEVATE_TARGET=%~f0"
    set "ELEVATE_DIR=%~dp0"
    set "ELEVATE_ARGS=%*"
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$target=$env:ELEVATE_TARGET; $dir=$env:ELEVATE_DIR; $a=$env:ELEVATE_ARGS; $cmd=if([string]::IsNullOrWhiteSpace($a)){\"`\"$target`\"\"}else{\"`\"$target`\" $a\"}; Start-Process -FilePath 'cmd.exe' -ArgumentList '/d','/c',$cmd -WorkingDirectory $dir -Verb RunAs"
    exit /b %errorlevel%
)

:run_direct
if not exist "%EXE%" (
    if exist "%ROOT%src\build.bat" (
        echo [ZapretFK] Сборка исполняемого файла...
        call "%ROOT%src\build.bat" --no-pause
    )
)

if not exist "%EXE%" (
    echo [ОШИБКА] Не найден "%EXE%". Переустановите релиз или запустите src\build.bat.
    pause
    exit /b 1
)

pushd "%ROOT%" >nul 2>&1
"%EXE%" %*
set "EXIT_CODE=%errorlevel%"
popd >nul 2>&1
exit /b %EXIT_CODE%
