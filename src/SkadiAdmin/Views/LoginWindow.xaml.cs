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
                new MainWindow(isMaster: true).Show();
            return;
        }

        if (!_requireMaster && password == cfg.SeniorPassword)
        {
            DialogResult = true;
            Close();
            new MainWindow(isMaster: false).Show();
            return;
        }

        ErrorText.Visibility = Visibility.Visible;
        PasswordBox.Clear();
        PasswordBox.Focus();
    }
}
