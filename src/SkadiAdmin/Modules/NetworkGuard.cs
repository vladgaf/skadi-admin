using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;

namespace SkadiAdmin;

/// <summary>
/// Управляет правилами брандмауэра Windows вместо отключения Wi-Fi:
/// при активном правиле блокирует исходящий трафик наружу, оставляя
/// локальную подсеть кабинета. Правила создаются установщиком
/// (installer/Set-Firewall.ps1), агент только включает/выключает их.
/// </summary>
public static class NetworkGuard
{
    /// <summary>
    /// Правило блокировки IPv6: v4-правила IPv6 не фильтруют, а телефонный
    /// хот-спот его раздаёт — без этого правила весь трафик шёл мимо блокировки.
    /// </summary>
    private const string V6BlockRule = "Skadi_Block_External6";

    /// <summary>Весь маршрутизируемый IPv6: глобальный unicast, NAT64-префиксы, ULA.
    /// Link-local (fe80::/10) не трогаем — за пределы линка он не выводит.</summary>
    private const string V6BlockRemote = "2000::/3,64:ff9b::/96,64:ff9b:1::/48,fc00::/7";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static DispatcherTimer? _timer;

    /// <summary>Текущее применённое состояние правил (null = ещё неизвестно).</summary>
    private static bool? _applied;

    public static void Start()
    {
        _timer = new DispatcherTimer { Interval = Interval };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    /// <summary>Правила должны быть включены?</summary>
    public static bool DesiredActive()
    {
        var cfg = ConfigService.Config;
        bool ruleActive = cfg.Rules.Any(r => r.Type == RuleType.Wifi && r.Enabled);
        return ruleActive
            && !ConfigService.RestrictionsDisabled;
    }

    public static void Check()
    {
        bool desired = DesiredActive();
        if (_applied == desired)
            return;

        bool ok = desired ? Enable() : Disable();
        if (ok)
            _applied = desired;
    }

    public static bool Enable()
    {
        var nr = ConfigService.Config.NetworkRules;
        Log.Info($"NetworkGuard: включаю правила ({nr.BlockRule}, {nr.AllowRule}).");
        if (!SetRulesEnabled(true))
        {
            // Правил нет (установщик их не создал) — пересоздаём сами по текущей сети.
            Log.Info("NetworkGuard: правила не найдены, пересоздаю по текущей сети.");
            if (!RecreateForCurrentNetwork())
                return false;
            if (!SetRulesEnabled(true))
                return false;
        }
        return EnableV6Rule();
    }

    public static bool Disable()
    {
        var nr = ConfigService.Config.NetworkRules;
        Log.Info($"NetworkGuard: выключаю правила ({nr.BlockRule}, {nr.AllowRule}).");
        // v6-правило тоже выключаем; если его нет — netsh просто вернёт ошибку.
        RunNetsh($"advfirewall firewall set rule name=\"{V6BlockRule}\" new enable=no");
        return SetRulesEnabled(false);
    }

    /// <summary>Включает v6-блокировку, при отсутствии правила создаёт его
    /// (установки до 0.2.2 его не имеют).</summary>
    private static bool EnableV6Rule()
    {
        var existing = RunNetshWithOutput(
            $"advfirewall firewall show rule name=\"{V6BlockRule}\"");
        if (existing != null && existing.Contains(V6BlockRule))
            return RunNetsh(
                $"advfirewall firewall set rule name=\"{V6BlockRule}\" new enable=yes");

        Log.Info("NetworkGuard: создаю правило IPv6-блокировки.");
        return RunNetsh(
            $"advfirewall firewall add rule name=\"{V6BlockRule}\" dir=out " +
            $"action=block remoteip=\"{V6BlockRemote}\" enable=yes");
    }

    private static bool SetRulesEnabled(bool enabled)
    {
        var nr = ConfigService.Config.NetworkRules;
        string state = enabled ? "yes" : "no";
        // Идемпотентно: netsh не падает, даже если правило уже в этом состоянии.
        bool okBlock = RunNetsh(
            $"advfirewall firewall set rule name=\"{nr.BlockRule}\" new enable={state}");
        bool okAllow = RunNetsh(
            $"advfirewall firewall set rule name=\"{nr.AllowRule}\" new enable={state}");
        return okBlock && okAllow;
    }

    /// <summary>Правила сейчас включены в брандмауэре (по выводу netsh).</summary>
    public static bool IsEnabled()
    {
        var nr = ConfigService.Config.NetworkRules;
        var output = RunNetshWithOutput(
            $"advfirewall firewall show rule name=\"{nr.BlockRule}\"");
        return output != null
            && (output.Contains("Enabled: Yes", StringComparison.OrdinalIgnoreCase)
                || output.Contains("Enabled: Да", StringComparison.OrdinalIgnoreCase)
                || output.Contains("Включено: Да", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Пересоздать правила по текущей сети и обновить конфиг.</summary>
    public static bool RecreateForCurrentNetwork()
    {
        var cfg = ConfigService.Config;
        var nr = cfg.NetworkRules;

        // Сервер известен агенту — гарантируем, что он останется доступен.
        if (string.IsNullOrWhiteSpace(nr.ServerIp) &&
            Uri.TryCreate(cfg.ServerUrl, UriKind.Absolute, out var serverUri))
            nr.ServerIp = serverUri.Host;

        var subnet = GetCurrentSubnet();
        if (subnet is null)
        {
            Log.Error("NetworkGuard: не удалось определить подсеть, правила не пересозданы.");
            return false;
        }

        // Удаляем старые (нет ошибки, если их нет) и создаём заново.
        RunNetsh($"advfirewall firewall delete rule name=\"{nr.BlockRule}\"");
        RunNetsh($"advfirewall firewall delete rule name=\"{nr.AllowRule}\"");

        // Разрешённый набор: локальная подсеть + IP учительского сервера.
        var allowedRanges = new List<(uint Start, uint End)>();
        if (TryParseCidr(subnet, out var s1, out var e1))
            allowedRanges.Add((s1, e1));
        if (!string.IsNullOrWhiteSpace(nr.ServerIp) &&
            IPAddress.TryParse(nr.ServerIp.Trim(), out var serverIp))
            allowedRanges.Add((IpToUint(serverIp), IpToUint(serverIp)));

        string allowRemote = subnet;
        if (!string.IsNullOrWhiteSpace(nr.ServerIp))
            allowRemote += "," + nr.ServerIp.Trim();

        // В брандмауэре block сильнее allow, поэтому block-правило должно
        // покрывать всё, КРОМЕ разрешённых диапазонов.
        var blockRanges = ComplementRanges(allowedRanges);
        string blockRemote = string.Join(",",
            blockRanges.Select(r => $"{UintToIp(r.Start)}-{UintToIp(r.End)}"));

        bool okAllow = RunNetsh(
            $"advfirewall firewall add rule name=\"{nr.AllowRule}\" dir=out action=allow remoteip=\"{allowRemote}\" enable=yes");
        bool okBlock = RunNetsh(
            $"advfirewall firewall add rule name=\"{nr.BlockRule}\" dir=out action=block remoteip=\"{blockRemote}\" enable=yes");

        if (!okAllow || !okBlock)
        {
            Log.Error("NetworkGuard: ошибка создания правил брандмауэра.");
            return false;
        }

        nr.LocalSubnet = subnet;
        nr.Enabled = true;
        ConfigService.Save();
        _applied = null; // форсируем переоценку состояния

        Log.Info($"NetworkGuard: правила пересозданы, подсеть {subnet}.");
        return true;
    }

    private static uint IpToUint(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    private static string UintToIp(uint v) =>
        $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";

    private static bool TryParseCidr(string cidr, out uint start, out uint end)
    {
        start = end = 0;
        var parts = cidr.Split('/');
        if (parts.Length != 2 ||
            !IPAddress.TryParse(parts[0], out var network) ||
            !int.TryParse(parts[1], out int prefix) ||
            prefix is < 0 or > 32)
            return false;

        uint net = IpToUint(network);
        uint mask = prefix == 0 ? 0 : 0xFFFFFFFFu << (32 - prefix);
        start = net & mask;
        end = start | ~mask;
        return true;
    }

    /// <summary>Диапазоны 0.0.0.0–255.255.255.255 за вычетом разрешённых.</summary>
    private static List<(uint Start, uint End)> ComplementRanges(List<(uint Start, uint End)> allowed)
    {
        var sorted = allowed.OrderBy(r => r.Start).ToList();
        var result = new List<(uint, uint)>();
        uint cursor = 0;

        foreach (var (s, e) in sorted)
        {
            if (s > cursor)
                result.Add((cursor, s - 1));
            if (e == uint.MaxValue)
                return result;
            cursor = Math.Max(cursor, e + 1);
        }

        result.Add((cursor, uint.MaxValue));
        return result;
    }

    /// <summary>Определяет подсеть активного интерфейса, напр. "192.168.1.0/24".</summary>
    public static string? GetCurrentSubnet()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
                        addr.IPv4Mask is null)
                        continue;

                    var ip = addr.Address.GetAddressBytes();
                    var mask = addr.IPv4Mask.GetAddressBytes();
                    var network = new byte[4];
                    int prefix = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        network[i] = (byte)(ip[i] & mask[i]);
                        prefix += CountBits(mask[i]);
                    }

                    if (prefix is > 0 and <= 32)
                        return $"{new IPAddress(network)}/{prefix}";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("NetworkGuard: ошибка определения подсети", ex);
        }
        return null;
    }

    private static int CountBits(byte b)
    {
        int count = 0;
        while (b != 0) { count += b & 1; b >>= 1; }
        return count;
    }

    private static bool RunNetsh(string arguments)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p!.WaitForExit(10000);
            if (p.ExitCode != 0)
                Log.Error($"NetworkGuard: netsh {arguments} → код {p.ExitCode}");
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Log.Error($"NetworkGuard: netsh {arguments}", ex);
            return false;
        }
    }

    private static string? RunNetshWithOutput(string arguments)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            var output = p!.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return output;
        }
        catch (Exception ex)
        {
            Log.Error($"NetworkGuard: netsh {arguments}", ex);
            return null;
        }
    }
}
