using System.Buffers.Binary;
using System.Text;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Screen;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Tests;

/// <summary>Faz 7: kodek pazarlığı, video mesajları, NV12 dönüştürücü, AIMD ve RTT (birim testleri).</summary>
public sealed class VideoProtocolTests
{
    // ── Pazarlık ─────────────────────────────────────────────────────────────
    [Fact]
    public void Negotiation_picks_first_viewer_codec_the_host_supports()
    {
        Assert.Equal("h264", VideoMessages.Negotiate(["h264", "jpeg-tiles"], ["h264", "jpeg-tiles"]));
        Assert.Equal("jpeg-tiles", VideoMessages.Negotiate(["h264", "jpeg-tiles"], ["jpeg-tiles"])); // host'ta H.264 yok
        Assert.Equal("jpeg-tiles", VideoMessages.Negotiate(["jpeg-tiles"], ["h264", "jpeg-tiles"])); // eski viewer
        Assert.Equal("jpeg-tiles", VideoMessages.Negotiate(["jpeg-tiles", "h264"], ["h264", "jpeg-tiles"])); // viewer tercihi
        Assert.Equal("jpeg-tiles", VideoMessages.Negotiate(["av1", "jpeg-tiles"], ["h264", "jpeg-tiles"])); // bilinmeyen atlanır
        Assert.Equal("h264", VideoMessages.Negotiate(["h264"], ["h264"]));
        Assert.Null(VideoMessages.Negotiate(["av1"], ["h264", "jpeg-tiles"]));
        Assert.Null(VideoMessages.Negotiate([], ["jpeg-tiles"]));
    }

    [Fact]
    public void Advertised_codecs_always_end_with_jpeg_and_drop_unknown()
    {
        Assert.Equal(["jpeg-tiles"], VideoMessages.AdvertisedCodecs(null));
        Assert.Equal(["h264", "jpeg-tiles"], VideoMessages.AdvertisedCodecs(["h264"]));
        Assert.Equal(["h264", "jpeg-tiles"], VideoMessages.AdvertisedCodecs(["h264", "av1", "h264", "jpeg-tiles"]));
        Assert.Equal(["jpeg-tiles", "h264"], VideoMessages.AdvertisedCodecs(["jpeg-tiles", "h264"]));
        var hello = Messages.DecodeHello(Messages.EncodeHello(HelloMessage.Create("A", "viewer", ["h264"])));
        Assert.Equal(["h264", "jpeg-tiles"], hello.Codecs);
    }

    // ── VIDEO_CONFIG ─────────────────────────────────────────────────────────
    [Fact]
    public void VideoConfig_round_trips()
    {
        var c = new VideoStreamConfig("h264", 1920, 1080, "main", 4_000_000, true);
        var bytes = VideoMessages.EncodeConfig(c);
        Assert.Contains("\"codec\":\"h264\"", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal(c, VideoMessages.DecodeConfig(bytes));
        // "hw" isteğe bağlı (eski/başka host)
        var noHw = VideoMessages.DecodeConfig("""{"codec":"h264","width":2,"height":2,"profile":"baseline","bitrate":1}"""u8);
        Assert.False(noHw.Hardware);
    }

    [Theory]
    [InlineData("""{"codec":"jpeg-tiles","width":10,"height":10,"profile":"main","bitrate":1000}""")]
    [InlineData("""{"codec":"vp9","width":10,"height":10,"profile":"main","bitrate":1000}""")]
    [InlineData("""{"codec":"h264","width":0,"height":10,"profile":"main","bitrate":1000}""")]
    [InlineData("""{"codec":"h264","width":16385,"height":10,"profile":"main","bitrate":1000}""")]
    [InlineData("""{"codec":"h264","width":10,"height":-1,"profile":"main","bitrate":1000}""")]
    [InlineData("""{"codec":"h264","width":10,"height":10,"profile":"extended","bitrate":1000}""")]
    [InlineData("""{"codec":"h264","width":10,"height":10,"profile":"main","bitrate":0}""")]
    [InlineData("""{"codec":"h264","width":10,"height":10,"profile":"main"}""")]
    [InlineData("""{"codec":"h264","height":10,"profile":"main","bitrate":5}""")]
    [InlineData("""{"codec":"h264","width":"10","height":10,"profile":"main","bitrate":5}""")]
    [InlineData("""[]""")]
    [InlineData("""not json""")]
    public void VideoConfig_rejects_invalid(string json) =>
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeConfig(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void VideoConfig_encode_rejects_out_of_range() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VideoMessages.EncodeConfig(new VideoStreamConfig("h264", 20000, 10, "main", 1, false)));

    // ── VIDEO_FRAME ──────────────────────────────────────────────────────────
    [Fact]
    public void VideoFrame_round_trips()
    {
        byte[] nal = [0, 0, 0, 1, 0x65, 1, 2, 3];
        var bytes = VideoMessages.EncodeFrame(7, keyframe: true, nal);
        Assert.Equal(9 + nal.Length, bytes.Length);
        Assert.Equal(7u, BinaryPrimitives.ReadUInt32BigEndian(bytes));
        Assert.Equal(1, bytes[4]);
        Assert.Equal((uint)nal.Length, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5)));
        var f = VideoMessages.DecodeFrame(bytes);
        Assert.Equal(7u, f.FrameNo);
        Assert.True(f.Keyframe);
        Assert.Equal(nal, f.Data);
        Assert.False(VideoMessages.DecodeFrame(VideoMessages.EncodeFrame(8, false, nal)).Keyframe);
    }

    [Fact]
    public void VideoFrame_rejects_invalid()
    {
        var good = VideoMessages.EncodeFrame(1, false, [1, 2, 3]);
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeFrame(good.AsSpan(0, 8)));       // kısa başlık
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeFrame(good.AsSpan(0, 9)));       // len=3, veri yok
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeFrame([.. good, 0]));            // fazla bayt
        var badFlags = (byte[])good.Clone();
        badFlags[4] = 2;
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeFrame(badFlags));
        var zero = new byte[9];
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeFrame(zero));                    // len=0
        var huge = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(5), uint.MaxValue);
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeFrame(huge));
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoMessages.EncodeFrame(1, false, []));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VideoMessages.EncodeFrame(1, false, new byte[ProtocolLimits.MaxVideoFrameBytes + 1]));
        // Sınırda: tam 8 MiB çerçeve
        var max = VideoMessages.EncodeFrame(1, false, new byte[ProtocolLimits.MaxVideoFrameBytes]);
        Assert.Equal(ProtocolLimits.MaxPayload, max.Length);
    }

    [Fact]
    public void Message_codes_are_in_the_performance_range()
    {
        Assert.Equal(0x16, (int)MessageType.VideoConfig);
        Assert.Equal(0x17, (int)MessageType.VideoFrame);
        Assert.Equal(0x18, (int)MessageType.KeyframeReq);
    }

    // ── NV12 ─────────────────────────────────────────────────────────────────
    private static byte[] Pattern(int w, int h, int seed)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                px[o] = (byte)(x * 3 + seed);
                px[o + 1] = (byte)(y * 2 + x + seed);
                px[o + 2] = (byte)(128 + (x - y) / 2);
                px[o + 3] = 255;
            }
        return px;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(100)]
    [InlineData(1921)]
    public void Luma_vector_path_matches_scalar_reference(int width)
    {
        var rnd = new Random(width);
        var row = new byte[width * 4];
        rnd.NextBytes(row);
        var y = new byte[width];
        Nv12Converter.LumaRow(row, y);
        for (int x = 0; x < width; x++)
        {
            int b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
            Assert.Equal((byte)(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16), y[x]);
        }
    }

    [Fact]
    public void Nv12_known_colors()
    {
        // Siyah, beyaz, BT.709 sınırlı aralık: Y 16 / 235, U=V=128.
        var bgra = new byte[2 * 2 * 4 * 2];
        for (int i = 16; i < bgra.Length; i++) bgra[i] = 255; // alt satırlar beyaz
        var nv12 = new byte[Nv12Converter.BufferSize(4, 2)];
        Nv12Converter.FromBgra(bgra, 4 * 4, 4, 2, nv12, 4, 4, 2);
        Assert.Equal([16, 16, 16, 16, 235, 235, 235, 235], nv12[..8]);
        Assert.Equal([128, 128, 128, 128], nv12[8..12]); // gri ortalama: renk yok
        var back = new byte[4 * 2 * 4];
        Nv12Converter.ToBgra(nv12, 4, 2, 4, 2, back, 16);
        Assert.All(back[..16].Where((_, i) => i % 4 != 3), v => Assert.InRange(v, 0, 1));
        Assert.All(back[16..].Where((_, i) => i % 4 != 3), v => Assert.InRange(v, 254, 255));
    }

    [Theory]
    [InlineData(64, 48, 64, 48, 64)]
    [InlineData(33, 17, 34, 18, 48)]   // tek boyut → çifte hizalama + daha geniş satır aralığı
    [InlineData(5, 3, 16, 16, 16)]     // 16'ya hizalama (donanım kodlayıcılar)
    public void Nv12_round_trip_preserves_image(int w, int h, int ow, int oh, int pitch)
    {
        var src = Pattern(w, h, 7);
        var nv12 = new byte[Nv12Converter.BufferSize(pitch, oh)];
        Nv12Converter.FromBgra(src, w * 4, w, h, nv12, pitch, ow, oh);
        // Dolgu: kenar pikselleri tekrarlanır.
        for (int y = 0; y < oh; y++)
            for (int x = w; x < ow; x++)
                Assert.Equal(nv12[y * pitch + w - 1], nv12[y * pitch + x]);
        var back = new byte[w * h * 4];
        Nv12Converter.ToBgra(nv12, pitch, oh, w, h, back, w * 4);
        Assert.True(Psnr(src, back) > 30, $"PSNR {Psnr(src, back):F1}");
    }

    [Fact]
    public void Nv12_validates_sizes()
    {
        var src = new byte[4 * 4 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() => Nv12Converter.FromBgra(src, 16, 4, 4, new byte[100], 4, 3, 4)); // tek
        Assert.Throws<ArgumentOutOfRangeException>(() => Nv12Converter.FromBgra(src, 16, 4, 4, new byte[100], 4, 2, 4)); // küçük
        Assert.Throws<ArgumentException>(() => Nv12Converter.FromBgra(src, 16, 4, 4, new byte[10], 4, 4, 4));
        Assert.Throws<ArgumentException>(() => Nv12Converter.FromBgra(src.AsSpan(0, 20), 16, 4, 4, new byte[24], 4, 4, 4));
        Assert.Throws<ArgumentException>(() => Nv12Converter.ToBgra(new byte[10], 4, 4, 4, 4, new byte[64], 16));
    }

    internal static double Psnr(byte[] a, byte[] b)
    {
        double se = 0;
        long n = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (i % 4 == 3) continue;
            double d = a[i] - b[i];
            se += d * d;
            n++;
        }
        return se == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / (se / n));
    }

    // ── AIMD ─────────────────────────────────────────────────────────────────
    private sealed class FakeClock
    {
        public long Now;
        public long Read() => Now;
    }

    [Fact]
    public void Aimd_increases_additively_while_acks_are_fast()
    {
        var clock = new FakeClock();
        var q = new AdaptiveQuality(null, clock.Read);
        Assert.Equal(4_000_000, q.BitrateBps);
        Assert.Equal(30, q.Fps);
        Assert.Equal(70, q.JpegQuality);
        uint n = 0;
        for (int i = 0; i < 40; i++)
        {
            q.OnSent(++n, 20_000);
            clock.Now += 30;           // 30 ms gecikme: taban
            q.OnAck(n);
            clock.Now += 70;
        }
        // 4 sn: ~4 artış (+1 Mbit/sn her saniye), üst sınırlar
        Assert.InRange(q.BitrateBps, 7_000_000, 8_000_000);
        Assert.Equal(85, q.JpegQuality);
        Assert.Equal(30, q.Fps);
        Assert.Equal(30, q.BaseDelayMs);
        Assert.Equal(0, q.Decreases);
        for (int i = 0; i < 400; i++)
        {
            q.OnSent(++n, 20_000);
            clock.Now += 30;
            q.OnAck(n);
            clock.Now += 70;
        }
        Assert.Equal(20_000_000, q.BitrateBps); // üst sınır
    }

    [Fact]
    public void Aimd_halves_on_queueing_delay_and_respects_floors()
    {
        var clock = new FakeClock();
        var q = new AdaptiveQuality(null, clock.Read);
        q.OnSent(1, 1000);
        clock.Now += 20;
        q.OnAck(1); // taban 20 ms
        q.OnSent(2, 1000);
        clock.Now += 600; // kuyruk gecikmesi ~580 ms
        q.OnAck(2);
        Assert.Equal(2_000_000, q.BitrateBps);
        Assert.Equal(20, q.Fps);
        Assert.Equal(60, q.JpegQuality);
        Assert.Equal(1, q.Decreases);

        // Art arda tıkanıklık: en fazla 500 ms'de bir azaltma; alt sınırlar.
        uint n = 2;
        for (int i = 0; i < 20; i++)
        {
            q.OnSent(++n, 1000);
            clock.Now += 700;
            q.OnAck(n);
        }
        Assert.Equal(1_000_000, q.BitrateBps);
        Assert.Equal(5, q.Fps);
        Assert.Equal(40, q.JpegQuality);
        // Azaltmadan sonra 2 sn artış yok.
        q.OnSent(++n, 1000);
        clock.Now += 20;
        q.OnAck(n);
        Assert.Equal(1_000_000, q.BitrateBps);
    }

    [Fact]
    public void Aimd_large_frame_serialization_is_not_congestion()
    {
        var clock = new FakeClock();
        var q = new AdaptiveQuality(null, clock.Read);
        q.OnSent(1, 1000);
        clock.Now += 20;
        q.OnAck(1);
        // 4 Mbit/sn'de 250 KB'lık anahtar kare ≈ 500 ms aktarım: beklenen, tıkanıklık değil.
        q.OnSent(2, 250_000);
        clock.Now += 560;
        q.OnAck(2);
        Assert.Equal(0, q.Decreases);
    }

    [Fact]
    public void Aimd_stall_without_ack_is_congestion()
    {
        var clock = new FakeClock();
        var q = new AdaptiveQuality(null, clock.Read);
        q.OnSent(1, 1000);
        clock.Now += 900;
        q.Tick();
        Assert.Equal(0, q.Decreases);
        Assert.Equal(900, q.OldestInFlightMs());
        clock.Now += 200;
        q.Tick();
        Assert.Equal(1, q.Decreases);
        Assert.Equal(2_000_000, q.BitrateBps);
    }

    [Fact]
    public void Aimd_cumulative_ack_and_throughput()
    {
        var clock = new FakeClock();
        var q = new AdaptiveQuality(null, clock.Read);
        for (uint i = 1; i <= 10; i++)
            q.OnSent(i, 125_000); // 10 × 1 Mbit
        clock.Now += 1000;
        q.OnAck(10);
        Assert.Equal(0, q.OldestInFlightMs());
        Assert.InRange(q.ThroughputBps, 9_000_000, 11_000_000);
        q.OnAck(3); // eski/yinelenen ACK zararsız
    }

    [Fact]
    public void Aimd_ping_rtt_lowers_base()
    {
        var clock = new FakeClock();
        var q = new AdaptiveQuality(null, clock.Read);
        q.OnRtt(TimeSpan.FromMilliseconds(12));
        Assert.Equal(12, q.BaseDelayMs);
    }

    // ── RTT ──────────────────────────────────────────────────────────────────
    [Fact]
    public void Rtt_measured_with_monotonic_clock_and_unknown_pong_ignored()
    {
        var clock = new FakeClock { Now = 1000 };
        var rtt = new RttTracker(clock.Read);
        Assert.Null(rtt.Last);
        rtt.OnPingSent(111);
        clock.Now += 40;
        Assert.False(rtt.TryOnPong(999, out _)); // bizim değil
        Assert.True(rtt.TryOnPong(111, out var m));
        Assert.Equal(TimeSpan.FromMilliseconds(40), m);
        Assert.False(rtt.TryOnPong(111, out _)); // aynı PONG iki kez sayılmaz
        rtt.OnPingSent(222);
        clock.Now += 80;
        Assert.True(rtt.TryOnPong(222, out m));
        Assert.Equal(TimeSpan.FromMilliseconds(80), rtt.Last);
        Assert.Equal(TimeSpan.FromMilliseconds(50), rtt.Smoothed); // 40·¾ + 80·¼
        // Kararlılık: RTT birkaç PING aralığını aşsa da (PONG kuyrukta gecikti) ölçülür; yalnızca hatırlanandan eskisi düşer.
        rtt.OnPingSent(333);
        for (int i = 0; i < RttTracker.Remember - 1; i++)
        {
            clock.Now += 200;
            rtt.OnPingSent(1000UL + (ulong)i);
        }
        Assert.True(rtt.TryOnPong(333, out m));
        Assert.Equal(TimeSpan.FromMilliseconds(200 * (RttTracker.Remember - 1)), m);
        rtt.OnPingSent(444);
        for (int i = 0; i < RttTracker.Remember; i++)
            rtt.OnPingSent(2000UL + (ulong)i);
        Assert.False(rtt.TryOnPong(444, out _)); // hatırlanandan eski
        Assert.Equal((3 + 2 * RttTracker.Remember, 3, 3), rtt.Counters);
        // Saat 0'dan başlasa da çalışır.
        var zero = new RttTracker(() => 0);
        zero.OnPingSent(0);
        Assert.True(zero.TryOnPong(0, out var z));
        Assert.Equal(TimeSpan.Zero, z);
    }
}
