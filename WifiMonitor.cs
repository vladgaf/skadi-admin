using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Threading;

namespace SkadiAdmin;

/// <summary>
/// Раз в минуту проверяет беспроводные адаптеры: если Wi-Fi включён при
/// активном правиле — показывает предупреждение и отключает адаптер.
/// </summary>
public static class WifiMonitor
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static DispatcherTimer? _timer;

    public static void Start()
    {
        _timer = new DispatcherTimer { Interval = Interval };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    private static void Check()
    {
        var cfg = ConfigService.Config;
        if (ConfigService.RestrictionsDisabled)
            return;

        var wifiRule = cfg.Rules.FirstOrDefault(r => r.Type == RuleType.Wifi && r.Enabled);
        if (wifiRule is null)
            return;

        var activeWireless = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                        && n.OperationalStatus == OperationalStatus.Up)
            .ToList();

        foreach (var adapter in activeWireless)
        {
            Disable(adapter.Name);
            BlockedWindow.Show($"Wi-Fi запрещён правилом «{wifiRule.Name}» и был отключён.");
        }
    }

    private static void Disable(string interfaceName)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = $"interface set interface \"{interfaceName}\" admin=disable",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch
        {
            // Нет прав или адаптер уже отключён.
        }
    }
}
