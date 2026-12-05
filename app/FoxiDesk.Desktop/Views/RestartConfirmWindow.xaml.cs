using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views.Controls;

namespace FoxiDesk.Desktop.Views;

/// <summary>S5-3: uzaktan yeniden başlatma onayı (host kullanıcısı). Varsayılan ve × = Hayır.</summary>
public partial class RestartConfirmWindow : Window
{
    private readonly DispatcherTimer _timer;
    private bool _closingByDecision;

    /// <param name="live">false: ekran görüntüsü modu (zaman ilerlemez).</param>
    public RestartConfirmWindow(RestartConfirmViewModel vm, bool live = true)
    {
        InitializeComponent();
        DataContext = vm;
        Title = $"{UiText.Product} – Yeniden başlatma isteği";
        Caption.Text = $"{UiText.Product} — Yeniden başlatma isteği";
        WindowSetup.Apply(this, captionHeight: 44, resizable: false);
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => vm.Tick(DateTime.UtcNow);
        vm.Decided += _ =>
        {
            _timer.Stop();
            if (!live || _closingByDecision) return;
            _closingByDecision = true;
            Dispatcher.BeginInvoke(Close);
        };
        Loaded += (_, _) =>
        {
            if (!live) return;
            vm.Tick(DateTime.UtcNow);
            _timer.Start();
            Activate();
            Keyboard.Focus(RejectButton);
        };
    }

    public RestartConfirmViewModel ViewModel => (RestartConfirmViewModel)DataContext;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closingByDecision)
        {
            _closingByDecision = true;
            ViewModel.RejectIfUndecided(); // × = Hayır
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }
}
