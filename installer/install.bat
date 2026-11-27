@echo off
REM Remove Windows "downloaded from internet" block on all files
powershell -NoProfile -Command "Get-ChildItem '%~dp0' -Recurse | Unblock-File"

REM Run the installer, elevated
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoExit','-NoProfile','-ExecutionPolicy','Bypass','-File','\"%~dp0install.ps1\"'"

if errorlevel 1 (
    echo.
    echo Failed to launch installer. Run manually:
    echo   powershell -ExecutionPolicy Bypass -File install.ps1
    pause
)
