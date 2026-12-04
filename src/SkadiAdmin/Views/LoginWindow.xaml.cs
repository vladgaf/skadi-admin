using System.Windows;
using System.Windows.Input;

namespace SkadiAdmin;

public partial class LoginWindow : Window
{
    private readonly bool _requireMaster;

    public LoginWindow(bool requireMaster = false)
    {
        InitializeComponent();
        _requireMaster = requireMaster;
        VersionText.Text = $"v{AgentClient.AgentVersion}";
        PasswordBox.Focus();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        // При каждом открытии окна проверяем флешку с файлом-ключом учителя.
        if (!UsbKeyAuth.IsKeyPresent())
            return;

        Log.Info("Вход по флешке-ключу учителя.");
        if (!_requireMaster)
        {
            new MainWindow(isMaster: true).Show();
            Close();
        }
        else
        {
            DialogResult = true;
        }
    }

    private void PasswordBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            TryLogin();
    }

    private void Login_Click(object sender, RoutedEventArgs e) => TryLogin();

    private void TryLogin()
    {
        var cfg = ConfigService.Config;
        var password = PasswordBox.Password;

        if (password == cfg.MasterPassword)
        {
            DialogResult = true;
            Close();
            if (!_requireMaster)
            {
                Log.Info("Вход по мастер-паролю (учитель).");
                ReportQueue.Enqueue("emergency_access", new { accessType = "password", role = "teacher", configVersion = ConfigService.Config.ConfigVersion });
                var window = new MainWindow(isMaster: true);
                window.Closed += (_, _) =>
                    ReportQueue.Enqueue("emergency_access_end", new { accessType = "password", role = "teacher", configVersion = ConfigService.Config.ConfigVersion });
                window.Show();
            }
            return;
        }

        if (!_requireMaster && password == cfg.SeniorPassword)
        {
            DialogResult = true;
            Close();
            Log.Info("Вход по паролю старшего.");
            ReportQueue.Enqueue("emergency_access", new { accessType = "password", role = "senior", configVersion = ConfigService.Config.ConfigVersion });
            var seniorWindow = new MainWindow(isMaster: false);
            seniorWindow.Closed += (_, _) =>
                ReportQueue.Enqueue("emergency_access_end", new { accessType = "password", role = "senior", configVersion = ConfigService.Config.ConfigVersion });
            seniorWindow.Show();
            return;
        }

        ErrorText.Visibility = Visibility.Visible;
        PasswordBox.Clear();
        PasswordBox.Focus();
    }
}
