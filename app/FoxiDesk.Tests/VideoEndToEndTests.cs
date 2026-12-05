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
        Assert.True(session.MaxInFlightObserved <= 2);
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
        Assert.Equal(2, session!.MaxInFlightObserved);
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
        var rtt = await measured.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange(rtt, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.NotNull(v.RoundTripTime);
    }
}
