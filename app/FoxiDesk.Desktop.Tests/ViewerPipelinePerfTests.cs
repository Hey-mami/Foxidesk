using System.Diagnostics;
using System.Runtime.Versioning;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Windows.Decode;
using FoxiDesk.Windows.Encode;
using Xunit.Abstractions;

namespace FoxiDesk.Desktop.Tests;

/// <summary>
/// S7 (P6) ölçüm: gerçek Media Foundation çözücüyle viewer boru hattı (çözme iş parçacığı → en son kare → "UI")
/// 1080p kaydırmada 1800 kare (30 fps'de 60 sn). Gen2 GC sayısı ve kare başına ayrılan bellek günlüğe yazılır
/// (<c>PERF viewer</c> satırları). Kabul: Gen2 ≤ 2, kare başına ayırma tam kare boyutunun çok altında
/// (önce: her karede 8 MB BGRA dizisi).
/// </summary>
[SupportedOSPlatform("windows8.0")]
public sealed class ViewerPipelinePerfTests(ITestOutputHelper output)
{
    private const int W = 1920, H = 1080;

    /// <summary>Kaydırma benzeri içerik: her karede 64 piksellik yazı bandı değişir (MediaFoundationVideoTests ile aynı desen).</summary>
    private static List<EncodedVideo> EncodeScroll(int frames)
    {
        var factory = new MfVideoEncoderFactory("software");
        using var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(W, H, 8_000_000, 30));
        var screen = new byte[W * H * 4];
        for (int i = 0; i < screen.Length; i += 4) { screen[i] = 200; screen[i + 1] = 190; screen[i + 2] = 180; screen[i + 3] = 255; }
        var list = new List<EncodedVideo>();
        for (int t = 0; t < frames; t++)
        {
            int band = (t * 64) % (H - 64);
            for (int y = band; y < band + 64; y++)
                for (int x = 0; x < W; x++)
                {
                    int o = (y * W + x) * 4;
                    byte v = (byte)(((x / 3 + y + t * 5) % 7) < 2 ? 20 : 235);
                    screen[o] = v; screen[o + 1] = v; screen[o + 2] = v;
                }
            if (enc.Encode(screen, W * 4, forceKeyframe: t == 0) is { } e)
                list.Add(e);
        }
        return list;
    }

    [WindowsFact]
    public void Viewer_pipeline_1080p_scroll_60s_gen2_and_allocations()
    {
        const int total = 1800;
        // Bir GOP kodlanır (ilk kare IDR) ve döngüyle beslenir: her tur IDR ile başladığı için akış geçerlidir.
        var gop = EncodeScroll(60);
        Assert.True(gop.Count >= 50 && gop[0].Keyframe, $"kodlanan {gop.Count}");

        using var video = new VideoPresenter(MfVideoDecoderFactory.Shared);
        var frames = new LatestFrameBuffer();
        var metrics = new ViewerMetrics();
        var screen = new byte[W * H * 4]; // WriteableBitmap yerine (yeniden kullanılır)
        using var wake = new SemaphoreSlim(0);
        int draws = 0;
        using var stop = new CancellationTokenSource();
        var ui = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { await wake.WaitAsync(stop.Token); } catch (OperationCanceledException) { break; }
                if (frames.Drain((bgra, w, h, stride, rects, _) =>
                    {
                        foreach (var r in rects)
                            for (int y = r.Y; y < r.Bottom; y++)
                                bgra.AsSpan(y * stride + r.X * 4, r.Width * 4).CopyTo(screen.AsSpan(y * W * 4 + r.X * 4));
                    }, out _, out _))
                {
                    draws++;
                }
            }
        });
        using var pipeline = new VideoPipeline(video, frames, metrics, () => { }, _ => wake.Release());
        pipeline.Post(() => video.OnConfig(new VideoStreamConfig(VideoCodecs.H264, W, H, "main", 8_000_000, false)));
        Assert.True(pipeline.Run(() => { }, TimeSpan.FromSeconds(10)));
        Assert.True(video.DecoderAvailable);

        // Isınma (ilk ayırmalar: çözücü tamponu, önceki kare, posta kutusu), sonra ölçüm.
        uint no = 0;
        for (int i = 0; i < gop.Count; i++)
            pipeline.EnqueueFrame(new VideoFrameUpdate(++no, gop[i].Keyframe, gop[i].AnnexB));
        Assert.True(pipeline.Run(() => { }, TimeSpan.FromSeconds(60)));

        metrics.Take(TimeSpan.Zero, null, null, "h264"); // ısınma sayaçları sıfırlanır
        GC.Collect();
        GC.WaitForPendingFinalizers();
        int gen2Before = GC.CollectionCount(2);
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        int decodedBefore = pipeline.Decoded;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < total; i++)
        {
            var e = gop[i % gop.Count];
            pipeline.EnqueueFrame(new VideoFrameUpdate(++no, e.Keyframe, e.AnnexB));
        }
        Assert.True(pipeline.Run(() => { }, TimeSpan.FromMinutes(5)));
        sw.Stop();
        int gen2 = GC.CollectionCount(2) - gen2Before;
        long alloc = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
        int decoded = pipeline.Decoded - decodedBefore;
        stop.Cancel();
        ui.Wait(TimeSpan.FromSeconds(10));

        var snap = metrics.Take(sw.Elapsed, null, false, "h264");
        output.WriteLine($"PERF viewer 1080p kaydırma: {total} kare (30 fps'de 60 sn), {decoded} çözüldü, {draws} çizim, " +
                         $"{snap.Dropped} düşen (yalnızca çizim), süre {sw.Elapsed.TotalSeconds:F1} sn");
        output.WriteLine($"PERF viewer çözme ort {snap.DecodeAvgMs:F1} / en çok {snap.DecodeMaxMs:F1} ms, sıra bekleme ort {snap.QueueAvgMs:F1} ms");
        output.WriteLine($"PERF viewer Gen2 GC {gen2}, ayrılan {alloc / (1024 * 1024)} MiB ({alloc / Math.Max(1, total) / 1024} KiB/kare; " +
                         $"tam kare {W * H * 4 / 1024} KiB)");
        Assert.Equal(total, decoded);                       // tüm kareler çözücüye girdi
        Assert.True(draws >= 1);
        Assert.True(gen2 <= 2, $"Gen2 GC {gen2}");
        Assert.True(alloc / total < 256 * 1024, $"kare başına {alloc / total} B ayrıldı");
    }
}
