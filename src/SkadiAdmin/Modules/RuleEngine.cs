using System.Collections.Concurrent;
using System.Diagnostics;
using System.Management;

namespace SkadiAdmin;

/// <summary>
/// Следит за запуском процессов через WMI-события и убивает запрещённые.
/// Убивает всё дерево процесса, а также потомков, запущенных позже
/// (лаунчеры вроде TLauncher успевают отпочковать javaw до своей гибели).
/// </summary>
public static class RuleEngine
{
    /// <summary>Сколько помним заблокированный pid для поиска его потомков.</summary>
    private static readonly TimeSpan BlockedPidTtl = TimeSpan.FromMinutes(15);

    private record BlockedPid(string ProcessName, string RuleName, DateTime ExpiresAt);

    /// <summary>Недавно убитые по правилам процессы — их потомки тоже подлежат убийству.</summary>
    private static readonly ConcurrentDictionary<int, BlockedPid> _blockedPids = new();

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

        var rule = FindMatchingRule(processName);
        if (rule != null)
        {
            Block(pid, processName, rule.Name);
            return;
        }

        // Потомок недавно заблокированного процесса (игра, запущенная лаунчером).
        if (!_blockedPids.IsEmpty && FindBlockedAncestor(pid) is { } blocked)
        {
            Block(pid, processName, blocked.RuleName);
        }
    }

    private static Rule? FindMatchingRule(string processName)
    {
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
                return rule;
        }
        return null;
    }

    /// <summary>Идёт вверх по цепочке родителей; если встречен недавно
    /// заблокированный pid — возвращает его запись.</summary>
    private static BlockedPid? FindBlockedAncestor(int pid)
    {
        PurgeExpired();

        // Снимок дерева процессов: pid → (parentPid, имя).
        var tree = new Dictionary<int, (int Parent, string Name)>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, ParentProcessId, Name FROM Win32_Process");
            foreach (var mo in searcher.Get())
            {
                var id = Convert.ToInt32(mo["ProcessId"]);
                tree[id] = (Convert.ToInt32(mo["ParentProcessId"]),
                    mo["Name"]?.ToString() ?? "");
            }
        }
        catch (Exception ex)
        {
            Log.Error("RuleEngine: не удалось получить дерево процессов", ex);
            return null;
        }

        if (!tree.TryGetValue(pid, out var node))
            return null;

        // Не больше 32 шагов вверх — защита от циклов в данных WMI.
        for (var depth = 0; depth < 32; depth++)
        {
            var parentPid = node.Parent;
            if (parentPid == 0)
                return null;

            if (_blockedPids.TryGetValue(parentPid, out var blocked))
            {
                // Живого предка сверяем по имени (защита от переиспользования pid);
                // мёртвого в снимке нет — верим кэшу.
                if (!tree.TryGetValue(parentPid, out var parentNode) ||
                    string.Equals(parentNode.Name, blocked.ProcessName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return blocked;
                }
            }

            if (!tree.TryGetValue(parentPid, out node))
                return null; // родитель уже завершился
        }
        return null;
    }

    private static void Block(int pid, string processName, string ruleName)
    {
        _blockedPids[pid] = new BlockedPid(
            processName, ruleName, DateTime.UtcNow + BlockedPidTtl);
        KillTree(pid);
        ReportQueue.Enqueue("blocked", new { process = processName, rule = ruleName });
        BlockedWindow.Show($"Запуск «{processName}» запрещён правилом «{ruleName}».");
    }

    private static void PurgeExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _blockedPids)
        {
            if (pair.Value.ExpiresAt < now)
                _blockedPids.TryRemove(pair.Key, out _);
        }
    }

    private static bool IsExtensionMatch(string processName, string extension)
    {
        if (extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
            return processName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase);
        return processName.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    }

    private static void KillTree(int pid)
    {
        try
        {
            // entireProcessTree: гасим и уже отпочковавшихся детей (javaw лаунчера).
            Process.GetProcessById(pid).Kill(entireProcessTree: true);
        }
        catch
        {
            // Процесс уже завершился или нет доступа.
        }
    }
}
