using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

public sealed class EndToEndTests
{
    private static readonly Permissions All = new(true, true, true);
    private static readonly Permissions ViewOnly = new(true, false, false);

    [Fact]
    public async Task Host_registers_and_gets_relay_assigned_id()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Reject());
        Assert.Equal(h.HostId, h.Agent.Id);
        Assert.Matches("^[1-9][0-9]{8}$", h.Agent.Id);
        await Wait.UntilAsync(() => h.Agent.Status == HostAgentStatus.Online, "online");
        Assert.Equal(1, h.Relay.Registrations);
    }

    [Fact]
    public async Task Host_reconnects_after_control_connection_drops_and_keeps_id()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Reject());
        int idEvents = 0;
        h.Agent.IdAssigned += _ => Interlocked.Increment(ref idEvents);
        await Wait.UntilAsync(() => h.Relay.IsHostOnline(h.HostId), "registered");

        h.Relay.DropHosts();
        await Wait.UntilAsync(() => h.Relay.Registrations >= 2 && h.Relay.IsHostOnline(h.HostId), "re-registered");
        await Wait.UntilAsync(() => h.Agent.Status == HostAgentStatus.Online, "online again");
        Assert.Contains(HostAgentStatus.Reconnecting, h.Statuses);
        Assert.Equal(0, idEvents); // ID değişmedi
    }

    [Fact]
    public async Task Rejected_consent_closes_viewer_with_reason_and_audits()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Reject());
        await using var v = await h.ConnectAsync("Ali");
        var rec = new ViewerRecorder(v).Start();

        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(consent.Accepted);
        Assert.Equal(Permissions.None, consent.Permissions);
        Assert.Equal("rejected", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(v.Permissions);

        await Wait.UntilAsync(() => h.Audit.Names.Contains("reject"), "reject audit");
        Assert.Contains("request", h.Audit.Names);
        Assert.DoesNotContain("start", h.Audit.Names);
        Assert.Empty(h.Started);
        var req = Assert.Single(((FakeConsent)h.Platform.Consent).Requests);
        Assert.Equal("Ali", req.PeerName);
        Assert.Equal(Hex.Lower(h.ViewerIdentity.SpkiSha256), req.PeerFingerprintHex);
        Assert.Equal(v.SecurityCode, req.SecurityCode);
    }

    [Fact]
    public async Task Consent_timeout_rejects()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Never());
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(consent.Accepted);
        Assert.Equal("timeout", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Accepted_session_streams_screen_with_matching_security_codes()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(ViewOnly));
        await using var v = await h.ConnectAsync("Ali");
        var rec = new ViewerRecorder(v).Start();

        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(consent.Accepted);
        Assert.Equal(ViewOnly, v.Permissions);
        Assert.Equal("HostPC", v.PeerName);
        Assert.Equal(Hex.Lower(h.HostIdentity.SpkiSha256), v.PeerFingerprintHex);

        await Wait.UntilAsync(() => !h.Started.IsEmpty, "session started");
        h.Started.TryPeek(out var info);
        Assert.Equal(v.SecurityCode, info!.SecurityCode);
        Assert.Equal(SecurityCode.Compute(h.HostIdentity.SpkiSha256, h.ViewerIdentity.SpkiSha256), v.SecurityCode);
        Assert.Equal("Ali", info.PeerName);
        Assert.Equal(Hex.Lower(h.ViewerIdentity.SpkiSha256), info.PeerFingerprintHex);
        Assert.Equal(HostAgentStatus.InSession, h.Agent.Status);

        await Wait.UntilAsync(() => rec.Tiles.Count >= 5, "tiles");
        var si = Assert.Single(rec.ScreenInfos);
        Assert.Equal(2, si.Monitors.Count);
        Assert.Equal(0, si.Active);

        var tiles = rec.Tiles.ToArray();
        Assert.Equal(1u, tiles[0].FrameNo);
        Assert.Equal(256, tiles[0].ScreenWidth);
        Assert.Equal(192, tiles[0].ScreenHeight);
        Assert.Equal(256 * 192, tiles[0].Tiles.Sum(t => t.Rect.Width * t.Rect.Height)); // ilk kare tam ekran
        for (int i = 1; i < tiles.Length; i++)
            Assert.Equal(tiles[i - 1].FrameNo + 1, tiles[i].FrameNo);
        Assert.NotEmpty(rec.Cursors);
        Assert.NotNull(rec.Cursors.First().Shape);

        // Viewer görüntüsü host görüntüsünü yeniden kurabilmeli: değişimi durdur, birikeni al, karşılaştır.
        h.Platform.AutoChange = false;
        await Task.Delay(300);
        var screen = new byte[256 * 192 * 4];
        foreach (var update in rec.Tiles)
            Apply(screen, 256, update);
        Assert.Equal(h.Platform.LastCapturer!.Snapshot(), screen);
    }

    [Fact]
    public async Task Backpressure_keeps_window_small_for_slow_viewer_and_accumulates()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(ViewOnly));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v);
        rec.OnTiles = _ => Thread.Sleep(120); // yavaş viewer
        rec.Start();

        await Wait.UntilAsync(() => rec.Tiles.Count >= 8, "tiles", 20_000);
        Assert.True(h.Sessions.TryPeek(out var session));
        // S7 (P5): pencere uyarlanır (2..8): geri basınç devreye girdi ve üst sınır aşılmadı. Yavaş viewer'da alt sınırın
        // üstüne yalnızca en eski onaysız kare taban RTT + 50 ms'den gençken çıkılır (gecikme testi: VideoEndToEndTests).
        Assert.InRange(session!.MaxInFlightObserved, 2, FoxiDesk.Core.Session.Timings.Default.MaxUnackedFrames);
        Assert.True(h.Platform.FramesCaptured > session.FramesSent * 2,
            $"captured={h.Platform.FramesCaptured} sent={session.FramesSent}");
        // Birikim: beklerken değişen birden çok karo tek karede gelir.
        Assert.Contains(rec.Tiles.Skip(1), t => t.Tiles.Sum(x => x.Rect.Width * x.Rect.Height) > 64 * 64);
    }

    [Fact]
    public async Task Input_is_applied_only_with_control_permission()
    {
        await using (var h = await Harness.StartAsync(FakeConsent.Accept(All)))
        {
            await using var v = await h.ConnectAsync();
            var rec = new ViewerRecorder(v).Start();
            await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "first tiles");

            await v.SendKeyAsync(0x1E, false, false);
            await v.SendKeyAsync(0x1D, true, true);
            await v.SendMouseAsync(new MouseInput(MouseKind.Down, MouseButton.Right, 100, 200, 0));
            await v.SendMouseAsync(new MouseInput(MouseKind.Wheel, MouseButton.Left, 1, 2, -120));
            await v.SendTextAsync("ğüşİ@€");
            await v.ReleaseAllAsync();

            var ev = h.Platform.RecordingInput.Events;
            await Wait.UntilAsync(() => ev.Count >= 6, "input events");
            Assert.Equal(
                ["key:30:False:False", "key:29:True:True", "mouse:Down:Right:100:200:0:m0",
                 "mouse:Wheel:Left:1:2:-120:m0", "text:ğüşİ@€", "releaseAll"],
                ev.ToArray());
        }

        await using (var h = await Harness.StartAsync(FakeConsent.Accept(ViewOnly)))
        {
            await using var v = await h.ConnectAsync();
            var rec = new ViewerRecorder(v).Start();
            await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Viewer kendi tarafında izinsiz girdiyi göndermez...
            await v.SendKeyAsync(0x1E, false, false);
            // ...host da gelse yok sayar.
            v.EnforceLocalPermissions = false;
            await v.SendKeyAsync(0x1E, false, false);
            await v.SendMouseAsync(new MouseInput(MouseKind.Move, MouseButton.Left, 5, 5, 0));
            await v.SendTextAsync("x");
            await v.ReleaseAllAsync();
            await SyncWithHostAsync(h, v, rec);
            Assert.Empty(h.Platform.RecordingInput.Events);
        }
    }

    [Fact]
    public async Task Clipboard_flows_both_ways_only_with_permission()
    {
        await using (var h = await Harness.StartAsync(FakeConsent.Accept(All)))
        {
            await using var v = await h.ConnectAsync();
            var rec = new ViewerRecorder(v).Start();
            await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Wait.UntilAsync(() => h.Platform.FakeClipboard.HasSubscribers, "clipboard subscribed");

            h.Platform.FakeClipboard.RaiseLocalChange("from host");
            await Wait.UntilAsync(() => !rec.Clipboard.IsEmpty, "clipboard at viewer");
            Assert.Equal("from host", Assert.Single(rec.Clipboard));

            await v.SendClipboardAsync("from viewer");
            await Wait.UntilAsync(() => !h.Platform.FakeClipboard.Set.IsEmpty, "clipboard at host");
            Assert.Equal("from viewer", Assert.Single(h.Platform.FakeClipboard.Set));

            // 1 MiB sınırı: büyük metin gönderilmez.
            await v.SendClipboardAsync(new string('a', 1024 * 1024 + 1));
            await SyncWithHostAsync(h, v, rec);
            Assert.Single(h.Platform.FakeClipboard.Set);
        }

        await using (var h = await Harness.StartAsync(FakeConsent.Accept(new Permissions(true, true, false))))
        {
            await using var v = await h.ConnectAsync();
            var rec = new ViewerRecorder(v).Start();
            await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
            v.EnforceLocalPermissions = false;
            await v.SendClipboardAsync("secret");
            h.Platform.FakeClipboard.RaiseLocalChange("host secret");
            await SyncWithHostAsync(h, v, rec);
            Assert.False(h.Platform.FakeClipboard.HasSubscribers);
            Assert.Empty(h.Platform.FakeClipboard.Set);
            Assert.Empty(rec.Clipboard);
        }
    }

    [Fact]
    public async Task Tofu_trusts_first_use_and_detects_changed_host_key()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Reject());
        await using (var v = await h.ConnectAsync())
        {
            Assert.Equal(h.HostIdentity.SpkiSha256, h.KnownHosts.Hosts[h.HostId]);
        }

        var wrong = new byte[32];
        wrong[0] = 1;
        h.KnownHosts.Hosts[h.HostId] = wrong;
        var ex = await Assert.ThrowsAsync<HostKeyChangedException>(() => h.ConnectAsync());
        Assert.Equal(h.HostId, ex.TargetId);
        Assert.Equal(Hex.Lower(wrong), ex.ExpectedHex);
        Assert.Equal(Hex.Lower(h.HostIdentity.SpkiSha256), ex.ActualHex);
        Assert.Equal(wrong, h.KnownHosts.Hosts[h.HostId]); // üzerine yazılmadı
    }

    [Fact]
    public async Task Wrong_relay_pin_is_rejected()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Reject());
        var ex = await Assert.ThrowsAsync<RelayException>(() => h.ConnectAsync(endpoint: h.Relay.WrongPinEndpoint));
        Assert.Equal("pin", ex.Code);
    }

    [Fact]
    public async Task Relay_errors_map_to_relay_exception_codes()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Reject());
        using var other = SoftwareDeviceIdentity.CreateEphemeral();
        var offline = await Assert.ThrowsAsync<RelayException>(() => ViewerConnector.ConnectAsync(
            h.Relay.Endpoint, h.ViewerIdentity, "123456789", "x", h.KnownHosts, CancellationToken.None));
        Assert.Equal("offline", offline.Code);

        h.Relay.ForceConnectError = "rate_limited";
        var limited = await Assert.ThrowsAsync<RelayException>(() => h.ConnectAsync());
        Assert.Equal("rate_limited", limited.Code);

        var bad = await Assert.ThrowsAsync<RelayException>(() => ViewerConnector.ConnectAsync(
            h.Relay.Endpoint, h.ViewerIdentity, "012345678", "x", h.KnownHosts, CancellationToken.None));
        Assert.Equal("bad_request", bad.Code);
    }

    [Fact]
    public async Task Second_viewer_gets_busy_while_session_active()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(ViewOnly));
        h.Agent.MaxSessions = 1; // S5-4: sınır doluyken (varsayılan 2) aynı davranış
        await using var v1 = await h.ConnectAsync("first");
        var rec1 = new ViewerRecorder(v1).Start();
        await rec1.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using var otherViewer = SoftwareDeviceIdentity.CreateEphemeral();
        await using var v2 = await ViewerConnector.ConnectAsync(h.Relay.Endpoint, otherViewer, h.HostId, "second",
            new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None);
        var rec2 = new ViewerRecorder(v2).Start();
        Assert.False((await rec2.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.Equal("busy", await rec2.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains(h.Audit.Events, e => e.Event == "reject" && e.Detail == "busy" && e.PeerName == "second");
        Assert.Single(((FakeConsent)h.Platform.Consent).Requests); // ikinci için pencere açılmadı
        Assert.False(rec1.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task DisconnectActiveSession_ends_both_sides_and_releases_input()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(All));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");
        // Yakalayıcı, SessionStarted'dan sonra ayrı iş parçacığında oluşturulur; kesmeden önce gerçekten
        // çalıştığından emin ol (aksi halde hiç oluşturulmamış bir yakalayıcının kapatılmasını beklerdik).
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "first tiles");

        h.Agent.DisconnectActiveSession();
        Assert.Equal("user", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await Wait.UntilAsync(() => !h.Ended.IsEmpty, "ended");
        h.Ended.TryPeek(out var ended);
        Assert.Equal("user", ended.Reason);
        Assert.Contains("releaseAll", h.Platform.RecordingInput.Events);
        Assert.Contains("end", h.Audit.Names);
        // SessionEnded, yakalama döngüsü bittikten (ve yakalayıcı kapatıldıktan) sonra tetiklenir: beklemeye gerek yok.
        Assert.Equal(1, h.Platform.CapturersCreated);
        Assert.Equal(1, h.Platform.CapturersDisposed);
        await Wait.UntilAsync(() => h.Agent.Status == HostAgentStatus.Online, "back online");

        // Yeni oturum kabul edilebilir.
        await using var v2 = await h.ConnectAsync();
        var rec2 = new ViewerRecorder(v2).Start();
        Assert.True((await rec2.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
    }

    [Fact]
    public async Task Viewer_dispose_sends_close_and_host_ends_session()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(ViewOnly));
        var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");

        await v.DisposeAsync();
        Assert.Equal("user", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await Wait.UntilAsync(() => !h.Ended.IsEmpty, "ended");
        h.Ended.TryPeek(out var ended);
        Assert.Equal("user", ended.Reason);
        var end = h.Audit.Events.Single(e => e.Event == "end");
        Assert.NotNull(end.Duration);
    }

    [Fact]
    public async Task Select_monitor_switches_capture_and_resends_screen_info()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(All));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "tiles");

        await v.SelectMonitorAsync(1);
        await Wait.UntilAsync(() => rec.ScreenInfos.Count >= 2, "second screen info",
            () => $"karo {rec.Tiles.Count}, kapandı: {(rec.Closed.Task.IsCompleted ? rec.Closed.Task.Result : "hayır")}, " +
                  $"yakalayıcı {h.Platform.CapturersCreated}");
        Assert.Equal(1, rec.ScreenInfos.Last().Active);
        await Wait.UntilAsync(() => rec.Tiles.Any(t => t.ScreenWidth == 128 && t.ScreenHeight == 64), "tiles of monitor 1");

        await v.SendMouseAsync(new MouseInput(MouseKind.Move, MouseButton.Left, 1, 1, 0));
        await Wait.UntilAsync(() => h.Platform.RecordingInput.Events.Any(e => e.EndsWith(":m1", StringComparison.Ordinal)), "mouse on monitor 1");
    }

    [Fact]
    public async Task Resolution_change_resends_screen_info_and_maps_mouse_to_new_monitor()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(All));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "tiles");
        Assert.Single(rec.ScreenInfos);

        // Birincil monitörün çözünürlüğü değişir (256×192 → 320×200), ikinci monitör sağa kayar.
        h.Platform.ChangeDisplay(
        [
            new MonitorInfo(0, "FAKE0", 0, 0, 320, 200, true),
            new MonitorInfo(1, "FAKE1", 320, 0, 128, 64, false),
        ]);

        await Wait.UntilAsync(() => rec.ScreenInfos.Count >= 2, "second screen info");
        var (mons, active) = rec.ScreenInfos.Last();
        Assert.Equal(0, active);
        Assert.Equal((320, 200), (mons[0].Width, mons[0].Height));
        Assert.Equal(320, mons[1].X);
        await Wait.UntilAsync(() => rec.Tiles.Any(t => t.ScreenWidth == 320 && t.ScreenHeight == 200), "tiles at new size");

        await v.SendMouseAsync(new MouseInput(MouseKind.Move, MouseButton.Left, 65535, 65535, 0));
        await Wait.UntilAsync(() => !h.Platform.RecordingInput.MouseMonitors.IsEmpty, "mouse event");
        var used = h.Platform.RecordingInput.MouseMonitors.Last();
        Assert.Equal((0, 320, 200), (used.Index, used.Width, used.Height));
    }

    [Fact]
    public async Task Removed_selected_monitor_falls_back_to_primary()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(All));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "tiles");
        await v.SelectMonitorAsync(1);
        await Wait.UntilAsync(() => rec.ScreenInfos.Count >= 2, "second screen info");

        h.Platform.ChangeDisplay([new MonitorInfo(0, "FAKE0", 0, 0, 256, 192, true)]);

        await Wait.UntilAsync(() => rec.ScreenInfos.Count >= 3, "third screen info");
        var (mons, active) = rec.ScreenInfos.Last();
        Assert.Single(mons);
        Assert.Equal(0, active);
        await v.SendMouseAsync(new MouseInput(MouseKind.Move, MouseButton.Left, 10, 10, 0));
        await Wait.UntilAsync(() => h.Platform.RecordingInput.Events.Any(e => e.EndsWith(":m0", StringComparison.Ordinal)), "mouse on monitor 0");
    }

    [Fact]
    public async Task Agent_dispose_stops_sessions()
    {
        var h = await Harness.StartAsync(FakeConsent.Accept(ViewOnly));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");

        await h.DisposeAsync();
        Assert.Equal("stopped", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(HostAgentStatus.Stopped, h.Agent.Status);
        h.Ended.TryPeek(out var ended);
        Assert.Equal("stopped", ended.Reason);
    }

    /// <summary>
    /// Host'un viewer'dan gelen önceki tüm mesajları işlediğinden emin olur: REFRESH sırayla işlenir ve
    /// tam ekran bir kare döndürür.
    /// </summary>
    private static async Task SyncWithHostAsync(Harness h, ViewerSession v, ViewerRecorder rec)
    {
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "first tiles");
        h.Platform.AutoChange = false;
        await Task.Delay(100);
        int before = rec.Tiles.Count;
        bool enforce = v.EnforceLocalPermissions;
        v.EnforceLocalPermissions = true;
        await v.RequestRefreshAsync();
        v.EnforceLocalPermissions = enforce;
        await Wait.UntilAsync(() => rec.Tiles.Skip(before).Any(t =>
            t.Tiles.Sum(x => x.Rect.Width * x.Rect.Height) == t.ScreenWidth * t.ScreenHeight), "refresh frame");
        await Task.Delay(50);
    }

    private static void Apply(byte[] screen, int width, TileUpdate update)
    {
        foreach (var (r, data) in update.Tiles)
        {
            for (int y = 0; y < r.Height; y++)
                data.AsSpan(RawEncoder.HeaderBytes + y * r.Width * 4, r.Width * 4).CopyTo(screen.AsSpan(((r.Y + y) * width + r.X) * 4));
        }
    }
}
