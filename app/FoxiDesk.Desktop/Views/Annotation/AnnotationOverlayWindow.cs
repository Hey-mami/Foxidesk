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
/// Hata avı 2: monitör başına TEK kaplama; birden fazla oturumun tahtası (<see cref="AnnotationBoard"/>) aynı grup
/// katmanında birlikte çizilir — üst üste binen pencereler saydamlığı katlayıp ekranı %50'den fazla karartamaz (kural 1).
/// Oluşturma/paylaşım: <see cref="SharedAnnotationOverlays"/>.
/// </summary>
internal sealed class AnnotationOverlayWindow : Window
{
    private readonly List<AnnotationBoard> _boards = [];
    private readonly Canvas _canvas;
    private readonly DispatcherTimer _fade;
    private readonly Stopwatch _clock;
    private MonitorInfo? _monitor;
    private bool _allowClose;

    /// <param name="clock">Tahtaların zaman kaynağı (lazer sönmesi; <see cref="SharedAnnotationOverlays.Clock"/>).</param>
    public AnnotationOverlayWindow(Stopwatch clock)
    {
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

    /// <summary>Bu kaplamada çizilen oturum tahtaları (UI iş parçacığı).</summary>
    public IReadOnlyList<AnnotationBoard> Boards => _boards;

    public void AddBoard(AnnotationBoard board)
    {
        if (!_boards.Contains(board)) _boards.Add(board);
    }

    /// <summary>Tahtayı çıkarır; kalan tahta yoksa true (kaplama kapatılmalı).</summary>
    public bool RemoveBoard(AnnotationBoard board)
    {
        _boards.Remove(board);
        Redraw();
        return _boards.Count == 0;
    }

    private bool HasLaser => _boards.Exists(b => b.HasLaser);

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
        if (HasLaser && !_fade.IsEnabled) _fade.Start();
    }

    private void OnFade()
    {
        foreach (var b in _boards) b.RemoveExpired(_clock.ElapsedMilliseconds);
        if (!HasLaser) _fade.Stop();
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
            // Tüm oturumların çizgileri TEK grup katmanında (tek saydamlık ≤ 0,5).
            AnnotationRenderer.Draw(dc, AnnotationRenderer.Combine(owner._boards), RenderSize, RenderSize.Width / m.Width,
                owner._clock.ElapsedMilliseconds);
        }
    }
}

/// <summary>
/// Hata avı 2: monitör başına paylaşılan tek çizim kaplaması (UI iş parçacığı). Her oturum kendi tahtasını
/// <see cref="Attach"/> ile ekler, <see cref="Detach"/> ile çıkarır; son tahta çıkınca kaplama kapanır.
/// "Temizle" ve oturum bitişi yalnızca o oturumun tahtasını etkiler.
/// </summary>
internal static class SharedAnnotationOverlays
{
    private static readonly Dictionary<(int X, int Y, int W, int H), AnnotationOverlayWindow> Overlays = [];

    /// <summary>Tüm tahtaların ortak zaman kaynağı (aynı kaplamada lazer sönmesi tutarlı olsun).</summary>
    public static Stopwatch Clock { get; } = Stopwatch.StartNew();

    private static (int, int, int, int) Key(MonitorInfo m) => (m.X, m.Y, m.Width, m.Height);

    /// <summary>Tahtayı monitörün kaplamasına ekler (yoksa oluşturur); kaplama yeni gösterildiyse true (bant öne getirilmeli).</summary>
    public static bool Attach(AnnotationBoard board, MonitorInfo monitor, out AnnotationOverlayWindow overlay)
    {
        if (!Overlays.TryGetValue(Key(monitor), out var o))
            Overlays[Key(monitor)] = o = new AnnotationOverlayWindow(Clock);
        overlay = o;
        o.AddBoard(board);
        bool placed = o.Monitor is null || !o.IsVisible;
        if (placed) o.ShowOn(monitor);
        return placed;
    }

    /// <summary>Tahtayı kaplamadan çıkarır; kaplamada başka tahta kalmadıysa kapatır.</summary>
    public static void Detach(AnnotationBoard board, MonitorInfo monitor)
    {
        if (!Overlays.TryGetValue(Key(monitor), out var o)) return;
        if (!o.RemoveBoard(board)) return;
        Overlays.Remove(Key(monitor));
        o.CloseOverlay();
    }

    /// <summary>Test/teşhis: açık kaplama sayısı.</summary>
    public static int Count => Overlays.Count;
}
