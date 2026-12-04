using System.Runtime.InteropServices;
using System.Text;

namespace SkadiAdmin;

/// <summary>
/// Глушит горячие клавиши удаления/перемещения, когда активное окно —
/// Проводник, рабочий стол или корзина. Правило ExplorerFileOps блокирует
/// Delete / Shift+Delete / Ctrl+X в Проводнике и на рабочем столе, правило
/// PermanentDelete — только Shift+Delete (полное удаление), а в окне корзины
/// любой Delete (в корзине он тоже удаляет безвозвратно).
/// </summary>
public static class ExplorerGuard
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int VK_DELETE = 0x2E;
    private const int VK_X = 0x58;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;

    private enum FocusKind { Other, Explorer, Desktop, RecycleBin }

    private static IntPtr _hookId = IntPtr.Zero;
    private static LowLevelKeyboardProc? _proc; // держим ссылку, чтобы GC не собрал

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    public static void Start()
    {
        _proc = HookCallback;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        using var module = process.MainModule!;
        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc,
            GetModuleHandle(module.ModuleName), 0);
        Log.Info(_hookId == IntPtr.Zero
            ? "ExplorerGuard: не удалось установить хук клавиатуры."
            : "ExplorerGuard запущен.");
    }

    public static void Stop()
    {
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN &&
            !ConfigService.RestrictionsDisabled)
        {
            int vkCode = Marshal.ReadInt32(lParam);
            bool isDelete = vkCode == VK_DELETE;
            bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
            bool isCtrlX = vkCode == VK_X &&
                (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

            if (isDelete || isCtrlX)
            {
                var focus = ClassifyForeground();
                string? message = focus switch
                {
                    // В корзине любой Delete — безвозвратный.
                    FocusKind.RecycleBin when isDelete && IsRuleActive(RuleType.PermanentDelete)
                        => "Удаление файлов из корзины запрещено.",
                    // Полное удаление (Shift+Delete) на рабочем столе и в Проводнике.
                    FocusKind.Desktop or FocusKind.Explorer
                        when isDelete && shift && IsRuleActive(RuleType.PermanentDelete)
                        => "Полное удаление файлов (Shift+Delete) запрещено.",
                    // Жёсткий запрет действий с файлами.
                    FocusKind.Desktop or FocusKind.Explorer
                        when (isDelete || isCtrlX) && IsRuleActive(RuleType.ExplorerFileOps)
                        => "Удаление и перемещение файлов запрещено.",
                    _ => null
                };

                if (message != null)
                {
                    Log.Info($"Заблокировано действие ({focus}): " +
                             $"{(isDelete ? (shift ? "Shift+Delete" : "Delete") : "Ctrl+X")}");
                    ReportQueue.Enqueue("blocked", new
                    {
                        process = "explorer.exe",
                        rule = isDelete && shift ? "PermanentDelete" : message
                    });
                    BlockedWindow.Show(message);
                    return (IntPtr)1; // глушим нажатие
                }
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static bool IsRuleActive(RuleType type) =>
        ConfigService.Config.Rules.Any(r => r.Type == type && r.Enabled);

    /// <summary>Определяет, что за окно сейчас в фокусе.</summary>
    private static FocusKind ClassifyForeground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return FocusKind.Other;

        var buffer = new char[256];
        GetClassName(hwnd, buffer, buffer.Length);
        var className = new string(buffer).TrimEnd('\0');

        if (className is "CabinetWClass" or "ExploreWClass")
        {
            // Окно корзины — по заголовку (локализованному).
            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, title.Capacity);
            var text = title.ToString();
            if (text.Contains("Корзина", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Recycle Bin", StringComparison.OrdinalIgnoreCase))
                return FocusKind.RecycleBin;
            return FocusKind.Explorer;
        }

        // Рабочий стол: Progman (Win10) или WorkerW (Win11).
        if (className is "Progman" or "WorkerW")
            return FocusKind.Desktop;

        return FocusKind.Other;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook,
        LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode,
        IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
