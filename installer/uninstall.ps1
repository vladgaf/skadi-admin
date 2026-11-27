# Удаление Skadi Admin. Запускать от имени администратора.
$ErrorActionPreference = "Stop"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Запустите скрипт от имени администратора." -ForegroundColor Red
    pause
    exit 1
}

$InstallDir = "$env:ProgramFiles\SkadiAdmin"

Get-Process SkadiAdmin -ErrorAction SilentlyContinue | Stop-Process -Force
Unregister-ScheduledTask -TaskName "SkadiAdmin" -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Skadi Admin удалён. Конфиг в $env:ProgramData\SkadiAdmin оставлен (удалите вручную при необходимости)." -ForegroundColor Green
pause
