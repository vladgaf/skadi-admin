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

        _rules = new ObservableCollection<Rule>(ConfigService.Config.Rules);
        RulesGrid.ItemsSource = _rules;

        // Старший может только выключать/включать все ограничения.
        if (!isMaster)
        {
            RulesGrid.IsEnabled = false;
            RuleButtons.Visibility = Visibility.Collapsed;
            PasswordsBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            MasterPasswordBox.Password = ConfigService.Config.MasterPassword;
            SeniorPasswordBox.Password = ConfigService.Config.SeniorPassword;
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
        ConfigService.Save();
        WallpaperGuard.Apply();
        WifiMonitor.Check();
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
        ConfigService.Save();
        Log.Info("Пароли изменены.");
        System.Windows.MessageBox.Show(this, "Пароли сохранены.",
            "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SyncAndSave()
    {
        ConfigService.Config.Rules = _rules.ToList();
        ConfigService.Save();
        WallpaperGuard.Apply();
        WifiMonitor.Check();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
