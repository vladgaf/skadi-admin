@echo off
chcp 65001 >nul
REM Снимаем блокировку Windows с файлов, скачанных из интернета
powershell -NoProfile -Command "Get-ChildItem '%~dp0' -Recurse | Unblock-File"

REM Запускаем установщик с запросом прав администратора
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoExit','-NoProfile','-ExecutionPolicy','Bypass','-File','\"%~dp0install.ps1\"'"

if errorlevel 1 (
    echo.
    echo Не удалось запустить установщик. Запустите install.ps1 вручную:
    echo   powershell -ExecutionPolicy Bypass -File install.ps1
    pause
)
