using System.Windows;
using System.Windows.Controls;

namespace SkadiAdmin;

public partial class AddRuleWindow : Window
{
    public Rule? CreatedRule { get; private set; }

    public AddRuleWindow()
    {
        InitializeComponent();
        UpdateTargetVisibility();
    }

    private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateTargetVisibility();

    private void UpdateTargetVisibility()
    {
        if (TargetPanel is null)
            return;

        // У Wi-Fi и Проводника цели нет — поле не показываем.
        var type = SelectedType();
        TargetPanel.Visibility = type is RuleType.ExeName or RuleType.Extension
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private RuleType SelectedType()
    {
        var tag = (TypeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return Enum.TryParse(tag, out RuleType type) ? type : RuleType.ExeName;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var type = SelectedType();
        var name = NameBox.Text.Trim();
        var target = TargetBox.Text.Trim();

        if (string.IsNullOrEmpty(name))
        {
            System.Windows.MessageBox.Show(this, "Введите название правила.",
                "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (type is RuleType.ExeName or RuleType.Extension && string.IsNullOrEmpty(target))
        {
            System.Windows.MessageBox.Show(this, "Укажите цель правила.",
                "Skadi Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        CreatedRule = new Rule
        {
            Name = name,
            Type = type,
            Target = target,
            Enabled = true
        };
        DialogResult = true;
    }
}
