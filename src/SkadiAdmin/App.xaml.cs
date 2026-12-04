using System.Drawing;
using System.Windows;
using System.Windows.Forms;

namespace SkadiAdmin;

public partial class App : System.Windows.Application
{
    private const string MutexName = "SkadiAdmin_SingleInstance";
    private Mutex? _mutex;
    private NotifyIcon? _trayIcon;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Необработанное исключение", args.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Исключение в UI-потоке", args.Exception);
            args.Handled = true;
        };

        Log.Info("=== Запуск Skadi Admin ===");

        _mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            Log.Info("Второй экземпляр — завершение.");
            System.Windows.MessageBox.Show("Skadi Admin уже запущен.", "Skadi Admin",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            ConfigService.Load();
            Log.Info($"Конфиг загружен, правил: {ConfigService.Config.Rules.Count}");
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка загрузки конфига", ex);
        }

        CreateTrayIcon();
        Log.Info("Иконка в трее создана.");

        try
        {
            RuleEngine.Start();
            Log.Info("RuleEngine запущен.");
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка запуска RuleEngine", ex);
        }

        try
        {
            NetworkGuard.Start();
            Log.Info("NetworkGuard запущен.");
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка запуска NetworkGuard", ex);
        }

        try
        {
            ExplorerGuard.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка запуска ExplorerGuard", ex);
        }

        try
        {
            RecycleVault.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка запуска RecycleVault", ex);
        }

        try
        {
            WallpaperGuard.Start();
            Log.Info("WallpaperGuard запущен.");
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка запуска WallpaperGuard", ex);
        }

        UsbKeyMonitor.Start();
        Log.Info("UsbKeyMonitor запущен.");

        try
        {
            AgentClient.Start();
            DiscoveryListener.Start();
            ProbeListener.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка запуска сетевых модулей", ex);
        }
    }

    private void CreateTrayIcon()
    {
        _trayIcon = new NotifyIcon
        {
            Icon = LoadLogoIcon(),
            Text = "Skadi Admin",
            Visible = true
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => ShowLogin());
        menu.Items.Add("Выход", null, (_, _) => RequestExit());
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ShowLogin();
    }

    /// <summary>Загружает логотип из встроенного ресурса для трея и окон.</summary>
    public static Icon LoadLogoIcon()
    {
        var uri = new Uri("pack://application:,,,/Resources/icon.png");
        var streamInfo = System.Windows.Application.GetResourceStream(uri);
        using var bitmap = new Bitmap(streamInfo!.Stream);
        return Icon.FromHandle(bitmap.GetHicon());
    }

    public static System.Windows.Media.Imaging.BitmapImage LoadLogoImage()
    {
        var uri = new Uri("pack://application:,,,/Resources/icon.png");
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.UriSource = uri;
        image.EndInit();
        return image;
    }

    private void ShowLogin()
    {
        if (System.Windows.Application.Current.Windows.OfType<LoginWindow>().Any())
            return;

        var login = new LoginWindow();
        login.ShowDialog();
    }

    private void RequestExit()
    {
        // Выход только по мастер-паролю — иначе ребёнок закроет программу из трея.
        var login = new LoginWindow(requireMaster: true);
        if (login.ShowDialog() == true)
            Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        RuleEngine.Stop();
        ExplorerGuard.Stop();
        RecycleVault.Stop();
        DiscoveryListener.Stop();
        ProbeListener.Stop();
        _trayIcon?.Dispose();
        _mutex?.ReleaseMutex();
        base.OnExit(e);
    }
}
