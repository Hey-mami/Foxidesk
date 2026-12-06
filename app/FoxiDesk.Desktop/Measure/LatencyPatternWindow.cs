using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FoxiDesk.Core;

namespace FoxiDesk.Desktop.Measure;

/// <summary>
/// S7 (P2): gecikme ölçüm deseni (<c>FoxiDesk.exe --latency-pattern</c>, docs/HIZ-TESTI.md). Host bilgisayarda tam ekran
/// açılır: büyük bir milisaniye sayacı (QPC tabanlı <see cref="Stopwatch"/>, 1 ms çözünürlük; ekrana her yenilemede
/// yazılır), 500 ms'de bir siyah/beyaz değişen kare ve tıklanınca 300 ms kırmızı olan kare (tıklama → ışık testi).
/// Host ve viewer ekranı aynı fotoğrafta çekilir; iki sayacın farkı = camdan cama gecikme. Ağ/disk kullanmaz.
/// Esc: çıkış, F: tam ekran / pencere.
/// </summary>
internal sealed class LatencyPatternWindow : Window
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TextBlock _counter;
    private readonly TextBlock _frames;
    private readonly Border _box;
    private long _clickUntilMs = -1;
    private long _frameCount;
    private long _lastShownMs = -1;

    public LatencyPatternWindow()
    {
        Title = $"{Brand.ProductName} gecikme deseni";
        Background = Brushes.Black;
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
        ResizeMode = ResizeMode.NoResize;
        Cursor = Cursors.Cross;

        _counter = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 180,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            Text = "000000",
        };
        _box = new Border
        {
            Width = 320,
            Height = 320,
            Background = Brushes.White,
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
        };
        _frames = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 22,
            Foreground = Brushes.LightGray,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
        };
        var help = new TextBlock
        {
            FontSize = 18,
            Foreground = Brushes.LightGray,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(24, 32, 24, 0),
            Text = "Sayaç milisaniyedir (1 ms çözünürlük). Kare 500 ms'de bir siyah/beyaz olur; tıklayınca kırmızı yanar.\n" +
                   "Host ve viewer ekranını aynı fotoğrafa alın: iki sayacın farkı gecikmedir. Esc: çıkış · F: tam ekran/pencere",
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_counter);
        stack.Children.Add(_box);
        stack.Children.Add(_frames);
        stack.Children.Add(help);
        Content = stack;

        Loaded += (_, _) => CompositionTarget.Rendering += OnRendering;
        Closed += (_, _) => CompositionTarget.Rendering -= OnRendering;
    }

    /// <summary>Sayaç metni: başlangıçtan bu yana geçen milisaniye (6 hane, 1000 sn'de başa döner).</summary>
    internal static string FormatCounter(long ms) => (ms % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Yanıp sönen karenin rengi: tıklamadan sonra kırmızı, aksi hâlde her 500 ms'de siyah/beyaz.</summary>
    internal static Color BoxColor(long ms, long clickUntilMs) =>
        ms < clickUntilMs ? Colors.Red : (ms / 500) % 2 == 0 ? Colors.White : Colors.Black;

    private void OnRendering(object? sender, EventArgs e)
    {
        long ms = _clock.ElapsedMilliseconds;
        _frameCount++;
        if (ms == _lastShownMs) return;
        _lastShownMs = ms;
        _counter.Text = FormatCounter(ms);
        var color = BoxColor(ms, _clickUntilMs);
        if (_box.Background is not SolidColorBrush b || b.Color != color) _box.Background = new SolidColorBrush(color);
        if (_frameCount % 30 == 0) _frames.Text = $"kare {_frameCount}";
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        _clickUntilMs = _clock.ElapsedMilliseconds + 300;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.F)
        {
            var full = WindowStyle == WindowStyle.None;
            WindowStyle = full ? WindowStyle.SingleBorderWindow : WindowStyle.None;
            ResizeMode = full ? ResizeMode.CanResize : ResizeMode.NoResize;
            WindowState = full ? WindowState.Normal : WindowState.Maximized;
        }
    }

    /// <summary><c>--latency-pattern</c>: desen penceresini açar, kapanınca 0 döner.</summary>
    public static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var w = new LatencyPatternWindow();
        app.MainWindow = w;
        w.Show();
        return app.Run();
    }
}
