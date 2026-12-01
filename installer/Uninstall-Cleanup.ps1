# Очистка при удалении Skadi Admin: задача автозапуска и правила брандмауэра.
# Запускается деинсталлятором (Inno Setup) до удаления файлов.
$ErrorActionPreference = "SilentlyContinue"

Get-Process SkadiAdmin -ErrorAction SilentlyContinue | Stop-Process -Force
Unregister-ScheduledTask -TaskName "SkadiAdmin" -Confirm:$false

foreach ($rule in "Skadi_Block_External", "Skadi_Allow_Local", "Skadi_Probe_5123") {
    netsh advfirewall firewall delete rule name="$rule" | Out-Null
}
