using System.Collections.ObjectModel;
using System.Windows;

namespace SkadiAdmin;

public partial class MainWindow : Window
{
    private readonly bool _isMaster;
    private readonly ObservableCollection<Rule> _rules;

    public MainWindow(bool isMaster)
    {
        InitializeComponent();
        _isMaster = isMaster;

        RoleText.Text = isMaster ? "Режим учителя" : "Режим старшего ученика";
        VersionText.Text = $"v{AgentClient.AgentVersion}";

        // Вписываемся в экран: на 1366x768 окно 800px не помещается целиком.
        var workArea = SystemParameters.WorkArea;
        if (Height > workArea.Height - 20)
            Height = Math.Max(MinHeight, workArea.Height - 20);
        if (Width > workArea.Width - 20)
            Width = Math.Max(MinWidth, workArea.Width - 20);

        _rules = new ObservableCollection<Rule>(ConfigService.Config.Rules);
        RulesGrid.ItemsSource = _rules;

        // Серверный конфиг может прийти, когда окно уже открыто.
        AgentClient.ConfigApplied += () => Dispatcher.Invoke(() =>
        {
            _rules.Clear();
            foreach (var rule in ConfigService.Config.Rules)
                _rules.Add(rule);
        });

        // Старший может только выключать/включать все ограничения.
        if (!isMaster)
        {
            RulesGrid.IsEnabled = false;
            RuleButtons.Visibility = Visibility.Collapsed;
            PasswordsBox.Visibility = Visibility.Collapsed;
            FirewallBox.Visibility = Visibility.Collapsed;
            ServerBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            MasterPasswordBox.Password = ConfigService.Config.MasterPassword;
            SeniorPasswordBox.Password = ConfigService.Config.SeniorPassword;
            ServerUrlBox.Text = ConfigService.Config.ServerUrl;
            SecretBox.Text = ConfigService.Config.DiscoverySecret;
            DisplayNameBox.Text = ConfigService.Config.DisplayName;
            UpdateFirewallStatus();
            UpdateServerStatus();
        }

        UpdateToggleButton();
    }

    private void UpdateToggleButton()
    {
        bool disabled = ConfigService.Config.AllRestrictionsDisabled;
        ToggleAllButton.Content = disabled
            ? "Все ограничения ВЫКЛЮЧЕНЫ — нажми, чтобы включить"
            : "Все ограничения включены — нажми, чтобы выключить";
        ToggleAllButton.Background = disabled
            ? (System.Windows.Media.Brush)FindResource("Danger")
            : (System.Windows.Media.Brush)FindResource("Success");
        ToggleAllButton.BorderBrush = ToggleAllButton.Background;
        ToggleAllButton.Foreground = System.Windows.Media.Brushes.White;
    }

    private void ToggleAll_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Config.AllRestrictionsDisabled =
            !ConfigService.Config.AllRestrictionsDisabled;
        ConfigService.BumpVersion();
        ConfigService.Save();
        WallpaperGuard.Apply();
        NetworkGuard.Check();
        Log.Info($"Все ограничения: {(ConfigService.Config.AllRestrictionsDisabled ? "ВЫКЛ" : "ВКЛ")}");
        UpdateToggleButton();
    }

    private void RulesGrid_CellEditEnding(object? sender,
        System.Windows.Controls.DataGridCellEditEndingEventArgs e)
    {
        // Изменения чекбоксов попадают в объекты правил — сохраняем.
        SyncAndSave();
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddRuleWindow { Owner = this };
        if (dialog.ShowDialog() == true && dialog.CreatedRule is { } rule)
        {
            _rules.Add(rule);
            Log.Info($"Добавлено правило: {rule.Name} ({rule.Type}: {rule.Target})");
            SyncAndSave();
        }
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (RulesGrid.SelectedItem is not Rule rule)
            return;

        _rules.Remove(rule);
        Log.Info($"Удалено правило: {rule.Name}");
        SyncAndSave();
    }

    /// <summary>Переключает видимость пароля (иконка глаза).</summary>
    private void Eye_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string tag })
            return;

        var (box, text) = tag == "Master"
            ? (MasterPasswordBox, MasterPasswordText)
            : (SeniorPasswordBox, SeniorPasswordText);

        if (box.Visibility == Visibility.Visible)
        {
            text.Text = box.Password;
            box.Visibility = Visibility.Collapsed;
            text.Visibility = Visibility.Visible;
        }
        else
        {
            box.Password = text.Text;
            text.Visibility = Visibility.Collapsed;
            box.Visibility = Visibility.Visible;
        }
    }

    private string GetPassword(System.Windows.Controls.PasswordBox box,
        System.Windows.Controls.TextBox text) =>
        box.Visibility == Visibility.Visible ? box.Password.Trim() : text.Text.Trim();

    private void SavePasswords_Click(object sender, RoutedEventArgs e)
    {
        var master = GetPassword(MasterPasswordBox, MasterPasswordText);
        var senior = GetPassword(SeniorPasswordBox, SeniorPasswordText);

        if (string.IsNullOrWhiteSpace(master) || string.IsNullOrWhiteSpace(senior))
        {
            System.Windows.MessageBox.Show(this, "Пароли не могут быть пустыми.",
                "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ConfigService.Config.MasterPassword = master;
        ConfigService.Config.SeniorPassword = senior;
        ConfigService.BumpVersion();
        ConfigService.Save();
        Log.Info("Пароли изменены.");
        System.Windows.MessageBox.Show(this, "Пароли сохранены.",
            "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void UpdateFirewallStatus()
    {
        var nr = ConfigService.Config.NetworkRules;
        if (!nr.Enabled)
        {
            FirewallStatus.Text = "Правила брандмауэра не созданы";
            FirewallSubnet.Text = "Создайте их кнопкой справа или установщиком.";
            return;
        }

        bool active = NetworkGuard.IsEnabled();
        FirewallStatus.Text = active
            ? "Интернет ограничен (правила включены)"
            : "Интернет разрешён (правила выключены)";
        FirewallSubnet.Text = string.IsNullOrEmpty(nr.LocalSubnet)
            ? "Подсеть не определена"
            : $"Локальная подсеть: {nr.LocalSubnet}" +
              (string.IsNullOrWhiteSpace(nr.ServerIp) ? "" : $", сервер: {nr.ServerIp}");
    }

    private void RecreateFirewall_Click(object sender, RoutedEventArgs e)
    {
        if (NetworkGuard.RecreateForCurrentNetwork())
        {
            System.Windows.MessageBox.Show(this, "Правила брандмауэра пересозданы.",
                "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            System.Windows.MessageBox.Show(this,
                "Не удалось пересоздать правила. Подробности в skadi.log.",
                "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        UpdateFirewallStatus();
    }

    private void UpdateServerStatus()
    {
        var cfg = ConfigService.Config;
        ServerStatus.Text = string.IsNullOrWhiteSpace(cfg.ServerUrl)
            ? "Локальный режим (сервер не задан)."
            : $"Источник правил: {cfg.Source}, профиль v{cfg.ProfileVersion}" +
              (cfg.UnlockUntil.HasValue && cfg.UnlockUntil > DateTime.UtcNow
                  ? $", разблокирована до {cfg.UnlockUntil.Value.ToLocalTime():HH:mm}"
                  : "");
    }

    private void SaveServer_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Config.ServerUrl = ServerUrlBox.Text.Trim();
        ConfigService.Config.DiscoverySecret = SecretBox.Text.Trim();
        var displayName = DisplayNameBox.Text.Trim();
        ConfigService.Config.DisplayName =
            string.IsNullOrWhiteSpace(displayName) ? AgentClient.MachineId : displayName;
        ConfigService.BumpVersion();
        ConfigService.Save();
        Log.Info($"Сервер обновлён: {ConfigService.Config.ServerUrl}");
        System.Windows.MessageBox.Show(this,
            "Настройки сервера сохранены. Перезапустите агент для подключения.",
            "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Information);
        UpdateServerStatus();
    }

    private void SyncAndSave()
    {
        ConfigService.Config.Rules = _rules.ToList();
        ConfigService.BumpVersion();
        ConfigService.Save();
        WallpaperGuard.Apply();
        NetworkGuard.Check();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
