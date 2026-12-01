using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Tests;

public class SurfaceMathTests
{
    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(959.5, 539.5, 32768, 32768)]
    [InlineData(1919, 1079, 65535, 65535)]
    [InlineData(-50, -50, 0, 0)]          // içerik dışı → kenara kenetlenir
    [InlineData(5000, 5000, 65535, 65535)]
    public void Map_OneToOne(double x, double y, int ex, int ey)
    {
        Assert.True(SurfaceMath.TryMapToRemote(x, y, 1920, 1080, 1920, 1080, out var nx, out var ny));
        Assert.InRange(nx, ex - 20, ex + 20);
        Assert.InRange(ny, ey - 20, ey + 20);
    }

    [Fact]
    public void Map_ScaledAndHighDpi_UsesContentSize()
    {
        // 150% DPI: 2560 px uzak ekran → 1706.67 DIP içerik. İçeriğin ortası uzak ekranın ortası.
        var cw = 2560 / 1.5;
        var ch = 1440 / 1.5;
        Assert.True(SurfaceMath.TryMapToRemote(cw / 2, ch / 2, cw, ch, 2560, 1440, out var nx, out var ny));
        Assert.InRange(nx, 32740, 32800);
        Assert.InRange(ny, 32740, 32800);
        // Sağ alt köşe
        Assert.True(SurfaceMath.TryMapToRemote(cw, ch, cw, ch, 2560, 1440, out nx, out ny));
        Assert.Equal(65535, nx);
        Assert.Equal(65535, ny);
    }

    [Fact]
    public void Map_NoImage_Fails()
    {
        Assert.False(SurfaceMath.TryMapToRemote(1, 1, 0, 0, 1920, 1080, out _, out _));
        Assert.False(SurfaceMath.TryMapToRemote(1, 1, 100, 100, 0, 0, out _, out _));
        Assert.False(SurfaceMath.TryMapToRemote(double.NaN, 1, 100, 100, 100, 100, out _, out _));
    }

    [Fact]
    public void Map_SinglePixelScreen_DoesNotDivideByZero()
    {
        Assert.True(SurfaceMath.TryMapToRemote(0.5, 0.5, 1, 1, 1, 1, out var nx, out var ny));
        Assert.Equal(0, nx);
        Assert.Equal(0, ny);
    }

    [Fact]
    public void FitTransform_OnlyShrinks_AndCenters()
    {
        var (s, ox, oy) = SurfaceMath.FitTransform(960, 1000, 1920, 1080, 1.0);
        Assert.Equal(0.5, s, 6);
        Assert.Equal(0, ox, 6);
        Assert.Equal((1000 - 540) / 2.0, oy, 6);
        (s, ox, _) = SurfaceMath.FitTransform(3000, 2000, 1920, 1080, 1.0);
        Assert.Equal(1.0, s, 6);
        Assert.Equal((3000 - 1920) / 2.0, ox, 6);
        // 200% DPI: 1920 px = 960 DIP, 1000 DIP alanda küçültme yok
        (s, _, _) = SurfaceMath.FitTransform(1000, 600, 1920, 1080, 0.5);
        Assert.Equal(1.0, s, 6);
    }

    [Theory]
    [InlineData(0, 0, 64, 64, true)]
    [InlineData(1856, 1016, 64, 64, true)]
    [InlineData(1857, 0, 64, 64, false)]      // sağdan taşar
    [InlineData(0, 1017, 64, 64, false)]      // alttan taşar
    [InlineData(-1, 0, 64, 64, false)]
    [InlineData(0, -1, 64, 64, false)]
    [InlineData(0, 0, 0, 64, false)]
    [InlineData(0, 0, 64, -5, false)]
    [InlineData(int.MaxValue, 0, 64, 64, false)]
    [InlineData(10, 10, int.MaxValue, 64, false)] // int taşması
    public void TileRect_Validation(int x, int y, int w, int h, bool ok) =>
        Assert.Equal(ok, SurfaceMath.IsValidTile(new PixelRect(x, y, w, h), 1920, 1080, 100));

    [Fact]
    public void Tile_EmptyJpegOrBadScreen_Rejected()
    {
        Assert.False(SurfaceMath.IsValidTile(new PixelRect(0, 0, 8, 8), 1920, 1080, 0));
        Assert.False(SurfaceMath.IsValidTile(new PixelRect(0, 0, 8, 8), 0, 1080, 10));
        Assert.False(SurfaceMath.IsValidTile(new PixelRect(0, 0, 8, 8), SurfaceMath.MaxScreenSide + 1, 1080, 10));
        Assert.True(SurfaceMath.DecodedSizeMatches(new PixelRect(0, 0, 8, 4), 8, 4));
        Assert.False(SurfaceMath.DecodedSizeMatches(new PixelRect(0, 0, 8, 4), 4, 8));
    }

    [Fact]
    public void Cursor_Validation()
    {
        Assert.True(SurfaceMath.IsValidCursor(new CursorShape(2, 2, 0, 0, new byte[16])));
        Assert.False(SurfaceMath.IsValidCursor(new CursorShape(2, 2, 0, 0, new byte[15])));
        Assert.False(SurfaceMath.IsValidCursor(new CursorShape(300, 2, 0, 0, new byte[300 * 2 * 4])));
        Assert.False(SurfaceMath.IsValidCursor(null));
    }

    [Fact]
    public void ClampDelta() =>
        Assert.Equal(short.MaxValue, SurfaceMath.ClampDelta(100_000));

    [Fact]
    public void Throttle_FirstMoveImmediate_ThenCoalesces()
    {
        var t = new MoveThrottle(TimeSpan.FromMilliseconds(8));
        var m1 = new MouseInput(MouseKind.Move, MouseButton.Left, 1, 1, 0);
        var m2 = new MouseInput(MouseKind.Move, MouseButton.Left, 2, 2, 0);
        var m3 = new MouseInput(MouseKind.Move, MouseButton.Left, 3, 3, 0);
        Assert.Equal(m1, t.Offer(m1, TimeSpan.FromMilliseconds(100), out var timer));
        Assert.False(timer);
        Assert.Null(t.Offer(m2, TimeSpan.FromMilliseconds(102), out timer));
        Assert.True(timer);
        Assert.Null(t.Offer(m3, TimeSpan.FromMilliseconds(104), out _));
        // Zamanlayıcı: yalnızca en sonuncu gider.
        Assert.Equal(m3, t.Flush(TimeSpan.FromMilliseconds(108)));
        Assert.Null(t.Flush(TimeSpan.FromMilliseconds(109)));
        // Aralık dolunca yine hemen.
        Assert.Equal(m1, t.Offer(m1, TimeSpan.FromMilliseconds(117), out _));
    }

    [Fact]
    public void Throttle_RateIsBounded()
    {
        var t = new MoveThrottle(MoveThrottle.DefaultInterval);
        var sent = 0;
        // 1 sn boyunca her 1 ms'de bir hareket; zamanlayıcı her 8 ms'de Flush.
        for (var ms = 0; ms < 1000; ms++)
        {
            var now = TimeSpan.FromMilliseconds(ms);
            if (t.Offer(new MouseInput(MouseKind.Move, MouseButton.Left, (ushort)ms, 0, 0), now, out _) != null) sent++;
            if (ms % 8 == 7 && t.Flush(now) != null) sent++;
        }
        Assert.InRange(sent, 100, 130);
    }

    [Fact]
    public void Throttle_Clear_DropsPending()
    {
        var t = new MoveThrottle(TimeSpan.FromMilliseconds(8));
        t.Offer(new MouseInput(MouseKind.Move, MouseButton.Left, 1, 1, 0), TimeSpan.Zero, out _);
        t.Offer(new MouseInput(MouseKind.Move, MouseButton.Left, 2, 2, 0), TimeSpan.FromMilliseconds(1), out _);
        Assert.True(t.HasPending);
        t.Clear();
        Assert.Null(t.Flush(TimeSpan.FromMilliseconds(20)));
    }

    [Fact]
    public void FrameRate_CountsLastSecond()
    {
        var c = new FrameRateCounter();
        for (var i = 0; i < 30; i++) c.AddFrame(TimeSpan.FromMilliseconds(i * 33));
        Assert.Equal(30, c.FramesPerSecond(TimeSpan.FromMilliseconds(990)));
        Assert.Equal(0, c.FramesPerSecond(TimeSpan.FromSeconds(5)));
    }
}
