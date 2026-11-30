using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Threading;

namespace SkadiAdmin;

/// <summary>
/// Раз в минуту проверяет беспроводные адаптеры: если Wi-Fi включён при
/// активном правиле — показывает предупреждение и отключает адаптер.
/// При снятии правила включённые нами адаптеры включает обратно.
/// </summary>
public static class WifiMonitor
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static DispatcherTimer? _timer;

    /// <summary>Адаптеры, которые выключили именно мы — их и включаем обратно.</summary>
    private static readonly HashSet<string> DisabledByUs = new();

    public static void Start()
    {
        _timer = new DispatcherTimer { Interval = Interval };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    public static void Check()
    {
        var cfg = ConfigService.Config;
        var wifiRule = cfg.Rules.FirstOrDefault(r => r.Type == RuleType.Wifi && r.Enabled);
        bool ruleActive = wifiRule is not null && !ConfigService.RestrictionsDisabled;

        if (!ruleActive)
        {
            RestoreAdapters();
            return;
        }

        var activeWireless = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                        && n.OperationalStatus == OperationalStatus.Up)
            .ToList();

        foreach (var adapter in activeWireless)
        {
            Disable(adapter.Name);
            DisabledByUs.Add(adapter.Name);
            BlockedWindow.Show($"Wi-Fi запрещён правилом «{wifiRule!.Name}» и был отключён.");
        }
    }

    private static void RestoreAdapters()
    {
        if (DisabledByUs.Count == 0)
            return;

        foreach (var name in DisabledByUs)
        {
            Log.Info($"Wi-Fi: включаю обратно адаптер «{name}».");
            SetAdapter(name, enabled: true);
        }
        DisabledByUs.Clear();
    }

    private static void Disable(string interfaceName)
    {
        DisabledByUs.Add(interfaceName);
        SetAdapter(interfaceName, enabled: false);
    }

    private static void SetAdapter(string interfaceName, bool enabled)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = $"interface set interface \"{interfaceName}\" admin={(enabled ? "enable" : "disable")}",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch
        {
            // Нет прав или адаптер недоступен.
        }
    }
}
