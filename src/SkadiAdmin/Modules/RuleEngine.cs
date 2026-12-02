using System.Diagnostics;
using System.Management;

namespace SkadiAdmin;

/// <summary>
/// Следит за запуском процессов через WMI-события и убивает запрещённые.
/// </summary>
public static class RuleEngine
{
    private static ManagementEventWatcher? _watcher;

    public static void Start()
    {
        var query = new WqlEventQuery
        {
            EventClassName = "Win32_ProcessStartTrace"
        };
        _watcher = new ManagementEventWatcher(query);
        _watcher.EventArrived += OnProcessStarted;
        _watcher.Start();
    }

    public static void Stop() => _watcher?.Stop();

    private static void OnProcessStarted(object sender, EventArrivedEventArgs e)
    {
        if (ConfigService.RestrictionsDisabled)
            return;

        var processName = e.NewEvent.Properties["ProcessName"].Value?.ToString();
        Log.Info($"Запущен процесс: {processName}");
        if (string.IsNullOrEmpty(processName))
            return;

        var pid = Convert.ToInt32(e.NewEvent.Properties["ProcessId"].Value);

        foreach (var rule in ConfigService.Config.Rules.Where(r => r.Enabled))
        {
            bool match = rule.Type switch
            {
                // Несколько имён через ";" — одно правило на всю игру
                RuleType.ExeName => rule.Target
                    .Split(';', StringSplitOptions.RemoveEmptyEntries |
                                StringSplitOptions.TrimEntries)
                    .Any(name => string.Equals(processName, name,
                        StringComparison.OrdinalIgnoreCase)),
                // .msi запускается через msiexec.exe — блокируем сам msiexec
                RuleType.Extension => IsExtensionMatch(processName, rule.Target),
                // Панель управления — control.exe, цели нет
                RuleType.ControlPanel => processName.Equals("control.exe",
                    StringComparison.OrdinalIgnoreCase),
                _ => false
            };

            if (match)
            {
                KillProcess(pid);
                ReportQueue.Enqueue("blocked", new { process = processName, rule = rule.Name });
                BlockedWindow.Show($"Запуск «{processName}» запрещён правилом «{rule.Name}».");
                break;
            }
        }
    }

    private static bool IsExtensionMatch(string processName, string extension)
    {
        if (extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
            return processName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase);
        return processName.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    }

    private static void KillProcess(int pid)
    {
        try
        {
            Process.GetProcessById(pid).Kill();
        }
        catch
        {
            // Процесс уже завершился или нет доступа.
        }
    }
}
