using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Tests;

/// <summary>Faz 7: viewer'ın VIDEO_CONFIG/VIDEO_FRAME işleyişi (sahte çözücüyle) ve hibrit kompozisyon.</summary>
public class VideoPresenterTests
{
    /// <summary>Sahte çözücü: veri[0] = 0xEE → hata; aksi hâlde sıradaki hazır kareyi döner.</summary>
    private sealed class FakeDecoder(Queue<byte[]> frames, int w, int h) : IVideoDecoder
    {
        public bool IsHardware => false;
        public bool Disposed;
        public int Calls;

        public DecodedVideo? Decode(ReadOnlySpan<byte> annexB, bool keyframe)
        {
            Calls++;
            if (annexB[0] == 0xEE) throw new VideoCodecException("bozuk");
            return frames.Count == 0 ? null : new DecodedVideo(w, h, w * 4, frames.Dequeue());
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeFactory : IVideoDecoderFactory
    {
        public readonly Queue<byte[]> Frames = new();
        public FakeDecoder? Last;
        public bool Throw;
        public IReadOnlyList<string> Codecs => [VideoCodecs.H264];

        public IVideoDecoder Create(string codec, int width, int height)
        {
            if (Throw) throw new VideoCodecException("yok");
            return Last = new FakeDecoder(Frames, width, height);
        }
    }

    private const int W = 128, H = 100; // 2×2 karo (sağ/alt karolar kısmi)
    private static readonly VideoStreamConfig Cfg = new("h264", W, H, "main", 1_000_000, false);

    private static byte[] Solid(byte v)
    {
        var b = new byte[W * H * 4];
        Array.Fill(b, v);
        return b;
    }

    private static byte[] With(byte[] src, int x, int y, byte v)
    {
        var b = (byte[])src.Clone();
        int o = (y * W + x) * 4;
        b[o] = b[o + 1] = b[o + 2] = v;
        return b;
    }

    private static VideoFrameUpdate F(uint n, bool key = false, byte first = 0) => new(n, key, [first, 0, 0, 1]);

    [WindowsFact]
    public void First_frame_copies_everything_then_only_changed_tiles()
    {
        var f = new FakeFactory();
        using var p = new VideoPresenter(f);
        Assert.True(p.OnConfig(Cfg));
        var a = Solid(50);
        f.Frames.Enqueue(a);
        f.Frames.Enqueue(a);
        f.Frames.Enqueue(With(a, 70, 80, 51)); // sağ-alt karo, küçük fark
        var r1 = p.Decode(F(1, key: true));
        Assert.NotNull(r1.Frame);
        Assert.Equal(4, r1.Rects.Count);
        Assert.Contains(new PixelRect(64, 64, 64, 36), r1.Rects);
        Assert.Empty(p.Decode(F(2)).Rects);
        var r3 = p.Decode(F(3));
        Assert.Equal([new PixelRect(64, 64, 64, 36)], r3.Rects);
        Assert.False(r3.NeedKeyframe);
    }

    [WindowsFact]
    public void Sharp_tiles_survive_small_video_noise_but_not_real_changes()
    {
        var f = new FakeFactory();
        using var p = new VideoPresenter(f);
        p.OnConfig(Cfg);
        var a = Solid(100);
        f.Frames.Enqueue(a);
        p.Decode(F(1, key: true));
        // Host durgun ekranda sol üst iki karoyu (tek yatay dikdörtgen) net JPEG ile gönderdi.
        p.MarkSharp(new TileUpdate(2, W, H, [(new PixelRect(0, 0, 128, 64), [1])]));
        Assert.Equal(2, p.SharpTiles);
        // Kodlayıcı gürültüsü (eşik altı): net karolar korunur.
        var noisy = With(With(a, 5, 5, 110), 70, 10, 90);
        f.Frames.Enqueue(noisy);
        Assert.Empty(p.Decode(F(3)).Rects);
        Assert.Equal(2, p.SharpTiles);
        // Gerçek değişim (yazı): o karo videodan çizilir, net işareti kalkar.
        f.Frames.Enqueue(With(noisy, 10, 10, 255));
        var r = p.Decode(F(4));
        Assert.Equal([new PixelRect(0, 0, 64, 64)], r.Rects);
        Assert.Equal(1, p.SharpTiles);
        // Kısmi kaplama net sayılmaz; başka boyuttaki TILES yok sayılır.
        p.MarkSharp(new TileUpdate(5, W, H, [(new PixelRect(0, 64, 32, 36), [1])]));
        p.MarkSharp(new TileUpdate(6, 64, 64, [(new PixelRect(0, 0, 64, 64), [1])]));
        Assert.Equal(1, p.SharpTiles);
    }

    [WindowsFact]
    public void Decode_error_requests_keyframe_and_skips_p_frames_until_it_arrives()
    {
        var f = new FakeFactory();
        long now = 0;
        using var p = new VideoPresenter(f) { Clock = () => now };
        p.OnConfig(Cfg);
        f.Frames.Enqueue(Solid(1));
        p.Decode(F(1, key: true));
        var err = p.Decode(F(2, first: 0xEE));
        Assert.True(err.NeedKeyframe);
        Assert.Null(err.Frame);
        Assert.Equal(1, p.DecodeErrors);
        int calls = f.Last!.Calls;
        var skipped = p.Decode(F(3));
        Assert.False(skipped.NeedKeyframe); // 1 sn içinde tekrar istenmez
        Assert.Equal(calls, f.Last.Calls);  // P kare çözücüye verilmedi
        now += 1500;
        Assert.True(p.Decode(F(4)).NeedKeyframe); // istek kaybolmuş olabilir: yinele
        f.Frames.Enqueue(Solid(2));
        var key = p.Decode(F(5, key: true));
        Assert.NotNull(key.Frame);
        Assert.False(key.NeedKeyframe);
    }

    [WindowsFact]
    public void New_config_recreates_decoder_and_repaints()
    {
        var f = new FakeFactory();
        using var p = new VideoPresenter(f);
        p.OnConfig(Cfg);
        var first = f.Last!;
        f.Frames.Enqueue(Solid(1));
        p.Decode(F(1, key: true));
        p.OnConfig(Cfg with { Width = 64, Height = 64 });
        Assert.True(first.Disposed);
        f.Frames.Enqueue(new byte[64 * 64 * 4]);
        var r = p.Decode(F(2, key: true));
        Assert.Equal([new PixelRect(0, 0, 64, 64)], r.Rects);
    }

    [WindowsFact]
    public void Missing_decoder_or_bad_output_draws_nothing()
    {
        using var none = new VideoPresenter(null);
        Assert.False(none.OnConfig(Cfg));
        Assert.Null(none.Decode(F(1, key: true)).Frame);

        var f = new FakeFactory { Throw = true };
        using var p = new VideoPresenter(f);
        Assert.False(p.OnConfig(Cfg));
        Assert.Null(p.Decode(F(1, key: true)).Frame);

        // Çözücü yanlış boyut döndürürse çizilmez (sözleşme ihlali).
        var g = new FakeFactory();
        using var q = new VideoPresenter(g);
        q.OnConfig(Cfg);
        g.Frames.Enqueue(new byte[10]);
        Assert.Null(q.Decode(F(1, key: true)).Frame);
    }

    [WindowsFact]
    public void Quality_texts()
    {
        Assert.Equal("38 ms", ViewerText.FormatLatency(TimeSpan.FromMilliseconds(38.4)));
        Assert.Equal("Ölçülüyor…", ViewerText.FormatLatency(null));
        Assert.Equal("H.264 (donanım)", ViewerText.CodecLabel("h264", true));
        Assert.Equal("H.264 (yazılım)", ViewerText.CodecLabel("h264", false));
        Assert.Equal("JPEG", ViewerText.CodecLabel("jpeg-tiles", true));
        Assert.Equal(3, ViewerText.QualityLevel(30, TimeSpan.FromMilliseconds(40)));
        Assert.Equal(2, ViewerText.QualityLevel(30, TimeSpan.FromMilliseconds(300)));
        Assert.Equal(1, ViewerText.QualityLevel(30, TimeSpan.FromMilliseconds(900)));
        Assert.Equal(0, ViewerText.QualityLevel(0, TimeSpan.FromMilliseconds(10)));
    }
}
