using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Tests;

/// <summary>
/// S7 (P6): viewer boru hattı — ağ iş parçacığı çözücüyü/UI'ı beklemez, tüm kareler çözücüye girer, yalnızca en son
/// kare çizilir, sıra (VIDEO_CONFIG / TILES) korunur.
/// </summary>
public class VideoPipelineTests
{
    private const int W = 128, H = 100;
    private static readonly VideoStreamConfig Cfg = new("h264", W, H, "main", 1_000_000, false);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gerçek çözücü gibi TEK bir çıktı tamponunu yeniden kullanır; her kare tamponu kare numarasıyla doldurur.
    /// <see cref="Gate"/> kapalıyken çözme bekler (yavaş çözücü).
    /// </summary>
    private sealed class ReusingDecoder(int w, int h) : IVideoDecoder
    {
        private readonly byte[] _buf = new byte[w * h * 4];
        public readonly ManualResetEventSlim Gate = new(true);
        public int Calls;
        public readonly List<uint> Order = [];
        public bool IsHardware => false;

        public DecodedVideo? Decode(ReadOnlySpan<byte> annexB, bool keyframe)
        {
            Gate.Wait(Long);
            Interlocked.Increment(ref Calls);
            uint n = BitConverter.ToUInt32(annexB);
            lock (Order) Order.Add(n);
            Array.Fill(_buf, (byte)n);
            return new DecodedVideo(w, h, w * 4, _buf);
        }

        public void Dispose() => Gate.Dispose();
    }

    private sealed class Factory : IVideoDecoderFactory
    {
        public ReusingDecoder? Last;
        public IReadOnlyList<string> Codecs => [VideoCodecs.H264];
        public IVideoDecoder Create(string codec, int width, int height) => Last = new ReusingDecoder(width, height);
    }

    private sealed class Ui
    {
        public readonly LatestFrameBuffer Frames = new();
        public int Scheduled;
        public byte[] Screen = [];
        public int Width, Height, Merged;

        public void Draw()
        {
            Frames.Drain((bgra, w, h, stride, rects, _) =>
            {
                if (w != Width || h != Height) { Screen = new byte[w * h * 4]; (Width, Height) = (w, h); }
                foreach (var r in rects)
                    for (int y = r.Y; y < r.Bottom; y++)
                        bgra.AsSpan(y * stride + r.X * 4, r.Width * 4).CopyTo(Screen.AsSpan(y * w * 4 + r.X * 4));
            }, out _, out int n);
            Merged += n;
        }
    }

    private static VideoFrameUpdate F(uint n, bool key = false) => new(n, key, BitConverter.GetBytes(n));

    private static (VideoPresenter, Factory, Ui, VideoPipeline, ViewerMetrics) Create(Action? onKey = null)
    {
        var f = new Factory();
        var video = new VideoPresenter(f);
        var ui = new Ui();
        var metrics = new ViewerMetrics();
        var p = new VideoPipeline(video, ui.Frames, metrics, onKey ?? (() => { }), _ => Interlocked.Increment(ref ui.Scheduled));
        p.Post(() => video.OnConfig(Cfg));
        return (video, f, ui, p, metrics);
    }

    private static void WaitFor(Func<bool> cond, string what)
    {
        var until = DateTime.UtcNow + Long;
        while (!cond())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException(what);
            Thread.Sleep(5);
        }
    }

    [WindowsFact]
    public void Busy_ui_does_not_block_decoding_and_only_the_latest_frame_is_drawn()
    {
        var (video, f, ui, p, metrics) = Create();
        using var _v = video;
        using var _p = p;
        // UI hiç çizmiyor (meşgul): ağ ve çözme yine de ilerler.
        for (uint i = 1; i <= 20; i++)
            p.EnqueueFrame(F(i, key: i == 1));
        WaitFor(() => p.Decoded == 20, "20 kare çözülmeli");
        Assert.Equal(20, f.Last!.Calls);                        // tüm kareler çözücüye girdi (referans zinciri)
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (uint)i), f.Last.Order);
        Assert.Equal(1, Volatile.Read(ref ui.Scheduled));        // tek çizim planlandı
        ui.Draw();
        Assert.Equal(20, ui.Merged);                             // 19 ara kare çizilmeden birleştirildi
        Assert.All(ui.Screen, b => Assert.Equal(20, b));         // yalnızca en son kare
        var snap = metrics.Take(TimeSpan.FromSeconds(1), null, null, "h264");
        Assert.Equal(19, snap.Dropped);
    }

    [WindowsFact]
    public void Network_thread_waits_only_when_the_decode_queue_is_full()
    {
        var (video, f, ui, p, _) = Create();
        using var _v = video;
        using var _p = p;
        p.Run(() => { }, Long); // yapılandırma uygulandı
        f.Last!.Gate.Reset();   // çözücü takıldı
        int enqueued = 0;
        var net = Task.Run(() =>
        {
            for (uint i = 1; i <= VideoPipeline.QueueCapacity + 3; i++)
            {
                p.EnqueueFrame(F(i, key: i == 1));
                Interlocked.Increment(ref enqueued);
            }
        });
        // 1 kare çözücüde + QueueCapacity sırada; sonrası bekler (bellek/gecikme birikmez).
        WaitFor(() => Volatile.Read(ref enqueued) >= VideoPipeline.QueueCapacity + 1, "sıra dolmalı");
        Thread.Sleep(200);
        Assert.InRange(Volatile.Read(ref enqueued), VideoPipeline.QueueCapacity + 1, VideoPipeline.QueueCapacity + 2);
        Assert.False(net.IsCompleted);
        f.Last.Gate.Set();
        Assert.True(net.Wait(Long));
        WaitFor(() => p.Decoded == VideoPipeline.QueueCapacity + 3, "hepsi çözülmeli");
        ui.Draw();
        Assert.All(ui.Screen, b => Assert.Equal(VideoPipeline.QueueCapacity + 3, b));
    }

    [WindowsFact]
    public void Ordered_jobs_run_after_preceding_frames_and_config_change_repaints_new_size()
    {
        var (video, f, ui, p, _) = Create();
        using var _v = video;
        using var _p = p;
        for (uint i = 1; i <= 5; i++)
            p.EnqueueFrame(F(i, key: i == 1));
        int seen = -1;
        Assert.True(p.Run(() => seen = p.Decoded, Long)); // TILES gibi: önceki kareler çözülmüş olmalı
        Assert.Equal(5, seen);
        ui.Draw();
        Assert.Equal((W, H), (ui.Width, ui.Height));

        p.Post(() => video.OnConfig(Cfg with { Width = 64, Height = 32 }));
        p.EnqueueFrame(F(9, key: true));
        WaitFor(() => p.Decoded == 6, "yeni boyutta kare");
        ui.Draw();
        Assert.Equal((64, 32), (ui.Width, ui.Height));
        Assert.All(ui.Screen, b => Assert.Equal(9, b));
    }

    [WindowsFact]
    public void Decoder_buffer_reuse_does_not_corrupt_change_detection()
    {
        // Çözücü aynı tamponu yeniden kullanır; VideoPresenter önceki kareyi kendi kopyasında tutmalı.
        var (video, _, ui, p, _) = Create();
        using var _v = video;
        using var _p = p;
        p.EnqueueFrame(F(1, key: true));
        WaitFor(() => p.Decoded == 1, "ilk kare");
        ui.Draw();
        p.EnqueueFrame(F(2));
        WaitFor(() => p.Decoded == 2, "ikinci kare");
        ui.Draw();
        Assert.All(ui.Screen, b => Assert.Equal(2, b)); // değişim algılandı ve çizildi
    }

    [WindowsFact]
    public void Disposed_pipeline_ignores_new_work()
    {
        var (video, _, _, p, _) = Create();
        using var _v = video;
        p.Dispose();
        p.EnqueueFrame(F(1, key: true)); // atılır, istisna yok
        Assert.False(p.Run(() => { }, TimeSpan.FromMilliseconds(100)));
        p.Dispose();
    }
}
