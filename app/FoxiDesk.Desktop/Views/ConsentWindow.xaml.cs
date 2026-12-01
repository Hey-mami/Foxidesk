using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views.Controls;

namespace FoxiDesk.Desktop.Views;

/// <summary>
/// Onay paneli penceresi (§5.3). Güvenlik davranışı WinForms ConsentForm ile birebir:
/// Reddet varsayılan + odak (IsDefault/IsCancel YALNIZCA Reddet'te), × = ret, Kabul et 1,5 sn pasif, 30 sn sonra ret.
/// </summary>
public partial class ConsentWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly bool _live;
    private bool _closingByDecision;

    /// <param name="live">false: ekran görüntüsü modu (zaman ilerlemez).</param>
    public ConsentWindow(ConsentViewModel vm, bool live = true)
    {
        InitializeComponent();
        DataContext = vm;
        _live = live;
        Title = $"{UiText.Product} – Bağlantı isteği";
        Caption.Text = $"{UiText.Product} — Bağlantı isteği";
        LogoLetter.Text = UiText.Product.Length > 0 ? UiText.Product[..1] : "?";
        WindowSetup.Apply(this, captionHeight: 44, resizable: false);
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => vm.Tick(DateTime.UtcNow);
        vm.Decided += (_, _) =>
        {
            _timer.Stop();
            if (!_live || _closingByDecision) return;
            _closingByDecision = true;
            Dispatcher.BeginInvoke(Close);
        };
        Loaded += (_, _) =>
        {
            if (!_live) return;
            vm.Tick(DateTime.UtcNow);
            _timer.Start();
            Activate();
            Keyboard.Focus(RejectButton);
        };
    }

    public ConsentViewModel ViewModel => (ConsentViewModel)DataContext;

    /// <summary>Karar kullanıcıdan değil dışarıdan (bağlantı koptu, host zaman aşımı) geldiyse true (3 ret sayılmaz).</summary>
    public bool CancelledExternally { get; private set; }

    /// <summary>Dışarıdan iptal: pencere kapanır. Kullanıcı reddi sayılmaz.</summary>
    public void CancelExternal()
    {
        if (ViewModel.IsDecided) return;
        CancelledExternally = true;
        ViewModel.RejectIfUndecided();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closingByDecision)
        {
            _closingByDecision = true; // Decided işleyicisi yeniden Close çağırmasın
            ViewModel.RejectIfUndecided(); // × ile kapatma = ret
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }
}
