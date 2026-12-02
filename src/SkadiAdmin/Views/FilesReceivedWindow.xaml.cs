using System.Windows;
using System.Windows.Threading;

namespace SkadiAdmin;

/// <summary>
/// Окно «Файлы отправлены»: показывается ученику после получения партии
/// материалов от учителя, закрывается само через 20 секунд.
/// </summary>
public partial class FilesReceivedWindow : Window
{
    private const int ShowSeconds = 20;
    private readonly DispatcherTimer _timer;
    private int _secondsLeft = ShowSeconds;

    public FilesReceivedWindow()
    {
        InitializeComponent();
        UpdateCountdown();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _secondsLeft--;
            if (_secondsLeft <= 0)
            {
                _timer.Stop();
                Close();
            }
            else
            {
                UpdateCountdown();
            }
        };
        _timer.Start();
    }

    private void UpdateCountdown() =>
        CountdownText.Text = $"Окно закроется через {_secondsLeft} сек.";

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        Close();
    }
}
