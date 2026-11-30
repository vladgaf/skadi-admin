using System.Windows;
using System.Windows.Threading;

namespace SkadiAdmin;

/// <summary>
/// Навязчивое окно о запрещённом действии: поверх всех окон, без крестика,
/// закрывается само через несколько секунд.
/// </summary>
public partial class BlockedWindow : Window
{
    private const int ShowSeconds = 6;
    private readonly DispatcherTimer _timer;
    private int _secondsLeft = ShowSeconds;

    private BlockedWindow(string message)
    {
        InitializeComponent();
        DetailsText.Text = message;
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

    /// <summary>Потокобезопасный вызов из обработчиков WMI.</summary>
    public static void Show(string message)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        if (dispatcher.CheckAccess())
            new BlockedWindow(message).Show();
        else
            dispatcher.BeginInvoke(() => new BlockedWindow(message).Show());
    }
}
