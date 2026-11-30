# Требует запуска от имени администратора.
# Устанавливает Skadi Admin: файлы в Program Files (self-contained,
# .NET не нужен), автозагрузку через Планировщик задач для всех пользователей.

$ErrorActionPreference = "Stop"
Start-Transcript -Path "$env:TEMP\skadi-install.log" -Force | Out-Null

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Запустите скрипт от имени администратора." -ForegroundColor Red
    pause
    exit 1
}

$InstallDir = "$env:ProgramFiles\SkadiAdmin"
$SourceDir  = Split-Path -Parent $MyInvocation.MyCommand.Path
$TaskName   = "SkadiAdmin"

# --- 1. Копирование файлов ---
Write-Host "[1/4] Копирую файлы в $InstallDir..." -ForegroundColor Yellow
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path "$SourceDir\app\*" -Destination $InstallDir -Recurse -Force

# --- 2. Правила брандмауэра (выключенные, управляет агент) ---
Write-Host "[2/4] Создаю правила брандмауэра..." -ForegroundColor Yellow
try {
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$SourceDir\Set-Firewall.ps1"
} catch {
    Write-Host "Не удалось создать правила брандмауэра - можно позже из панели учителя." -ForegroundColor Yellow
}

# --- 3. Автозагрузка через Планировщик (от всех пользователей, с правами админа) ---
Write-Host "[3/4] Добавляю в автозагрузку..." -ForegroundColor Yellow
$action = New-ScheduledTaskAction -Execute "$InstallDir\SkadiAdmin.exe"
$trigger = New-ScheduledTaskTrigger -AtLogOn
# Имя группы Users локализовано (на русской Windows - "Пользователи"),
# поэтому берём его через общеизвестный SID S-1-5-32-545
$usersGroup = ([System.Security.Principal.SecurityIdentifier]"S-1-5-32-545").Translate([System.Security.Principal.NTAccount]).Value
$principal = New-ScheduledTaskPrincipal -GroupId $usersGroup -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null

# --- 4. Первый запуск ---
Write-Host "[4/4] Запускаю Skadi Admin..." -ForegroundColor Yellow
Start-Process "$InstallDir\SkadiAdmin.exe"

Write-Host ""
Write-Host "Готово! Skadi Admin установлен и работает в трее." -ForegroundColor Green
Write-Host "Конфиг и лог: $env:ProgramData\SkadiAdmin"
Write-Host "Пароли по умолчанию: admin / senior - смените их при первом входе!"
Stop-Transcript | Out-Null
pause

