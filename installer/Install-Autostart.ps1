# Регистрирует автозапуск Skadi Admin через Планировщик задач:
# старт при входе любого пользователя, с правами администратора.
# Запускается установщиком (Inno Setup) из каталога установки.
$ErrorActionPreference = "Stop"

$InstallDir = $PSScriptRoot
$ExePath    = Join-Path $InstallDir "SkadiAdmin.exe"

$action  = New-ScheduledTaskAction -Execute $ExePath
$trigger = New-ScheduledTaskTrigger -AtLogOn
# Имя группы Users локализовано, поэтому берём её через общеизвестный SID S-1-5-32-545.
$usersGroup = ([System.Security.Principal.SecurityIdentifier]"S-1-5-32-545").Translate([System.Security.Principal.NTAccount]).Value
$principal  = New-ScheduledTaskPrincipal -GroupId $usersGroup -RunLevel Highest
$settings   = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)

Register-ScheduledTask -TaskName "SkadiAdmin" -Action $action -Trigger $trigger `
    -Principal $principal -Settings $settings -Force | Out-Null
