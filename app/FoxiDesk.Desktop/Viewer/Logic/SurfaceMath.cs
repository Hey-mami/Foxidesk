using FoxiDesk.Core.Platform;

namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>Uzak ekran yüzeyinin saf hesapları (WPF'ten bağımsız, test edilir).</summary>
internal static class SurfaceMath
{
    /// <summary>Kabul edilen en büyük uzak ekran kenarı (WinForms RemoteView.MaxScreenSide).</summary>
    public const int MaxScreenSide = 16384;
    /// <summary>Kabul edilen en büyük imleç kenarı.</summary>
    public const int MaxCursorSide = 256;

    public static bool IsValidScreen(int width, int height) =>
        width > 0 && height > 0 && width <= MaxScreenSide && height <= MaxScreenSide;

    /// <summary>
    /// Ağdan gelen karo dikdörtgeni ekranın içinde mi? (veri düşmandır: taşma, negatif, boş, taşan toplam.)
    /// </summary>
    public static bool IsValidTile(PixelRect r, int screenWidth, int screenHeight, int jpegLength)
    {
        if (jpegLength <= 0 || !IsValidScreen(screenWidth, screenHeight)) return false;
        if (r.Width <= 0 || r.Height <= 0 || r.X < 0 || r.Y < 0) return false;
        // long: X + Width int taşmasın.
        return (long)r.X + r.Width <= screenWidth && (long)r.Y + r.Height <= screenHeight;
    }

    /// <summary>Çözülmüş karo boyutu dikdörtgenle aynı olmalı (aksi hâlde atlanır).</summary>
    public static bool DecodedSizeMatches(PixelRect r, int decodedWidth, int decodedHeight) =>
        decodedWidth == r.Width && decodedHeight == r.Height;

    /// <summary>Geçerli bir imleç şekli mi (boyut sınırı, BGRA uzunluğu)?</summary>
    public static bool IsValidCursor(CursorShape? s) =>
        s is { Width: > 0, Height: > 0 } && s.Width <= MaxCursorSide && s.Height <= MaxCursorSide
        && s.Bgra.Length == s.Width * s.Height * 4;

    /// <summary>
    /// Yüzey içindeki noktayı (uzak ekran içeriğinin yerel koordinatı; ölçek, kaydırma ve DPI zaten
    /// <c>GetPosition(content)</c> ile ayıklanmış) uzak monitörde 0..65535 aralığına eşler. İçerik dışı noktalar
    /// kenara kenetlenir. <paramref name="contentWidth"/>/<paramref name="contentHeight"/> içeriğin yerel boyutudur.
    /// </summary>
    public static bool TryMapToRemote(double x, double y, double contentWidth, double contentHeight,
                                      int remoteWidth, int remoteHeight, out ushort nx, out ushort ny)
    {
        nx = ny = 0;
        if (remoteWidth <= 0 || remoteHeight <= 0 || !(contentWidth > 0) || !(contentHeight > 0)) return false;
        if (double.IsNaN(x) || double.IsNaN(y)) return false;
        var rx = Math.Clamp(x * remoteWidth / contentWidth, 0, remoteWidth - 1);
        var ry = Math.Clamp(y * remoteHeight / contentHeight, 0, remoteHeight - 1);
        nx = (ushort)Math.Round(rx * 65535.0 / Math.Max(1, remoteWidth - 1));
        ny = (ushort)Math.Round(ry * 65535.0 / Math.Max(1, remoteHeight - 1));
        return true;
    }

    /// <summary>
    /// Sığdır modunda ölçek (yalnızca küçültür) ve ortalama ofseti. Birimler: görünüm alanı DIP, uzak ekran fiziksel piksel;
    /// <paramref name="dipPerPixel"/> = 1 / DPI ölçeği (1:1'de bir uzak piksel bir ekran pikseline denk gelir).
    /// </summary>
    public static (double Scale, double OffsetX, double OffsetY) FitTransform(
        double viewWidth, double viewHeight, int remoteWidth, int remoteHeight, double dipPerPixel)
    {
        if (remoteWidth <= 0 || remoteHeight <= 0 || viewWidth <= 0 || viewHeight <= 0 || dipPerPixel <= 0) return (1, 0, 0);
        var w = remoteWidth * dipPerPixel;
        var h = remoteHeight * dipPerPixel;
        var s = Math.Min(1.0, Math.Min(viewWidth / w, viewHeight / h));
        return (s, (viewWidth - w * s) / 2, (viewHeight - h * s) / 2);
    }

    /// <summary>Gelen tekerlek değerini protokolün short aralığına kenetler.</summary>
    public static short ClampDelta(int delta) => (short)Math.Clamp(delta, short.MinValue, short.MaxValue);
}

/// <summary>
/// Fare hareketi kısıcı (~120 olay/sn, WinForms RemoteView ile aynı): son gönderimden bu yana aralık dolduysa hemen
/// gönder, dolmadıysa en sonuncuyu beklet (zamanlayıcı <see cref="Flush"/> ile gönderir). Düğme/tekerlek olaylarından
/// önce bekleyen hareket <see cref="Flush"/> ile gönderilir (sıra korunur).
/// </summary>
internal sealed class MoveThrottle(TimeSpan interval)
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(8);

    private MouseInput? _pending;
    private TimeSpan _lastSent = TimeSpan.MinValue;

    public TimeSpan Interval { get; } = interval;
    public bool HasPending => _pending.HasValue;

    /// <summary>Yeni hareket. Dönen değer null değilse hemen gönderilmeli; null ise <paramref name="needsTimer"/> true olur.</summary>
    public MouseInput? Offer(MouseInput move, TimeSpan now, out bool needsTimer)
    {
        _pending = move;
        if (_lastSent == TimeSpan.MinValue || now - _lastSent >= Interval)
        {
            needsTimer = false;
            return Flush(now);
        }
        needsTimer = true;
        return null;
    }

    /// <summary>Bekleyen hareketi verir (yoksa null) ve saati sıfırlar.</summary>
    public MouseInput? Flush(TimeSpan now)
    {
        if (_pending is not { } m) return null;
        _pending = null;
        _lastSent = now;
        return m;
    }

    public void Clear() => _pending = null;
}

/// <summary>Saniyedeki kare sayısı (araç çubuğundaki kalite çipi; relay PING/RTT'yi viewer API'si açmıyor).</summary>
internal sealed class FrameRateCounter
{
    private readonly Queue<TimeSpan> _frames = new();

    public void AddFrame(TimeSpan now)
    {
        _frames.Enqueue(now);
        Trim(now);
    }

    public int FramesPerSecond(TimeSpan now)
    {
        Trim(now);
        return _frames.Count;
    }

    private void Trim(TimeSpan now)
    {
        while (_frames.Count > 0 && now - _frames.Peek() > TimeSpan.FromSeconds(1)) _frames.Dequeue();
    }
}
