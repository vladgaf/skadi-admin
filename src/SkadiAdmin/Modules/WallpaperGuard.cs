using System.Windows.Threading;
using Microsoft.Win32;

namespace SkadiAdmin;

/// <summary>
/// Запрет смены фона рабочего стола через политику
/// HKCU\...\Policies\ActiveDesktop\NoChangingWallPaper.
/// Проверяет и восстанавливает политику раз в минуту.
/// </summary>
public static class WallpaperGuard
{
    private const string PolicyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop";
    private const string ValueName = "NoChangingWallPaper";

    private static DispatcherTimer? _timer;

    public static void Start()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += (_, _) => Apply();
        _timer.Start();
        Apply();
    }

    public static void Apply()
    {
        var cfg = ConfigService.Config;
        bool active = !ConfigService.RestrictionsDisabled
            && cfg.Rules.Any(r => r.Type == RuleType.Wallpaper && r.Enabled);

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PolicyPath);
            if (active)
            {
                key?.SetValue(ValueName, 1, RegistryValueKind.DWord);
            }
            else
            {
                key?.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("WallpaperGuard: не удалось применить политику", ex);
        }
    }
}
