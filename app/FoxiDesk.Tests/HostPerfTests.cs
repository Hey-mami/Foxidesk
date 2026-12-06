using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Tests;

/// <summary>
/// S7 (P5/P7) birim testleri: artımlı NV12 dönüşümü tam dönüşümle bayt bayt aynı, uyarlanır uçuş penceresi, kodlayıcıya göre
/// kare hızı tavanı. Platformdan bağımsız (Linux'ta koşar).
/// </summary>
public sealed class HostPerfTests
{
    private static byte[] Random(int w, int h, int stride, Random rng)
    {
        var px = new byte[stride * h];
        rng.NextBytes(px);
        return px;
    }

    private static byte[] Full(byte[] bgra, int stride, int w, int h, int pitch, int ow, int oh)
    {
        var nv12 = new byte[Nv12Converter.BufferSize(pitch, oh)];
        Nv12Converter.FromBgra(bgra, stride, w, h, nv12, pitch, ow, oh);
        return nv12;
    }

    private static PixelRect RandomRect(int w, int h, Random rng)
    {
        int x = rng.Next(w), y = rng.Next(h);
        return new PixelRect(x, y, rng.Next(1, w - x + 1), rng.Next(1, h - y + 1));
    }

    private static void Paint(byte[] bgra, int stride, PixelRect r, Random rng)
    {
        for (int y = r.Y; y < r.Y + r.Height; y++)
            rng.NextBytes(bgra.AsSpan(y * stride + r.X * 4, r.Width * 4));
    }

    [Theory]
    [InlineData(64, 48, 64, 48, 64, 64 * 4)]
    [InlineData(33, 17, 34, 18, 48, 33 * 4)]      // tek boyut → çifte hizalama, daha geniş satır aralığı
    [InlineData(37, 21, 48, 32, 48, 40 * 4)]      // 16'ya hizalama + kaynakta satır dolgusu
    [InlineData(5, 3, 16, 16, 16, 5 * 4)]         // küçük, büyük dolgu
    [InlineData(1, 1, 2, 2, 2, 4)]                // tek piksel
    [InlineData(200, 120, 208, 128, 208, 200 * 4)] // vektörlü Y yolu (≥ 16 piksel)
    public void Region_conversion_matches_full_conversion_byte_for_byte(int w, int h, int ow, int oh, int pitch, int stride)
    {
        var rng = new Random(w * 31 + h);
        var bgra = Random(w, h, stride, rng);
        var nv12 = Full(bgra, stride, w, h, pitch, ow, oh);
        for (int round = 0; round < 40; round++)
        {
            var rects = new List<PixelRect>();
            int n = rng.Next(1, 4);
            for (int i = 0; i < n; i++)
                rects.Add(RandomRect(w, h, rng));
            if (round % 5 == 0)
                rects.Add(new PixelRect(w - 1, h - 1, 1, 1)); // sağ alt köşe: iki dolgu birden
            if (round % 7 == 0)
                rects.Add(new PixelRect(0, 0, 1, 1));
            foreach (var r in rects)
                Paint(bgra, stride, r, rng);
            foreach (var r in rects)
                Nv12Converter.FromBgraRegion(bgra, stride, w, h, nv12, pitch, ow, oh, r);
            Assert.Equal(Full(bgra, stride, w, h, pitch, ow, oh), nv12);
        }
    }

    [Fact]
    public void Region_conversion_clips_and_ignores_empty_regions()
    {
        const int w = 20, h = 10;
        var rng = new Random(5);
        var bgra = Random(w, h, w * 4, rng);
        var nv12 = Full(bgra, w * 4, w, h, w, w, h);
        var before = nv12.ToArray();
        Nv12Converter.FromBgraRegion(bgra, w * 4, w, h, nv12, w, w, h, new PixelRect(5, 5, 0, 3));
        Nv12Converter.FromBgraRegion(bgra, w * 4, w, h, nv12, w, w, h, new PixelRect(30, 2, 4, 4)); // tamamen dışarıda
        Assert.Equal(before, nv12);
        Paint(bgra, w * 4, new PixelRect(16, 6, 4, 4), rng);
        Nv12Converter.FromBgraRegion(bgra, w * 4, w, h, nv12, w, w, h, new PixelRect(16, 6, 100, 100)); // taşan: kırpılır
        Assert.Equal(Full(bgra, w * 4, w, h, w, w, h), nv12);
        Assert.Throws<ArgumentException>(() =>
            Nv12Converter.FromBgraRegion(bgra, w * 4, w, h, new byte[10], w, w, h, new PixelRect(0, 0, 1, 1)));
    }

    [Fact]
    public void Nv12_frame_stages_full_first_then_only_dirty_regions()
    {
        const int w = 130, h = 70, ow = 144, oh = 80;
        var rng = new Random(9);
        var bgra = Random(w, h, w * 4, rng);
        var frame = new Nv12Frame(w, h, ow, oh);
        frame.Stage(bgra, w * 4, [new PixelRect(0, 0, 4, 4)]); // ilk kare: liste olsa da tamamı
        Assert.True(frame.HasFrame);
        Assert.Equal((long)w * h, frame.LastStagedPixels);
        Assert.Equal(Full(bgra, w * 4, w, h, ow, ow, oh), frame.Buffer);

        var r = new PixelRect(64, 0, 64, 64);
        Paint(bgra, w * 4, r, rng);
        frame.Stage(bgra, w * 4, [r]);
        Assert.Equal(64L * 64, frame.LastStagedPixels);
        Assert.Equal(Full(bgra, w * 4, w, h, ow, ow, oh), frame.Buffer);

        frame.Stage(bgra, w * 4, []); // değişiklik yok: tampon aynı kalır
        Assert.Equal(0, frame.LastStagedPixels);
        Assert.Equal(Full(bgra, w * 4, w, h, ow, ow, oh), frame.Buffer);

        frame.Invalidate();
        frame.Stage(bgra, w * 4, []);
        Assert.Equal((long)w * h, frame.LastStagedPixels);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Nv12Frame(5, 4, 5, 4)); // tek genişlik
    }

    [Theory]
    [InlineData(4_000_000, null, 20_000.0, 2)]     // RTT bilinmiyor → alt sınır
    [InlineData(4_000_000, 100L, 0.0, 2)]          // ortalama bilinmiyor → alt sınır
    [InlineData(4_000_000, 1L, 20_000.0, 2)]       // LAN: 500 B / 20 KB → 1 → 2
    [InlineData(4_000_000, 100L, 20_000.0, 3)]     // 50 KB / 20 KB = 2,5 → 3
    [InlineData(4_000_000, 100L, 10_000.0, 5)]     // 50 KB / 10 KB = 5
    [InlineData(20_000_000, 200L, 10_000.0, 8)]    // 500 KB / 10 KB = 50 → 8
    [InlineData(1_000_000, 50L, 100_000.0, 2)]
    public void Flight_window_is_bandwidth_delay_product_over_frame_size(int bitrate, long? rtt, double avg, int expected)
    {
        Assert.Equal(expected, FlightWindow.Compute(bitrate, rtt, avg, 2, 8));
    }

    [Fact]
    public void Flight_window_respects_custom_limits()
    {
        Assert.Equal(4, FlightWindow.Compute(20_000_000, 200, 10_000, 1, 4));
        Assert.Equal(1, FlightWindow.Compute(1_000_000, 1, 10_000, 0, 4)); // alt sınır en az 1
        Assert.Equal(3, FlightWindow.Compute(1_000_000, 1, 10_000, 3, 2)); // üst < alt → alt
    }

    [Fact]
    public void Fps_ceiling_follows_encoder_and_preset()
    {
        long now = 0;
        var q = new AdaptiveQuality(AdaptiveLimits.Default, () => now);
        Assert.Equal(30, q.Fps);
        q.SetFpsCeiling(60); // donanım kodlayıcı: düşürülmemiş kare hızı hemen tavana
        Assert.Equal(60, q.Fps);
        Assert.Equal(60, q.MaxFpsFor(60));

        q.SetPreset(QualityPreset.Fastest);
        Assert.Equal(20, q.Fps);
        Assert.Equal(20, q.MaxFpsFor(60));
        q.SetPreset(QualityPreset.Balanced);
        Assert.Equal(20, q.Fps); // tercih değişince AIMD adım adım artırır
        now += 1000;
        q.OnSent(1, 1000);
        q.OnAck(1);
        Assert.Equal(25, q.Fps);

        q.SetFpsCeiling(30); // JPEG'e düştü: kırpılır
        Assert.Equal(25, q.Fps);
        q.SetFpsCeiling(60); // tıkanıklıkla düşürülmüştü: hemen tavana çıkmaz
        Assert.Equal(25, q.Fps);
        q.SetFpsCeiling(20);
        Assert.Equal(20, q.Fps);
    }
}
