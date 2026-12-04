using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FoxiDesk.Desktop.Services;
using Microsoft.Win32;

namespace FoxiDesk.Desktop.Views;

/// <summary>
/// Bir monitörün üst ortasında HER ZAMAN görünen oturum bandı (PLAN §5 kural 1, §8 kural 7) — WinForms SessionBanner ile aynı:
/// TopMost, görev çubuğunda yok (WS_EX_TOOLWINDOW), odak çalmaz (WS_EX_NOACTIVATE, WM_MOUSEACTIVATE → MA_NOACTIVATE),
/// taşınamaz/küçültülemez/kapatılamaz (SC_* engeli), her saniye öne getirilir ve gizlenmişse geri getirilir.
/// Yalnızca <see cref="CloseBanner"/> kapatır.
/// </summary>
public partial class SessionBannerWindow : Window
{
    private readonly string? _deviceName;
    private System.Drawing.Rectangle _screenBounds;
    private readonly DispatcherTimer? _timer;
    private bool _allowClose;
    private (int W, int H) _regionSize;

    /// <summary>Alt köşe yarıçapı (DIP), design.md §5.4 / Radius.Sheet.</summary>
    public const double BottomRadius = 12;

    public event Action? DisconnectRequested;

    /// <param name="live">false: ekran görüntüsü modu (konumlandırma ve zamanlayıcı yok).</param>
    public SessionBannerWindow(SessionViewModel vm, string? deviceName, System.Drawing.Rectangle screenBounds, bool live = true)
    {
        InitializeComponent();
        DataContext = vm;
        _deviceName = deviceName;
        _screenBounds = screenBounds;
        Title = $"{UiText.Product} bağlantısı";
        DisconnectButton.Click += (_, _) => DisconnectRequested?.Invoke();
        AnnotateButton.Click += (_, _) => OpenAnnotateMenu(); // S5-1
        if (!live) return;
        Left = -32000; // ilk konum SetWindowPos ile piksel cinsinden verilir
        Top = -32000;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Reassert();
        SourceInitialized += (_, _) => OnSourceInitialized();
        ContentRendered += (_, _) =>
        {
            Reassert();
            _timer.Start();
        };
        SizeChanged += (_, _) => Reassert();
        DpiChanged += (_, _) => Reassert();
    }

    private void OnSourceInitialized()
    {
        try
        {
            InstallStyles();
        }
        catch (Exception e)
        {
            AppLog.Error("Bant pencere stilleri uygulanamadı", e);
        }
    }

    private void InstallStyles()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST;
        ex &= ~(nint)NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, ex);
        // Bant asla malzeme kullanmaz (opak); köşeler yuvarlanmaz (§9).
        if (Environment.OSVersion.Version.Build >= 22000)
            NativeMethods.SetDwm(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, NativeMethods.DWMWCP_DONOTROUND);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private static nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // Yalnızca sabit karşılaştırmalar: bu kanca istisna fırlatmaz (WndProc'tan kaçan istisna süreci düşürür).
        switch (msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                handled = true;
                return NativeMethods.MA_NOACTIVATE;
            case NativeMethods.WM_SYSCOMMAND:
                var cmd = (int)wParam & 0xFFF0;
                if (cmd is NativeMethods.SC_MOVE or NativeMethods.SC_CLOSE or NativeMethods.SC_MINIMIZE
                    or NativeMethods.SC_SIZE or NativeMethods.SC_MAXIMIZE)
                {
                    handled = true;
                    return 0;
                }
                break;
        }
        return 0;
    }

    private void Reassert()
    {
        try
        {
            ReassertCore();
        }
        catch (Exception e)
        {
            AppLog.Error("Bant öne getirilemedi", e);
        }
    }

    private void ReassertCore()
    {
        if (DataContext is SessionViewModel vm) vm.Tick(DateTimeOffset.Now);
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        Reposition();
    }

    private void Reposition()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0 || _allowClose) return;
        if (_deviceName != null)
        {
            var current = Array.Find(System.Windows.Forms.Screen.AllScreens, s => s.DeviceName == _deviceName);
            if (current != null) _screenBounds = current.Bounds;
        }
        var source = PresentationSource.FromVisual(this);
        var scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var widthPx = (int)Math.Round(ActualWidth * scale);
        var heightPx = (int)Math.Round(ActualHeight * scale);
        var x = _screenBounds.Left + (_screenBounds.Width - widthPx) / 2;
        var y = _screenBounds.Top;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        ApplyRegion(hwnd, widthPx, heightPx, scale);
    }

    /// <summary>
    /// Alt köşeleri yuvarlatılmış pencere bölgesi: yuvarlak dikdörtgen yukarı taşırılır, üst köşeler ekran kenarında düz kalır.
    /// Bölge yalnızca şekli kırpar; pencere opak ve katmansız kalır (§8 kural 7). Boyut değişmedikçe yeniden kurulmaz.
    /// </summary>
    private void ApplyRegion(nint hwnd, int widthPx, int heightPx, double scale)
    {
        if (widthPx <= 0 || heightPx <= 0 || _regionSize == (widthPx, heightPx)) return;
        var d = (int)Math.Round(BottomRadius * 2 * scale);
        var rgn = NativeMethods.CreateRoundRectRgn(0, -d, widthPx + 1, heightPx + 1, d, d);
        if (rgn == 0) return;
        if (NativeMethods.SetWindowRgn(hwnd, rgn, true) == 0)
        {
            NativeMethods.DeleteObject(rgn); // başarısızsa bölge bizde kalır
            return;
        }
        _regionSize = (widthPx, heightPx); // başarılıysa bölge sistemindir (silinmez)
    }

    /// <summary>S5-1: çizim menüsü (temizle / izin).</summary>
    private void OpenAnnotateMenu()
    {
        if (AnnotateButton.ContextMenu is not { } menu) return;
        menu.DataContext = DataContext;
        menu.PlacementTarget = AnnotateButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>S5-1: bandı hemen öne getirir (ör. çizim kaplaması gösterildikten sonra; kaplama bandı asla örtmez).</summary>
    internal void BringToFront() => Reassert();

    /// <summary>Oturum bittiğinde bandı kapatmanın tek yolu.</summary>
    public void CloseBanner()
    {
        _allowClose = true;
        _timer?.Stop();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Kullanıcı (Alt+F4 vb.) kapatamaz; yalnızca oturum bitince veya Windows kapanırken.
        if (!_allowClose && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }
}

/// <summary>
/// Oturum bantlarının yöneticisi: HER monitörde bir bant (W-4). Ekran düzeni değişince yeniden oluşturulur
/// (önce yeniler gösterilir, sonra eskiler kapanır: bantsız an olmaz). UI iş parçacığında kullanılır.
/// </summary>
public sealed class SessionBanners
{
    private readonly SessionViewModel _session;
    private readonly Dispatcher _ui;
    private readonly List<SessionBannerWindow> _banners = [];
    private bool _shown;
    private bool _closed;

    public event Action? DisconnectRequested;

    public SessionBanners(SessionViewModel session)
    {
        _session = session;
        _ui = Dispatcher.CurrentDispatcher;
    }

    public void Show()
    {
        if (_closed || _shown) return;
        _shown = true;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Rebuild();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _ui.BeginInvoke(Rebuild);

    private void Rebuild()
    {
        if (_closed) return;
        var old = _banners.ToArray();
        _banners.Clear();
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            Add(new SessionBannerWindow(_session, screen.DeviceName, screen.Bounds));
        if (_banners.Count == 0)
            Add(new SessionBannerWindow(_session, null,
                System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1024, 768)));
        foreach (var b in old) b.CloseBanner();
    }

    private void Add(SessionBannerWindow b)
    {
        b.DisconnectRequested += () => DisconnectRequested?.Invoke();
        _banners.Add(b);
        b.Show();
    }

    /// <summary>S5-1: tüm bantları öne getirir (çizim kaplamasının üstünde kalsın).</summary>
    public void BringToFront()
    {
        if (_closed) return;
        foreach (var b in _banners) b.BringToFront();
    }

    /// <summary>Oturum bittiğinde tüm bantları kapatmanın tek yolu.</summary>
    public void CloseAll()
    {
        if (_closed) return;
        _closed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; // statik olay: abonelik kalırsa sızar
        foreach (var b in _banners) b.CloseBanner();
        _banners.Clear();
    }
}
