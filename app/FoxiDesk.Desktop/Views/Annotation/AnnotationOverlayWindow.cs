using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views.Annotation;

/// <summary>
/// S5-1: host'ta, yakalanan monitörün üstünde çizim kaplaması. Saydam, TIKLAMA GEÇİRGEN (WS_EX_TRANSPARENT|LAYERED),
/// görev çubuğunda yok (TOOLWINDOW), odak almaz (NOACTIVATE). Yalnızca yarı saydam çizgiler çizer — zemin tamamen saydamdır;
/// ekranı örtemez ve oturum bandının altında kalır (bant her saniye öne gelir; kaplama kendini öne getirmez).
/// Yakalamadan HARİÇ TUTULMAZ: viewer çizimleri yakalanan görüntüde görür.
/// </summary>
internal sealed class AnnotationOverlayWindow : Window
{
    private readonly AnnotationBoard _board;
    private readonly Canvas _canvas;
    private readonly DispatcherTimer _fade;
    private readonly Stopwatch _clock;
    private MonitorInfo? _monitor;
    private bool _allowClose;

    /// <param name="board">Çizilecek tahta (sahibi <see cref="Services.HostCollab"/>; UI iş parçacığı).</param>
    public AnnotationOverlayWindow(AnnotationBoard board, Stopwatch clock)
    {
        _board = board;
        _clock = clock;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        Title = "Ekranda çizim";
        Left = -32000;
        Top = -32000;
        Width = 1;
        Height = 1;
        _canvas = new Canvas(this);
        Content = _canvas;
        _fade = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _fade.Tick += (_, _) => OnFade();
        SourceInitialized += (_, _) => InstallStyles();
    }

    /// <summary>Kaplamanın konumlandığı monitör (yakalanan).</summary>
    public MonitorInfo? Monitor => _monitor;

    private void InstallStyles()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
            ex |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW
                  | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST;
            ex &= ~(nint)NativeMethods.WS_EX_APPWINDOW;
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, ex);
        }
        catch (Exception e)
        {
            AppLog.Error("Çizim kaplaması stilleri uygulanamadı", e);
        }
    }

    /// <summary>Kaplamayı monitörün üstüne (fiziksel piksel) yerleştirir ve gösterir.</summary>
    public void ShowOn(MonitorInfo monitor)
    {
        _monitor = monitor;
        if (!IsVisible) Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0 && monitor.Width > 0 && monitor.Height > 0)
        {
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, monitor.X, monitor.Y, monitor.Width, monitor.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
        Redraw();
    }

    /// <summary>Tahta değişti: yeniden çiz; sönen lazer varsa animasyon zamanlayıcısını başlat.</summary>
    public void Redraw()
    {
        _canvas.InvalidateVisual();
        if (_board.HasLaser && !_fade.IsEnabled) _fade.Start();
    }

    private void OnFade()
    {
        _board.RemoveExpired(_clock.ElapsedMilliseconds);
        if (!_board.HasLaser) _fade.Stop();
        _canvas.InvalidateVisual();
    }

    /// <summary>Kaplamayı kapatmanın tek yolu (oturum bitti / izin kaldırıldı).</summary>
    public void CloseOverlay()
    {
        _allowClose = true;
        _fade.Stop();
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }

    private sealed class Canvas(AnnotationOverlayWindow owner) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var m = owner._monitor;
            if (m == null || m.Width <= 0) return;
            AnnotationRenderer.Draw(dc, owner._board.Strokes, RenderSize, RenderSize.Width / m.Width, owner._clock.ElapsedMilliseconds);
        }
    }
}
