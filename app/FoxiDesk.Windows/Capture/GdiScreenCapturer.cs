using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Platform;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FoxiDesk.Windows.Capture;

/// <summary>
/// Yedek yakalayıcı: seçili monitörü GDI BitBlt (Graphics.CopyFromScreen) ile kopyalar.
/// En fazla ~10 kare/sn. Değişen satır bandı kirli dikdörtgen olarak bildirilir; ilk kare tam karedir.
/// CursorState.X/Y: imlecin uç noktası, seçili monitöre göre piksel.
/// Monitör listesi ekran ayarları değişince (<see cref="SystemEvents.DisplaySettingsChanged"/>) ve yedek olarak
/// her <see cref="EnumerateInterval"/>'da yeniden okunur; seçim aygıt adıyla korunur (yoksa birincil).
/// </summary>
public sealed class GdiScreenCapturer : IScreenCapturer
{
    /// <summary>
    /// S6-0: CAPTUREBLT — katmanlı (layered) pencereler de kopyalanır. Çizim kaplaması ve oturum bandı katmanlı/üstte
    /// pencerelerdir; bu bayrak olmadan viewer gerçek ekranı görürken host bir "perde" görebilirdi. Host ne görüyorsa
    /// viewer da onu görür (PLAN §5 kural 1).
    /// </summary>
    internal const CopyPixelOperation CopyOperation = CopyPixelOperation.SourceCopy | CopyPixelOperation.CaptureBlt;

    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(100);
    private const int MaxCursorSide = 256;
    private static readonly TimeSpan EnumerateInterval = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private IReadOnlyList<MonitorEntry> _monitors;
    private int _selected;
    private bool _disposed;

    private Bitmap? _bitmap;
    private byte[] _buffer = [];
    private int _width, _height;
    private bool _needFull = true;
    private readonly Stopwatch _sinceLast = Stopwatch.StartNew();
    private bool _first = true;
    private volatile bool _displayChanged;
    private readonly Stopwatch _sinceEnumerate = Stopwatch.StartNew();

    private nint _lastCursorHandle;
    private CursorShape? _shape;
    private int _cx = int.MinValue, _cy = int.MinValue;
    private bool _cVisible;

    public GdiScreenCapturer()
    {
        _monitors = MonitorEnumerator.Enumerate();
        _selected = MonitorEnumerator.PrimaryIndex(_monitors);
        // Olay SystemEvents iş parçacığında gelir; yalnızca bayrak kurulur, yeniden okuma yakalama iş parçacığında.
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _displayChanged = true;

    public int SelectedMonitor
    {
        get { lock (_gate) { return _selected; } }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (_gate)
        {
            RefreshMonitors();
            return _monitors.Select(m => m.Info).ToArray();
        }
    }

    public void SelectMonitor(int index)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _monitors = MonitorEnumerator.Enumerate();
            if (index < 0 || index >= _monitors.Count) throw new ArgumentOutOfRangeException(nameof(index));
            _selected = index;
            _needFull = true;
            _lastCursorHandle = 0;
        }
    }

    public CapturedFrame? Capture(TimeSpan timeout)
    {
        // Hız sınırı: son yakalamadan bu yana MinInterval geçmediyse (en fazla timeout kadar) bekle.
        var wait = MinInterval - _sinceLast.Elapsed;
        if (!_first && wait > TimeSpan.Zero)
        {
            if (wait > timeout)
            {
                Thread.Sleep(timeout);
                return null;
            }
            Thread.Sleep(wait);
        }
        _first = false;
        _sinceLast.Restart();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_monitors.Count == 0 || _displayChanged || _sinceEnumerate.Elapsed >= EnumerateInterval)
                RefreshMonitors();
            if (_monitors.Count == 0) return null;
            if (_selected >= _monitors.Count) { _selected = 0; _needFull = true; }
            var mon = _monitors[_selected].Info;

            if (_bitmap == null || _width != mon.Width || _height != mon.Height)
            {
                _bitmap?.Dispose();
                _bitmap = new Bitmap(mon.Width, mon.Height, PixelFormat.Format32bppRgb);
                _width = mon.Width;
                _height = mon.Height;
                _buffer = new byte[checked(_width * _height * 4)];
                _needFull = true;
            }

            try
            {
                using var g = Graphics.FromImage(_bitmap);
                g.CopyFromScreen(mon.X, mon.Y, 0, 0, new Size(mon.Width, mon.Height), CopyOperation);
            }
            catch (Exception e) when (e is Win32Exception or ExternalException)
            {
                // Güvenli masaüstü / kilit ekranı vb.: bu turu atla.
                return null;
            }

            var (minY, maxY) = CopyAndDiff();
            var cursor = ReadCursor(mon);
            var full = _needFull;
            _needFull = false;

            if (!full && minY < 0 && cursor == null) return null;
            if (full && cursor != null && cursor.Shape == null) cursor = cursor with { Shape = _shape };
            if (full && cursor == null) cursor = new CursorState(_cx, _cy, _cVisible, _shape);

            IReadOnlyList<PixelRect> rects = full || minY < 0 ? [] : [new PixelRect(0, minY, _width, maxY - minY + 1)];
            return new CapturedFrame
            {
                Width = _width,
                Height = _height,
                Stride = _width * 4,
                Bgra = _buffer,
                DirtyRects = rects,
                FullFrame = full,
                Cursor = cursor,
            };
        }
    }

    /// <summary>Monitörleri yeniden okur; seçili monitörün konumu/boyutu değiştiyse tam kare istenir.</summary>
    private void RefreshMonitors()
    {
        _displayChanged = false;
        _sinceEnumerate.Restart();
        var before = _selected >= 0 && _selected < _monitors.Count ? _monitors[_selected].Info : null;
        (_monitors, _selected) = MonitorEnumerator.Refresh(_monitors, _selected);
        var after = _selected < _monitors.Count ? _monitors[_selected].Info : null;
        if (after != before)
        {
            _needFull = true;
            _lastCursorHandle = 0;
        }
    }

    /// <summary>Bitmap'i tampona kopyalar; değişen ilk/son satırı döner (değişiklik yoksa -1).</summary>
    private (int MinY, int MaxY) CopyAndDiff()
    {
        var data = _bitmap!.LockBits(new Rectangle(0, 0, _width, _height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            int minY = -1, maxY = -1;
            var rowBytes = _width * 4;
            unsafe
            {
                for (var y = 0; y < _height; y++)
                {
                    var src = new ReadOnlySpan<byte>((byte*)data.Scan0 + (long)y * data.Stride, rowBytes);
                    var dst = _buffer.AsSpan(y * rowBytes, rowBytes);
                    if (!src.SequenceEqual(dst))
                    {
                        src.CopyTo(dst);
                        if (minY < 0) minY = y;
                        maxY = y;
                    }
                }
            }
            return (minY, maxY);
        }
        finally
        {
            _bitmap.UnlockBits(data);
        }
    }

    private unsafe CursorState? ReadCursor(MonitorInfo mon)
    {
        CURSORINFO ci = default;
        ci.cbSize = (uint)sizeof(CURSORINFO);
        if (!PInvoke.GetCursorInfo(&ci)) return null;

        var showing = (ci.flags & CURSORINFO_FLAGS.CURSOR_SHOWING) != 0;
        var x = ci.ptScreenPos.X - mon.X;
        var y = ci.ptScreenPos.Y - mon.Y;
        var visible = showing && x >= 0 && y >= 0 && x < mon.Width && y < mon.Height;

        CursorShape? newShape = null;
        if (visible && (nint)ci.hCursor.Value != _lastCursorHandle)
        {
            _lastCursorHandle = (nint)ci.hCursor.Value;
            newShape = CursorConverter.FromHCursor(_lastCursorHandle, MaxCursorSide);
            if (newShape != null) _shape = newShape;
        }

        if (newShape == null && x == _cx && y == _cy && visible == _cVisible) return null;
        _cx = x;
        _cy = y;
        _cVisible = visible;
        return new CursorState(x, y, visible, newShape);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _bitmap?.Dispose();
            _bitmap = null;
        }
    }
}
