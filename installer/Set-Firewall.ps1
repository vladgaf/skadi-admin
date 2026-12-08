# Создаёт правила брандмауэра Skadi_Block_External / Skadi_Allow_Local
# (в выключенном состоянии) и записывает секцию NetworkRules в config.json.
# Запуск от администратора. Идемпотентно: повторный запуск не плодит дубликаты.
# При ошибке определения подсети ничего не создаёт и не роняет установку.

$ErrorActionPreference = "Continue"

$DataDir   = "$env:ProgramData\SkadiAdmin"
$ConfigPath = Join-Path $DataDir "config.json"
$LogPath   = Join-Path $DataDir "skadi.log"

function Write-Log($msg) {
    New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
    Add-Content -Path $LogPath -Value "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [INFO] [Set-Firewall] $msg" -Encoding UTF8
}

# --- 1. Подсеть активного интерфейса ---
$subnet = $null
$adapter = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.InterfaceAlias -notlike "*Loopback*" -and
                   $_.IPAddress -notlike "169.254.*" -and
                   $_.IPAddress -ne "127.0.0.1" -and
                   $_.PrefixOrigin -ne "WellKnown" } |
    Sort-Object -Property InterfaceMetric |
    Select-Object -First 1

if ($adapter -and $adapter.PrefixLength -gt 0) {
    $ipBytes = ([System.Net.IPAddress]::Parse($adapter.IPAddress)).GetAddressBytes()
    $maskBits = $adapter.PrefixLength
    $maskBytes = 0..3 | ForEach-Object {
        $bits = [Math]::Max(0, [Math]::Min(8, $maskBits - $_ * 8))
        (256 - [Math]::Pow(2, 8 - $bits)) % 256
    }
    $networkBytes = 0..3 | ForEach-Object { $ipBytes[$_] -band $maskBytes[$_] }
    $subnet = ($networkBytes -join ".") + "/$maskBits"
}

if (-not $subnet) {
    Write-Log "Не удалось определить подсеть. Правила НЕ созданы."
    Write-Host "Не удалось определить подсеть - правила брандмауэра не созданы." -ForegroundColor Yellow
    exit 0
}

Write-Log "Подсеть текущей сети: $subnet"

# --- 2. Правила брандмауэра (идемпотентно, выключенные) ---
function Ensure-Rule($name, $params) {
    $existing = netsh advfirewall firewall show rule name="$name" 2>$null
    if ($existing -match [regex]::Escape($name)) {
        Write-Log "Правило $name уже существует, пропускаю создание."
    } else {
        Invoke-Expression "netsh advfirewall firewall add rule name=`"$name`" $params" | Out-Null
        Write-Log "Создано правило $name."
    }
    # Гарантируем выключенное состояние - управление ими у агента
    netsh advfirewall firewall set rule name="$name" new enable=no | Out-Null
}

# block сильнее allow в брандмауэре, поэтому block-правило покрывает всё,
# КРОМЕ локальной подсети (вычисляем дополнение диапазона).
function Get-ComplementRanges($cidr) {
    $parts = $cidr -split "/"
    $ip = [System.Net.IPAddress]::Parse($parts[0]).GetAddressBytes()
    [uint32]$net = ([uint32]$ip[0] -shl 24) -bor ([uint32]$ip[1] -shl 16) -bor ([uint32]$ip[2] -shl 8) -bor $ip[3]
    $prefix = [int]$parts[1]
    [uint32]$mask = if ($prefix -eq 0) { 0 } else { [uint32]::MaxValue -shl (32 - $prefix) }
    [uint32]$start = $net -band $mask
    [uint32]$end = $start -bor (-bnot $mask)

    $ranges = @()
    function To-Ip([uint32]$v) { "$($v -shr 24).$(($v -shr 16) -band 255).$(($v -shr 8) -band 255).$($v -band 255)" }
    if ($start -gt 0) { $ranges += "0.0.0.0-$(To-Ip ($start - 1))" }
    if ($end -lt [uint32]::MaxValue) { $ranges += "$(To-Ip ($end + 1))-255.255.255.255" }
    return $ranges -join ","
}

$blockRemote = Get-ComplementRanges $subnet

Ensure-Rule "Skadi_Allow_Local" "dir=out action=allow remoteip=`"$subnet`""
Ensure-Rule "Skadi_Block_External" "dir=out action=block remoteip=`"$blockRemote`""

# Блокировка IPv6: v4-правила его не фильтруют, а телефонный хот-спот IPv6
# раздаёт — без этого правила весь трафик идёт мимо блокировки.
# Link-local (fe80::/10) не трогаем: наружу он не маршрутизируется.
Ensure-Rule "Skadi_Block_External6" "dir=out action=block remoteip=`"2000::/3,64:ff9b::/96,64:ff9b:1::/48,fc00::/7`""

# Входящие на порт обнаружения: учительский клиент стучится probe-запросом.
# Включено сразу (в отличие от правил ограничений), только из подсети кабинета.
$probeRule = "Skadi_Probe_5123"
$existing = netsh advfirewall firewall show rule name="$probeRule" 2>$null
if ($existing -match [regex]::Escape($probeRule)) {
    Write-Log "Правило $probeRule уже существует, пропускаю создание."
} else {
    netsh advfirewall firewall add rule name="$probeRule" dir=in action=allow `
        protocol=TCP localport=5123 remoteip="$subnet" | Out-Null
    Write-Log "Создано правило $probeRule (включено, подсеть $subnet)."
}

# --- 3. Секция NetworkRules в config.json (слиянием, не перезаписью) ---
New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
if (Test-Path $ConfigPath) {
    try { $config = Get-Content $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { $config = [PSCustomObject]@{} }
} else {
    $config = [PSCustomObject]@{}
}

$networkRules = [PSCustomObject]@{
    blockRule   = "Skadi_Block_External"
    allowRule   = "Skadi_Allow_Local"
    localSubnet = $subnet
    serverIp    = $null
    enabled     = $true
}

if ($config.PSObject.Properties.Name -contains "NetworkRules") {
    $config.NetworkRules = $networkRules
} else {
    $config | Add-Member -NotePropertyName "NetworkRules" -NotePropertyValue $networkRules
}

$config | ConvertTo-Json -Depth 10 | Set-Content $ConfigPath -Encoding UTF8
Write-Log "NetworkRules записаны в конфиг (подсеть $subnet)."
Write-Host "Правила брандмауэра созданы (выключены) для подсети $subnet." -ForegroundColor Green
