using System.Windows.Threading;

namespace SkadiAdmin;

/// <summary>
/// Следит за флешкой учителя: пока файл-ключ присутствует, ограничения
/// временно выключены; при извлечении прежние запреты включаются обратно.
/// </summary>
public static class UsbKeyMonitor
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);
    private static DispatcherTimer? _timer;
    private static bool _keyWasPresent;

    public static void Start()
    {
        _timer = new DispatcherTimer { Interval = Interval };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        Check();
    }

    private static void Check()
    {
        bool present = UsbKeyAuth.IsKeyPresent();
        if (present == _keyWasPresent)
            return;

        _keyWasPresent = present;
        ConfigService.UsbOverrideActive = present;
        WallpaperGuard.Apply();
        NetworkGuard.Check();

        if (present)
        {
            Log.Info("Флешка учителя подключена, ограничения временно выключены.");
            ReportQueue.Enqueue("emergency_access", new { accessType = "usb", role = "teacher", configVersion = ConfigService.Config.ConfigVersion });
        }
        else
        {
            Log.Info("Флешка учителя извлечена, ограничения включены обратно.");
            ReportQueue.Enqueue("emergency_access_end", new { accessType = "usb", role = "teacher", configVersion = ConfigService.Config.ConfigVersion });
        }
    }
}
