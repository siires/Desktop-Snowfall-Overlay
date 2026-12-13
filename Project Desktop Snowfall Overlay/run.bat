@echo off
setlocal
set "ROOT_DIR=%~dp0"
set "EXE_PATH=%ROOT_DIR%build\DesktopSnowfallOverlay.exe"

if not exist "%EXE_PATH%" (
    echo Building DesktopSnowfallOverlay.exe...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT_DIR%build.ps1"
    if errorlevel 1 (
        echo Build failed.
        pause
        exit /b 1
    )
)

start "" "%EXE_PATH%" %*
endlocal
