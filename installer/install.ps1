# Требует запуска от имени администратора.
# Устанавливает Skadi Admin: .NET 8 Desktop Runtime (если нет), файлы в
# Program Files, автозагрузку через Планировщик задач для всех пользователей.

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

# --- 1. .NET 8 Desktop Runtime ---
function Test-DotNetDesktop8 {
    $dotnet = "$env:ProgramFiles\dotnet\dotnet.exe"
    if (Test-Path $dotnet) {
        $runtimes = & $dotnet --list-runtimes 2>$null
        return ($runtimes | Select-String "Microsoft.WindowsDesktop.App 8\.") -ne $null
    }
    return $false
}

if (Test-DotNetDesktop8) {
    Write-Host "[1/4] .NET 8 Desktop Runtime уже установлен." -ForegroundColor Green
} else {
    Write-Host "[1/4] Устанавливаю .NET 8 Desktop Runtime..." -ForegroundColor Yellow
    $installer = "$env:TEMP\dotnet-install.ps1"
    Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installer
    & powershell -ExecutionPolicy Bypass -File $installer -Channel 8.0 -Runtime windowsdesktop -InstallDir "$env:ProgramFiles\dotnet"
    if (-not (Test-DotNetDesktop8)) {
        Write-Host "Не удалось установить .NET 8. Установите вручную: https://dot.net" -ForegroundColor Red
        pause
        exit 1
    }
}

# --- 2. Копирование файлов ---
Write-Host "[2/4] Копирую файлы в $InstallDir..." -ForegroundColor Yellow
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path "$SourceDir\app\*" -Destination $InstallDir -Recurse -Force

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
