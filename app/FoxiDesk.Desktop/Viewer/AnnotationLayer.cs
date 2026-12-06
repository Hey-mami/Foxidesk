using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views.Annotation;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>
/// S5-1: viewer'da uzak görüntünün üstünde çizim katmanı. Etkinken fare uzak bilgisayara GİTMEZ; çizgiler normalize
/// koordinatlarla (0..65535) <see cref="Command"/> olarak yayınlanır. Yerel önizleme geçicidir: çizilen çizgi ve bırakıldıktan
/// sonra ~1,5 sn solan kopyası — kalıcı görüntü host ekranındaki kaplamadan (yakalanan ekrandan) gelir.
/// </summary>
internal sealed class AnnotationLayer : FrameworkElement
{
    /// <summary>Nokta paketleri en fazla bu sıklıkta gönderilir.</summary>
    private const int FlushMs = 30;
    private const int EchoFadeMs = 1500;

    private readonly RemoteSurface _surface;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<AnnotationPoint> _pending = [];
    private readonly List<Echo> _echoes = [];
    private Echo? _current;
    private bool _active;

    private sealed class Echo(uint id, AnnotationTool tool, byte color, byte width)
    {
        public uint Id { get; } = id;
        public AnnotationTool Tool { get; } = tool;
        public byte Color { get; } = color;
        public byte Width { get; } = width;
        public List<AnnotationPoint> Points { get; } = [];
        public long EndedMs { get; set; } = -1;
    }

    public AnnotationLayer(RemoteSurface surface)
    {
        _surface = surface;
        IsHitTestVisible = false;
        Focusable = false;
        Cursor = Cursors.Cross;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(FlushMs) };
        _timer.Tick += (_, _) => OnTick();
    }

    /// <summary>Çizim komutu (UI iş parçacığı). Kimlik <see cref="NextStrokeId"/>'den gelir.</summary>
    public event Action<AnnotationCommand>? Command;

    /// <summary>Yeni çizgi kimliği (oturum içinde artan). null veya 0 = yalnızca yerel (örnek kip).</summary>
    public Func<uint>? NextStrokeId { get; set; }

    public AnnotationTool Tool { get; set; } = AnnotationTool.Pen;
    public byte ColorIndex { get; set; }
    public byte StrokeWidth { get; set; } = 4;

    /// <summary>Çizim kipi: açıkken fare bu katmana gelir (uzak bilgisayara gitmez).</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            IsHitTestVisible = value;
            if (!value) FinishStroke();
        }
    }

    /// <summary>Yerel önizlemeyi siler (Temizle / geri al).</summary>
    public void ClearEcho()
    {
        _echoes.Clear();
        InvalidateVisual();
    }

    /// <summary>Test/örnek: bitmiş, solmayan bir çizgi gösterir.</summary>
    internal void AddSampleStroke(AnnotationTool tool, byte color, byte width, params AnnotationPoint[] points)
    {
        var e = new Echo(0, tool, color, width);
        e.Points.AddRange(points);
        e.EndedMs = long.MaxValue; // solmaz
        _echoes.Add(e);
        InvalidateVisual();
    }

    private long Now => _clock.ElapsedMilliseconds;

    private bool TryMap(Point p, out AnnotationPoint point)
    {
        point = default;
        if (!SurfaceMath.TryMapToRemote(p.X, p.Y, ActualWidth, ActualHeight, _surface.RemoteWidth, _surface.RemoteHeight, out var x, out var y))
            return false;
        point = new AnnotationPoint(x, y);
        return true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        if (!_active || !TryMap(e.GetPosition(this), out var p)) return;
        FinishStroke();
        var id = NextStrokeId?.Invoke() ?? 0;
        _current = new Echo(id, Tool, ColorIndex, StrokeWidth);
        _current.Points.Add(p);
        _echoes.Add(_current);
        CaptureMouse();
        if (id != 0) Command?.Invoke(AnnotationCommand.Begin(id, Tool, ColorIndex, StrokeWidth, p));
        _timer.Start();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_current == null || !TryMap(e.GetPosition(this), out var p)) return;
        var pts = _current.Points;
        if (pts[^1] == p) return;
        if (AnnotationBoard.IsShape(_current.Tool))
        {
            if (pts.Count == 1) pts.Add(p);
            else pts[1] = p;
            _pending.Clear(); // şekillerde yalnızca son nokta önemli
            _pending.Add(p);
        }
        else
        {
            if (pts.Count < AnnotationLimits.MaxPointsPerStroke) pts.Add(p);
            if (_current.Tool == AnnotationTool.Laser && pts.Count > AnnotationLimits.LaserTrailPoints)
                pts.RemoveRange(0, pts.Count - AnnotationLimits.LaserTrailPoints);
            _pending.Add(p);
            if (_pending.Count >= AnnotationLimits.MaxPointsPerMessage) Flush();
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        e.Handled = true;
        FinishStroke();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        e.Handled = true; // sağ/orta tık da uzak bilgisayara gitmesin
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        FinishStroke();
    }

    private void Flush()
    {
        if (_current == null || _pending.Count == 0) return;
        if (_current.Id != 0)
        {
            for (var i = 0; i < _pending.Count; i += AnnotationLimits.MaxPointsPerMessage)
            {
                var n = Math.Min(AnnotationLimits.MaxPointsPerMessage, _pending.Count - i);
                Command?.Invoke(AnnotationCommand.AddPoints(_current.Id, _pending.GetRange(i, n).ToArray()));
            }
        }
        _pending.Clear();
    }

    private void FinishStroke()
    {
        var c = _current;
        if (c == null) return;
        Flush();
        _current = null;
        c.EndedMs = Now;
        if (c.Id != 0) Command?.Invoke(AnnotationCommand.End(c.Id));
        if (IsMouseCaptured) ReleaseMouseCapture();
        _timer.Start();
        InvalidateVisual();
    }

    private void OnTick()
    {
        Flush();
        var now = Now;
        _echoes.RemoveAll(e => e.EndedMs >= 0 && e.EndedMs != long.MaxValue && now - e.EndedMs >= EchoFadeMs);
        if (_current == null && !_echoes.Exists(e => e.EndedMs != long.MaxValue)) _timer.Stop();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Etkinken saydam zemin: fare olayları (boş alanda da) bu katmana gelsin.
        if (_active) dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_echoes.Count == 0 || _surface.RemoteWidth <= 0) return;
        var size = RenderSize;
        var scale = size.Width / _surface.RemoteWidth;
        var now = Now;
        AnnotationRenderer.BeginLayer(dc); // S6-0: host kaplamasıyla aynı tek katman/grup saydamlığı
        foreach (var e in _echoes)
        {
            var opacity = e.EndedMs < 0 || e.EndedMs == long.MaxValue ? 1 : Math.Clamp(1 - (double)(now - e.EndedMs) / EchoFadeMs, 0, 1);
            AnnotationRenderer.DrawStroke(dc, e.Tool, e.Color, e.Width, e.Points, size, scale, opacity);
        }
        dc.Pop();
    }
}
