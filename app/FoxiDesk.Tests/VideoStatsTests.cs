using System.Collections.Concurrent;
using System.Text;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Session;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S7 (P1): VIDEO_STATS (0x19) — yalnızca sayılar; biçim, ölçer ve uçtan uca akış.</summary>
public sealed class VideoStatsTests
{
    private static readonly VideoStats Sample = new(true, true, 58, 4321, 9876, 12_345_678, 20_000_000, 3, 1, 5, 4, 37, 26_000);

    [Fact]
    public void Stats_round_trip_is_34_bytes_big_endian()
    {
        var bytes = VideoMessages.EncodeStats(Sample);
        Assert.Equal(ProtocolLimits.VideoStatsBytes, bytes.Length);
        Assert.Equal(1, bytes[0]);
        Assert.Equal(3, bytes[1]);
        Assert.Equal(Sample, VideoMessages.DecodeStats(bytes));
    }

    [Fact]
    public void Stats_unknown_rtt_and_clamping()
    {
        var s = Sample with { RttMs = -1, Fps = 100_000, Skipped = -5, EncodeAvgUs = -1 };
        var d = VideoMessages.DecodeStats(VideoMessages.EncodeStats(s))!;
        Assert.Equal(-1, d.RttMs);
        Assert.Equal(ushort.MaxValue, d.Fps);
        Assert.Equal(0, d.Skipped);
        Assert.Equal(0, d.EncodeAvgUs);
    }

    [Fact]
    public void Stats_decode_rejects_hostile_payloads()
    {
        var ok = VideoMessages.EncodeStats(Sample);
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeStats(ok.AsSpan(0, 33)));
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeStats([]));
        var badFlags = (byte[])ok.Clone();
        badFlags[1] = 0x80;
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeStats(badFlags));
        Assert.Throws<ProtocolException>(() => VideoMessages.DecodeStats(new byte[ProtocolLimits.MaxJsonBytes + 1]));
        // İleri sürüm: yok sayılır; fazladan baytlar (gelecek alanlar) sorun değil.
        var future = (byte[])ok.Clone();
        future[0] = 2;
        Assert.Null(VideoMessages.DecodeStats(future));
        Assert.Equal(Sample, VideoMessages.DecodeStats([.. ok, 1, 2, 3]));
    }

    [Fact]
    public void Hello_stats_cap_is_written_only_when_true()
    {
        var plain = Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleViewer));
        Assert.DoesNotContain("stats", Encoding.UTF8.GetString(plain), StringComparison.OrdinalIgnoreCase);
        Assert.False(Messages.DecodeHello(plain).Stats);
        var with = Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleViewer) with { Stats = true });
        Assert.True(Messages.DecodeHello(with).Stats);
    }

    [Fact]
    public void Meter_reports_per_second_numbers_and_dedups_blocked_slots()
    {
        long now = 0;
        var m = new VideoStatsMeter(() => now);
        Assert.Null(m.Take(false, true, 1, 2, -1)); // pencere başlar
        m.OnEncoded(2000);
        m.OnSent(10_000, keyframe: true, inFlight: 1);
        now = 10;
        m.OnEncoded(4000);
        m.OnSent(30_000, keyframe: false, inFlight: 3);
        m.OnBlocked(33);
        now = 20;
        m.OnBlocked(33); // aynı kare aralığında: sayılmaz
        now = 60;
        m.OnBlocked(33);
        now = 500;
        Assert.Null(m.Take(false, true, 1, 2, -1)); // 1 sn dolmadı
        now = 1000;
        var s = m.Take(true, true, 8_000_000, 4, 25)!;
        Assert.Equal(2, s.Fps);
        Assert.Equal(3000, s.EncodeAvgUs);
        Assert.Equal(4000, s.EncodeMaxUs);
        Assert.Equal(40_000 * 8, s.SentBitrateBps);
        Assert.Equal(2, s.Skipped);
        Assert.Equal(1, s.Keyframes);
        Assert.Equal(3, s.InFlightMax);
        Assert.Equal(20_000, s.AvgFrameBytes);
        Assert.Equal((8_000_000, 4, 25, true), (s.TargetBitrateBps, s.Window, s.RttMs, s.HardwareEncoder));
        now = 2000;
        var empty = m.Take(true, true, 1, 2, -1)!; // sıfırlandı
        Assert.Equal((0, 0, 0), (empty.Fps, empty.SentBitrateBps, empty.Skipped));
    }

    [Fact]
    public async Task Viewer_receives_video_stats_once_per_second()
    {
        var video = new FakeVideoFactory { Hardware = true };
        await using var h = await Harness.StartAsync(FakeConsent.Accept(new Permissions(true, false, false)));
        h.Platform.Video = video;
        await using var v = await h.ConnectAsync(new ViewerOptions { Codecs = [VideoCodecs.H264, VideoCodecs.JpegTiles] });
        var stats = new ConcurrentQueue<VideoStats>();
        v.VideoStatsReceived += stats.Enqueue;
        v.VideoFrameReceived += _ => { };
        _ = v.RunAsync(CancellationToken.None);
        await Wait.UntilAsync(() => stats.Count >= 2, "VIDEO_STATS", 15_000);
        var last = stats.Last();
        Assert.True(last.Video);
        Assert.True(last.HardwareEncoder);
        Assert.True(last.Fps > 0, $"fps {last.Fps}");
        Assert.True(last.SentBitrateBps > 0);
        Assert.True(last.Window >= 2);
    }

    [Fact]
    public async Task Jpeg_session_stats_report_no_video()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(new Permissions(true, false, false)));
        await using var v = await h.ConnectAsync();
        var stats = new ConcurrentQueue<VideoStats>();
        v.VideoStatsReceived += stats.Enqueue;
        _ = v.RunAsync(CancellationToken.None);
        await Wait.UntilAsync(() => !stats.IsEmpty, "VIDEO_STATS", 15_000);
        Assert.All(stats, s => Assert.False(s.Video));
    }
}
