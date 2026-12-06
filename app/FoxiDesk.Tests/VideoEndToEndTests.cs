using System.Collections.Concurrent;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Session;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>Faz 7: sahte relay üzerinden uçtan uca video akışı (sahte kodlayıcı/çözücü çifti).</summary>
public sealed class VideoEndToEndTests
{
    private static readonly Permissions ViewOnly = new(true, false, false);
    private static readonly ViewerOptions H264 = new() { Codecs = [VideoCodecs.H264, VideoCodecs.JpegTiles] };

    private static readonly Timings Fast = TestTimings.Fast with
    {
        HybridRefreshDelay = TimeSpan.FromMilliseconds(200),
        KeyframeMinInterval = TimeSpan.FromMilliseconds(50),
    };

    /// <summary>Viewer tarafı: video olaylarını kaydeder ve sahte çözücüyle çözer (hata → KEYFRAME_REQ).</summary>
    private sealed class VideoViewer
    {
        public VideoViewer(ViewerSession s)
        {
            Session = s;
            s.ConsentReceived += c => Consent.TrySetResult(c);
            s.Closed += r => Closed.TrySetResult(r);
            s.VideoConfigReceived += c =>
            {
                Configs.Enqueue(c);
                Decoder = new FakeVideoDecoder(c.Width, c.Height);
            };
            s.VideoFrameReceived += f =>
            {
                Frames.Enqueue(f);
                OnFrame?.Invoke(f);
                try
                {
                    Decoder!.Decode(f.Data, f.Keyframe);
                }
                catch (VideoCodecException)
                {
                    Interlocked.Increment(ref DecodeErrors);
                    _ = s.RequestKeyframeAsync().AsTask();
                }
            };
            s.TilesReceived += t => Tiles.Enqueue(t);
        }

        public ViewerSession Session { get; }
        public FakeVideoDecoder? Decoder;
        public int DecodeErrors;
        public Action<VideoFrameUpdate>? OnFrame;
        public TaskCompletionSource<ConsentResult> Consent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<VideoStreamConfig> Configs { get; } = new();
        public ConcurrentQueue<VideoFrameUpdate> Frames { get; } = new();
        public ConcurrentQueue<TileUpdate> Tiles { get; } = new();

        public VideoViewer Start()
        {
            _ = Session.RunAsync(CancellationToken.None);
            return this;
        }
    }

    private static async Task<Harness> StartHost(FakeVideoFactory? video, Timings? timings = null)
    {
        var h = await Harness.StartAsync(FakeConsent.Accept(ViewOnly), timings ?? Fast);
        h.Platform.Video = video;
        return h;
    }

    [Fact]
    public async Task H264_is_negotiated_and_streams_keyframe_first()
    {
        var video = new FakeVideoFactory { Hardware = true };
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        Assert.Equal(["h264", "jpeg-tiles"], v.LocalCodecs);
        Assert.Equal(["h264", "jpeg-tiles"], v.PeerCodecs);
        var rec = new VideoViewer(v).Start();

        await Wait.UntilAsync(() => rec.Frames.Count >= 10, "video frames");
        var cfg = Assert.Single(rec.Configs);
        Assert.Equal(new VideoStreamConfig("h264", 256, 192, "main", 4_000_000, true), cfg);
        Assert.Equal("h264", v.Codec);
        Assert.Equal(cfg, v.VideoConfig);
        Assert.True(rec.Frames.First().Keyframe);
        Assert.Equal(0, rec.DecodeErrors); // P-kare zinciri kopmadı (ara kareler kodlanmadan atlanır)
        Assert.True(rec.Decoder!.Decoded >= 10);
        var settings = Assert.Single(video.Created);
        Assert.Equal((256, 192), (settings.Width, settings.Height));
        // Kare numaraları TILES ile ortak sayaçtan, artan.
        var nos = rec.Frames.Select(f => f.FrameNo).ToArray();
        Assert.Equal(nos.Order(), nos);
        Assert.True(h.Sessions.TryPeek(out var session));
        Assert.Equal("h264", session!.NegotiatedCodec);
        Assert.InRange(session.MaxInFlightObserved, 1, Timings.Default.MaxUnackedFrames);
        // S7 (P4): kesintisiz akışta tek anahtar kare (başlangıç); GOP sonsuz.
        Assert.Equal(1, rec.Frames.Count(f => f.Keyframe));
        // S7 (P7): kodlayıcıya yalnızca değişen bölgeler hazırlandı ve kopyası her seferinde ekranla aynıydı.
        Assert.Equal(0, video.StageMismatches);
        Assert.True(video.StagedPixels < (long)video.StageCount * 256 * 192 / 2,
            $"artımlı hazırlık bekleniyordu: {video.StagedPixels} piksel / {video.StageCount} hazırlık");
    }

    [Fact]
    public async Task Two_viewers_h264_and_jpeg_share_capture_with_own_encoders()
    {
        // S5-4: yakalama ortak, kodlama oturum başına: biri H.264 (kendi kodlayıcısı), diğeri JPEG karolar.
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v1 = await h.ConnectAsync(H264);
        using var otherId = FoxiDesk.Core.Identity.SoftwareDeviceIdentity.CreateEphemeral();
        await using var v2 = await ViewerConnector.ConnectAsync(h.Relay.Endpoint, otherId, h.HostId, "Veli",
            new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None);
        var r1 = new VideoViewer(v1).Start();
        var r2 = new VideoViewer(v2).Start();
        await Wait.UntilAsync(() => r1.Frames.Count >= 5 && r2.Tiles.Count >= 5, "iki akış");
        Assert.True(r1.Frames.First().Keyframe);
        Assert.Equal(0, r1.DecodeErrors);
        Assert.Empty(r2.Frames);
        Assert.Single(video.Created); // yalnızca H.264 isteyen oturum kodlayıcı açtı
        Assert.Equal(1, h.Platform.CapturersCreated);
        Assert.Equal("h264", v1.Codec);
        Assert.Equal("jpeg-tiles", v2.Codec);
    }

    [Fact]
    public async Task Host_without_encoder_falls_back_to_jpeg_tiles()
    {
        await using var h = await StartHost(null);
        await using var v = await h.ConnectAsync(H264);
        Assert.Equal(["jpeg-tiles"], v.PeerCodecs);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles");
        Assert.Empty(rec.Configs);
        Assert.Empty(rec.Frames);
        Assert.Equal("jpeg-tiles", v.Codec);
        Assert.Null(v.VideoConfig);
        await v.RequestKeyframeAsync(); // video yokken hiçbir şey yapmaz
    }

    [Fact]
    public async Task Old_viewer_gets_jpeg_tiles_from_h264_capable_host()
    {
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(); // varsayılan seçenekler: yalnızca jpeg-tiles
        Assert.Equal(["jpeg-tiles"], v.LocalCodecs);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles");
        Assert.Empty(rec.Frames);
        Assert.Empty(video.Created);
        Assert.True(h.Sessions.TryPeek(out var session));
        Assert.Equal("jpeg-tiles", session!.NegotiatedCodec);
    }

    [Fact]
    public async Task Viewer_preferring_jpeg_gets_jpeg()
    {
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(new ViewerOptions { Codecs = ["jpeg-tiles", "h264"] });
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles");
        Assert.Empty(rec.Frames);
        Assert.Empty(video.Created);
    }

    [Fact]
    public async Task Encoder_create_failure_falls_back_to_full_screen_tiles()
    {
        var video = new FakeVideoFactory { ThrowOnCreate = true };
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "tiles");
        var first = rec.Tiles.First();
        Assert.Equal(256 * 192, first.Tiles.Sum(t => t.Rect.Width * t.Rect.Height));
        Assert.Empty(rec.Configs);
        Assert.True(h.Sessions.TryPeek(out var session));
        Assert.True(session!.VideoFellBack);
    }

    [Fact]
    public async Task Encoder_failure_mid_session_falls_back_and_session_survives()
    {
        var video = new FakeVideoFactory { ThrowOnEncodeAfter = 5 };
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 5 && rec.Tiles.Count >= 3, "video then tiles");
        Assert.Equal(5, rec.Frames.Count);
        Assert.Contains(rec.Tiles, t => t.Tiles.Sum(x => x.Rect.Width * x.Rect.Height) == 256 * 192);
        Assert.Equal(1, video.Disposed);
        Assert.False(rec.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Keyframe_request_produces_keyframe()
    {
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 5, "frames");
        int keysBefore = rec.Frames.Count(f => f.Keyframe);

        await v.RequestKeyframeAsync();
        await Wait.UntilAsync(() => rec.Frames.Count(f => f.Keyframe) > keysBefore, "requested keyframe");
    }

    [Fact]
    public async Task Decode_error_requests_keyframe_and_stream_recovers()
    {
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 3, "frames");
        rec.Decoder!.FailNext = true;
        await Wait.UntilAsync(() => rec.DecodeErrors >= 1, "decode error");
        int decodedAfterError = rec.Decoder.Decoded;
        // Anahtar kare gelene kadar P kareler çözülemez; sonra akış düzelir.
        await Wait.UntilAsync(() => rec.Decoder.Decoded > decodedAfterError + 3, "recovered");
        Assert.True(rec.Frames.Count(f => f.Keyframe) >= 2);
    }

    [Fact]
    public async Task Backpressure_drops_intermediate_frames_without_breaking_the_chain()
    {
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v);
        rec.OnFrame = _ => Thread.Sleep(100); // yavaş çözücü
        rec.Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 8, "frames", 20_000);
        Assert.True(h.Sessions.TryPeek(out var session));
        // S7 (P5): yerelde kareler küçük olduğundan pencere 8'e çıkabilir; yavaş viewer'da alt sınırın (2) üstüne yalnızca
        // en eski onaysız kare taban RTT + 50 ms'den gençken çıkılır (gecikme: Slow_decoder_does_not_accumulate_latency…).
        Assert.InRange(session!.MaxInFlightObserved, 2, Timings.Default.MaxUnackedFrames);
        // Yakalanan karelerin çoğu kodlanmadı (atlandı) ama zincir sağlam.
        Assert.True(h.Platform.FramesCaptured > video.EncodeCount * 2,
            $"captured={h.Platform.FramesCaptured} encoded={video.EncodeCount}");
        Assert.Equal(0, rec.DecodeErrors);
    }

    [Fact]
    public async Task Static_screen_gets_hybrid_sharp_tiles_over_video()
    {
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 3, "frames");
        h.Platform.AutoChange = false; // ekran durdu
        await Wait.UntilAsync(() => rec.Tiles.Sum(t => t.Tiles.Sum(x => x.Rect.Width * x.Rect.Height)) >= 256 * 192,
            "hybrid refresh covers the screen");
        Assert.True(h.Sessions.TryPeek(out var session));
        // Sayaç gönderimden sonra artar: viewer karoları sayaçtan önce görebilir.
        await Wait.UntilAsync(() => session!.HybridRefreshesSent >= 1, "hybrid counter");
        // Yenileme video karesinden SONRA gelir ve aynı sayaçtan numara alır.
        Assert.True(rec.Tiles.First().FrameNo > rec.Frames.First().FrameNo);
        int framesAfter = rec.Frames.Count;
        int tilesAfter = rec.Tiles.Count;
        await Task.Delay(500);
        Assert.Equal(framesAfter, rec.Frames.Count); // durgun ekran: video kodlanmaz
        Assert.Equal(tilesAfter, rec.Tiles.Count);   // her bölge bir kez netleştirilir
    }

    [Fact]
    public async Task Monitor_switch_restarts_with_new_config_and_keyframe()
    {
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 3, "frames");
        await v.SelectMonitorAsync(1);
        await Wait.UntilAsync(() => rec.Configs.Count >= 2, "second config");
        Assert.Equal((128, 64), (rec.Configs.Last().Width, rec.Configs.Last().Height));
        await Wait.UntilAsync(() => rec.Frames.Any(f => f.Keyframe && f.FrameNo > 3), "keyframe after switch");
        Assert.Equal(0, rec.DecodeErrors);
    }

    [Fact]
    public async Task Viewer_measures_round_trip_time()
    {
        await using var h = await StartHost(null);
        await using var v = await h.ConnectAsync(H264);
        var measured = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        v.RoundTripMeasured += rtt => measured.TrySetResult(rtt);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => measured.Task.IsCompleted, "RTT ölçümü",
            () => $"PING/PONG {v.RttCounters}, kapandı: {(rec.Closed.Task.IsCompleted ? rec.Closed.Task.Result : "hayır")}, " +
                  $"karo {rec.Tiles.Count}");
        var rtt = await measured.Task;
        Assert.InRange(rtt, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.NotNull(v.RoundTripTime);
    }

    // ── S7 (P4/P5/P7) ────────────────────────────────────────────────────────

    [Fact]
    public async Task Slow_decoder_does_not_accumulate_latency_or_frames()
    {
        // S7 (P5): erken ACK + uyarlanır pencere yavaş çözücüde gecikme/bellek biriktirmemeli: kodlama → işleyici süresi
        // sınırlı kalır ve büyümez, host'un gönderip viewer'ın henüz işlemediği kare sayısı pencereyi aşmaz.
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var latencies = new ConcurrentQueue<double>();
        int maxQueued = 0;
        var rec = new VideoViewer(v);
        rec.OnFrame = f =>
        {
            uint seq = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(f.Data.AsSpan(5));
            if (video.EncodedAt.TryGetValue(seq, out long at))
                latencies.Enqueue(System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            if (h.Sessions.TryPeek(out var hs))
                maxQueued = Math.Max(maxQueued, (int)(hs.LastSentFrameNo - f.FrameNo));
            Thread.Sleep(100); // yavaş çözücü
        };
        rec.Start();
        await Wait.UntilAsync(() => latencies.Count >= 16, "frames", 30_000);
        var l = latencies.ToArray();
        double early = l.Skip(3).Take(5).Max(), late = l.Skip(11).Take(5).Max();
        // 2 kare uçuşta + 100 ms çözme ≈ 100–250 ms; pencere 8 dolsaydı ~800 ms'ye birikirdi.
        Assert.True(late < 600, $"gecikme birikti: {string.Join(", ", l.Select(x => x.ToString("F0")))}");
        Assert.True(late < early + 200, $"gecikme büyüyor: erken {early:F0} ms, geç {late:F0} ms");
        Assert.InRange(maxQueued, 0, Timings.Default.MaxUnackedFrames);
        Assert.Equal(0, rec.DecodeErrors);
    }

    [Fact]
    public async Task Window_grows_with_round_trip_time_and_keeps_frame_rate()
    {
        // S7 (P5): 200 ms RTT'de sabit 2 karelik pencere en çok ~10 fps verirdi; bant × RTT / kare boyutu penceresiyle
        // (≤ 8) yazılım tavanı olan 30 fps'e yaklaşılır. Yalnızca pencereyi sınamak için AIMD sabitlenir (fps 30, tıkanıklık
        // eşikleri yüksek) ve kuyruk yaşı kapısı devre dışı (pay 10 sn; kapı Slow_decoder_… testinde sınanır).
        // Kararlılık: Windows CI'da (3 test süreci, 4 çekirdek) süreç 300 ms'ye varan takılmalar yaşıyor (StallWatch); o
        // zaman gerçek RTT de büyür ve hiçbir pencere 2 sn'de 30 kare veremez. Bu yüzden ölçüt ölçülen gecikmeye göre:
        // sabit 2 karelik pencerenin aynı gecikmede verebileceğinin en az iki katı (normal koşulda bu da 30 kare demektir).
        var video = new FakeVideoFactory { Padding = 2000 };
        var timings = Fast with
        {
            QueueDelaySlack = TimeSpan.FromSeconds(10),
            Adaptive = AdaptiveLimits.Default with
            {
                MinFps = 30,
                CongestionDelay = TimeSpan.FromSeconds(5),
                StallTimeout = TimeSpan.FromSeconds(5),
            },
        };
        await using var h = await StartHost(video, timings);
        h.Relay.ForwardDelay = TimeSpan.FromMilliseconds(100);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 15, "warm-up frames", 20_000);
        // Tanı: ölçüm penceresinde karelerin geliş zamanları (250 ms'lik dilimler).
        var arrivals = new ConcurrentQueue<long>();
        var latencies = new ConcurrentQueue<double>(); // kodlama → viewer'a varış (tek yön), ms
        rec.OnFrame = f =>
        {
            arrivals.Enqueue(Environment.TickCount64);
            uint seq = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(f.Data.AsSpan(5));
            if (video.EncodedAt.TryGetValue(seq, out long at))
                latencies.Enqueue(System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds);
        };
        long start = Environment.TickCount64;
        int before = rec.Frames.Count;
        await Task.Delay(2000);
        int frames = rec.Frames.Count - before;
        long span = Environment.TickCount64 - start;
        Assert.True(h.Sessions.TryPeek(out var session));
        var a = arrivals.ToArray();
        var slices = string.Join(",", Enumerable.Range(0, 8).Select(i => a.Count(t => t - start >= i * 250 && t - start < (i + 1) * 250)));
        long maxGap = a.Length < 2 ? -1 : a.Zip(a.Skip(1), (x, y) => y - x).Max();
        // RTT ≈ 2 × tek yön gecikmesi; 2 karelik pencere RTT başına en çok 2 kare verir → span / tek yön.
        double oneWay = latencies.IsEmpty ? 100 : Math.Max(100, latencies.Average());
        double twoFrameWindow = span / oneWay;
        int required = (int)Math.Min(30, Math.Ceiling(2 * twoFrameWindow));
        Assert.True(frames >= required, $"2 sn'de {frames} kare, gereken {required} (tek yön ort. {oneWay:F0} ms; " +
                                  $"pencere {session!.LastWindow}, uçuşta en çok {session.MaxInFlightObserved}; " +
                                  $"ölçüm {span} ms, dilimler [{slices}], en uzun ara {maxGap} ms, taban RTT {session.Adaptive.BaseDelayMs} ms, " +
                                  $"son ACK gecikmesi {session.Adaptive.LastAckDelayMs} ms, fps {session.Adaptive.Fps}) {StallWatch.Report(5000)}");
        Assert.InRange(session!.MaxInFlightObserved, 3, Timings.Default.MaxUnackedFrames);
        Assert.Equal(0, rec.DecodeErrors);
    }

    [Fact]
    public async Task Stall_does_not_trigger_keyframe()
    {
        // S7 (P4): eskiden ≥ 1 sn geri basınçtan sonra anahtar kare gönderilirdi (bant patlaması). Artık yalnızca başlangıçta
        // ve istek üzerine.
        var video = new FakeVideoFactory();
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        int n = 0;
        var rec = new VideoViewer(v);
        rec.OnFrame = _ =>
        {
            if (Interlocked.Increment(ref n) == 3)
                Thread.Sleep(1500); // takılma
        };
        rec.Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 12, "frames after stall", 20_000);
        Assert.Equal(1, rec.Frames.Count(f => f.Keyframe));
        Assert.Equal(0, rec.DecodeErrors);
        Assert.True(h.Sessions.TryPeek(out var session));
        Assert.Equal(1, session!.KeyframesSent);
    }

    [Theory]
    [InlineData(true, 60)]
    [InlineData(false, 30)]
    public async Task Frame_rate_ceiling_depends_on_encoder(bool hardware, int expected)
    {
        // S7 (P7): donanım kodlayıcıda 60, yazılımda 30 fps tavanı; kodlayıcıya 60 bildirilir (yazılım kendisi kırpar).
        var video = new FakeVideoFactory { Hardware = hardware };
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 3, "frames");
        Assert.True(h.Sessions.TryPeek(out var session));
        Assert.Equal(expected, session!.Adaptive.Fps);
        Assert.Equal(60, Assert.Single(video.Created).Fps);
    }

    [Fact]
    public async Task Jpeg_session_keeps_30_fps_ceiling()
    {
        await using var h = await StartHost(null);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles");
        Assert.True(h.Sessions.TryPeek(out var session));
        Assert.Equal(30, session!.Adaptive.Fps);
    }

    [Fact]
    public async Task Slow_encoding_happens_outside_the_screen_lock()
    {
        // S7 (P7): kodlama ortak ekran kilidi dışında. Kilit altında 150 ms kodlansaydı yakalayıcı (yazma kilidi) her
        // kodlamada beklerdi: saniyede ~7 kare. Kilit dışında yakalama hızı (~5 ms) sürer.
        var video = new FakeVideoFactory { EncodeDelay = TimeSpan.FromMilliseconds(150) };
        await using var h = await StartHost(video);
        await using var v = await h.ConnectAsync(H264);
        var rec = new VideoViewer(v).Start();
        await Wait.UntilAsync(() => rec.Frames.Count >= 2, "frames");
        int capturedBefore = h.Platform.FramesCaptured, encodedBefore = video.EncodeCount;
        await Task.Delay(1000);
        int captured = h.Platform.FramesCaptured - capturedBefore, encoded = video.EncodeCount - encodedBefore;
        Assert.True(captured >= 25 && captured > encoded * 3, $"yakalanan {captured}, kodlanan {encoded} (1 sn)");
        Assert.Equal(0, video.StageMismatches);
        Assert.Equal(0, rec.DecodeErrors);
    }
}
