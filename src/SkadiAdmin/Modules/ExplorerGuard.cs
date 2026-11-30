using System.Runtime.InteropServices;

namespace SkadiAdmin;

/// <summary>
/// Глушит Delete / Shift+Delete / Ctrl+X, когда активное окно — Проводник.
/// Работает через низкоуровневый хук клавиатуры, активен только при
/// включённом правиле ExplorerFileOps.
/// </summary>
public static class ExplorerGuard
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int VK_DELETE = 0x2E;
    private const int VK_X = 0x58;

    private static readonly string[] ExplorerClasses = { "CabinetWClass", "ExploreWClass" };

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
        if (nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN && IsRuleActive() && IsExplorerFocused())
        {
            int vkCode = Marshal.ReadInt32(lParam);
            bool isDelete = vkCode == VK_DELETE;
            bool isCtrlX = vkCode == VK_X &&
                (GetAsyncKeyState(0x11) & 0x8000) != 0; // VK_CONTROL

            if (isDelete || isCtrlX)
            {
                Log.Info($"Заблокировано действие в Проводнике: {(isDelete ? "Delete" : "Ctrl+X")}");
                BlockedWindow.Show("Удаление и перемещение файлов запрещено.");
                return (IntPtr)1; // глушим нажатие
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static bool IsRuleActive()
    {
        return !ConfigService.RestrictionsDisabled
            && ConfigService.Config.Rules
                .Any(r => r.Type == RuleType.ExplorerFileOps && r.Enabled);
    }

    private static bool IsExplorerFocused()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return false;

        var buffer = new char[256];
        GetClassName(hwnd, buffer, buffer.Length);
        var className = new string(buffer).TrimEnd('\0');
        return ExplorerClasses.Contains(className);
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

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
