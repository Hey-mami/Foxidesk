using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Service;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>
/// S4-2: servis ↔ oturum ajanı kanalı. Linux'ta gerçek named pipe yerine TCP çifti kullanılır (kanal protokolü akıştan
/// bağımsızdır); pipe ACL'i Windows testlerinde (<c>ServicePipeTests</c>) sınanır.
/// </summary>
public sealed class AgentIpcTests
{
    // ── Kare farkı (FrameDelta) ──────────────────────────────────────────────
    [Fact]
    public void Frame_delta_reassembles_the_full_buffer()
    {
        var fake = new FakePlatform(FakeConsent.Reject());
        using var cap = (FakeCapturer)fake.CreateCapturer();
        var asm = new FrameAssembler();
        for (int i = 0; i < 20; i++)
        {
            var f = cap.Capture(TimeSpan.Zero)!;
            var data = FrameDelta.Encode(f, forceFull: false);
            var back = asm.Apply(data);
            Assert.Equal(f.Width, back.Width);
            Assert.Equal(f.FullFrame, back.FullFrame);
            Assert.Equal(cap.Snapshot(), back.Bgra);
            Assert.Equal(f.Cursor!.X, back.Cursor!.X);
            if (!f.FullFrame)
                Assert.Equal(f.DirtyRects, back.DirtyRects);
        }
    }

    [Fact]
    public void Frame_delta_sends_only_dirty_pixels()
    {
        var fake = new FakePlatform(FakeConsent.Reject());
        using var cap = (FakeCapturer)fake.CreateCapturer();
        var full = FrameDelta.Encode(cap.Capture(TimeSpan.Zero)!, false);
        var delta = FrameDelta.Encode(cap.Capture(TimeSpan.Zero)!, false);
        Assert.True(full.Length > 256 * 192 * 4);
        Assert.True(delta.Length < 16 * 16 * 4 + 200, $"delta {delta.Length} bayt");
    }

    [Fact]
    public void Frame_assembler_rejects_hostile_input()
    {
        var asm = new FrameAssembler();
        var fake = new FakePlatform(FakeConsent.Reject());
        using var cap = (FakeCapturer)fake.CreateCapturer();
        var first = cap.Capture(TimeSpan.Zero)!;
        var partial = FrameDelta.Encode(cap.Capture(TimeSpan.Zero)!, false);
        Assert.Throws<AgentProtocolException>(() => asm.Apply(partial)); // tam kareden önce fark
        var fullBytes = FrameDelta.Encode(first, true);
        asm.Apply(fullBytes);

        var bad = (byte[])partial.Clone();
        bad[4] = 0x80; // bilinmeyen bayrak
        Assert.Throws<AgentProtocolException>(() => asm.Apply(bad));
        Assert.Throws<AgentProtocolException>(() => asm.Apply(partial.AsSpan(0, partial.Length - 1))); // eksik piksel
        var outOfBounds = (byte[])partial.Clone();
        outOfBounds[7] = 0xFF; // x = 65280+
        Assert.Throws<AgentProtocolException>(() => asm.Apply(outOfBounds));
        var huge = (byte[])fullBytes.Clone();
        huge[0] = 0x40; // genişlik 16384+ (8K sınırı)
        Assert.Throws<AgentProtocolException>(() => asm.Apply(huge));
        Assert.Throws<AgentProtocolException>(() => asm.Apply([1, 2, 3]));
    }

    [Fact]
    public void Agent_codec_validates_messages()
    {
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeHello("{\"v\":1,\"pid\":5,\"session\":1,\"role\":\"ui\"}"u8));
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeHello("{\"v\":2,\"pid\":-5,\"session\":1,\"role\":\"ui\"}"u8));
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeHello("{\"v\":2,\"pid\":5,\"session\":1}"u8)); // rol yok
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeHello("{\"v\":2,\"pid\":5,\"session\":1,\"role\":\"system\"}"u8));
        Assert.Equal((42, 3, AgentRole.Capture), AgentCodec.DecodeHello(AgentCodec.EncodeHello(42, 3, AgentRole.Capture)));
        Assert.Equal((42, 3, AgentRole.Ui), AgentCodec.DecodeHello(AgentCodec.EncodeHello(42, 3, AgentRole.Ui)));
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeConsentAsk("{\"fingerprint\":\"xx\",\"securityCode\":\"1\"}"u8));
        var req = new ConsentRequest("Ali‮", new string('a', 64), "123 456", false, null, true);
        var back = AgentCodec.DecodeConsentAsk(AgentCodec.EncodeConsentAsk(req));
        Assert.Equal("Ali", back.PeerName);
        Assert.True(back.OfferUnattendedAllowlist);
        // Ret yanıtı izin taşıyamaz, allowUnattended da düşer.
        var rej = AgentCodec.DecodeConsentAnswer("{\"accepted\":false,\"perms\":{\"control\":true},\"allowUnattended\":true}"u8);
        Assert.Equal(new ConsentResult(false, Permissions.None), rej);
        var acc = AgentCodec.DecodeConsentAnswer(AgentCodec.EncodeConsentAnswer(new ConsentResult(true, new Permissions(false, true, false), true)));
        Assert.True(acc.Permissions.View); // kabulde görüntüleme her zaman açık
        Assert.True(acc.AllowUnattended);
        var (m, mon) = AgentCodec.DecodeMouse(AgentCodec.EncodeMouse(new MouseInput(MouseKind.Down, MouseButton.Right, 10, 20, 0),
            new MonitorInfo(1, "x", -1920, 0, 1920, 1080, false)));
        Assert.Equal(MouseButton.Right, m.Button);
        Assert.Equal(-1920, mon.X);
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeMouse(new byte[25]));
    }

    [Fact]
    public void Roles_have_disjoint_message_sets()
    {
        // Yakalama (SYSTEM) yalnızca yakalama/girdi; arayüz (kullanıcı) yalnızca onay/bant/pano.
        foreach (AgentMessage t in Enum.GetValues<AgentMessage>())
            Assert.False(AgentCodec.ServiceMaySend(AgentRole.Capture, t) && AgentCodec.ServiceMaySend(AgentRole.Ui, t), t.ToString());
        Assert.True(AgentCodec.ServiceMaySend(AgentRole.Capture, AgentMessage.CaptureNext));
        Assert.True(AgentCodec.ServiceMaySend(AgentRole.Capture, AgentMessage.Key));
        Assert.False(AgentCodec.ServiceMaySend(AgentRole.Capture, AgentMessage.ConsentAsk));
        Assert.False(AgentCodec.ServiceMaySend(AgentRole.Capture, AgentMessage.SessionStarted));
        Assert.False(AgentCodec.ServiceMaySend(AgentRole.Capture, AgentMessage.ClipboardSet));
        Assert.True(AgentCodec.ServiceMaySend(AgentRole.Ui, AgentMessage.ConsentAsk));
        Assert.False(AgentCodec.ServiceMaySend(AgentRole.Ui, AgentMessage.CaptureNext));
        Assert.False(AgentCodec.ServiceMaySend(AgentRole.Ui, AgentMessage.Key));
        Assert.False(AgentCodec.AgentMaySend(AgentRole.Capture, AgentMessage.DisconnectRequest));
        Assert.False(AgentCodec.AgentMaySend(AgentRole.Capture, AgentMessage.ClipboardChanged));
        Assert.True(AgentCodec.AgentMaySend(AgentRole.Ui, AgentMessage.DisconnectRequest));
        Assert.False(AgentCodec.AgentMayReply(AgentRole.Ui, AgentMessage.Frame)); // kullanıcı süreci büyük kare gönderemez
        Assert.False(AgentCodec.AgentMayReply(AgentRole.Capture, AgentMessage.ConsentAnswer));
    }

    // ── Uçtan uca: viewer → relay → HostAgent(servis vekili) → kanallar → ajanlar → sahte platform ──
    [Fact]
    public async Task Service_proxy_runs_a_full_session_through_capture_and_ui_agents()
    {
        var agentSide = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        var indicator = new RecordingIndicator();
        using var hub = new AgentHub(() => true, "ServisPC", new RawEncoder());
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(), wrapPlatform: _ => hub.Platform));
        hub.Bind(h.Agent);
        using var cts = new CancellationTokenSource();
        var (capture, captureTask, captureLink) = await StartCaptureAsync(hub, agentSide, cts.Token);
        var (ui, uiTask, uiLink) = await StartUiAsync(hub, agentSide, indicator, cts.Token);
        await using var c = capture;
        await using var u = ui;

        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(consent.Accepted);
        Assert.Single(((FakeConsent)agentSide.Consent).Requests); // panel kullanıcının arayüz sürecinde gösterildi
        Assert.Empty(((FakeConsent)h.Platform.Consent).Requests);
        await Wait.UntilAsync(() => indicator.Shown.Count == 1, "banner shown");

        // Kareler yakalama ajanından geliyor.
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles");
        Assert.True(agentSide.FramesCaptured > 0);

        // Girdi yakalama ajanına, pano arayüz ajanına ulaşıyor.
        await v.SendKeyAsync(0x1E, false, false);
        await v.SendMouseAsync(new MouseInput(MouseKind.Move, MouseButton.Left, 100, 200, 0));
        await v.SendClipboardAsync("uzak");
        await Wait.UntilAsync(() => agentSide.RecordingInput.Events.Contains("key:30:False:False"), "key");
        await Wait.UntilAsync(() => agentSide.RecordingInput.Events.Any(e => e.StartsWith("mouse:Move", StringComparison.Ordinal)), "mouse");
        await Wait.UntilAsync(() => agentSide.FakeClipboard.Set.Contains("uzak"), "clipboard to ui agent");
        agentSide.FakeClipboard.RaiseLocalChange("yerel");
        await Wait.UntilAsync(() => rec.Clipboard.Contains("yerel"), "clipboard from ui agent");

        // Banttaki "Bağlantıyı kes" oturumu bitirir; bant kapanır.
        indicator.RequestDisconnect();
        Assert.Equal("user", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        await Wait.UntilAsync(() => indicator.Hidden.Count == 1, "banner hidden");
        await Wait.UntilAsync(() => agentSide.RecordingInput.Events.Contains("releaseAll"), "release all");

        await cts.CancelAsync();
        await captureLink.WaitAsync(TimeSpan.FromSeconds(10));
        await uiLink.WaitAsync(TimeSpan.FromSeconds(10));
        await captureTask.WaitAsync(TimeSpan.FromSeconds(10));
        await uiTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Without_agent_consent_is_rejected_and_never_silently_granted()
    {
        using var hub = new AgentHub(() => true, "ServisPC", new RawEncoder());
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Accept(new Permissions(true, true, true)),
            wrapPlatform: _ => hub.Platform));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.False((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
    }

    [Fact]
    public async Task Capture_agent_alone_cannot_grant_consent()
    {
        // Oturum açma ekranı: yalnızca SYSTEM yakalama ajanı var, kullanıcı arayüzü yok → onay reddedilir.
        var agentSide = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        using var hub = new AgentHub(() => true, "ServisPC", new RawEncoder());
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Accept(new Permissions(true, true, true)),
            wrapPlatform: _ => hub.Platform));
        using var cts = new CancellationTokenSource();
        var (capture, _, link) = await StartCaptureAsync(hub, agentSide, cts.Token);
        await using var c = capture;
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.False((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        Assert.Empty(((FakeConsent)agentSide.Consent).Requests);
        await cts.CancelAsync();
        await link.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task No_interactive_user_means_reject_without_prompt()
    {
        var agentSide = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        using var hub = new AgentHub(() => false, "ServisPC", new RawEncoder());
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(), wrapPlatform: _ => hub.Platform));
        using var cts = new CancellationTokenSource();
        var (ui, _, link) = await StartUiAsync(hub, agentSide, new RecordingIndicator(), cts.Token);
        await using var u = ui;
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.False((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        Assert.Empty(((FakeConsent)agentSide.Consent).Requests);
        await cts.CancelAsync();
        await link.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Unattended_session_at_logon_screen_shows_banner_as_soon_as_ui_agent_connects()
    {
        bool userLoggedOn = false;
        var agentSide = new FakePlatform(FakeConsent.Reject());
        var indicator = new RecordingIndicator();
        using var hub = new AgentHub(() => Volatile.Read(ref userLoggedOn), "ServisPC", new RawEncoder(), uiGrace: TimeSpan.FromMilliseconds(300));
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(), unattended: new GrantAll(),
            wrapPlatform: _ => hub.Platform));
        hub.Bind(h.Agent);
        using var cts = new CancellationTokenSource();
        var (capture, _, captureLink) = await StartCaptureAsync(hub, agentSide, cts.Token);
        await using var c = capture;

        await using var v = await h.ConnectUnattendedAsync("dogru-sifre-123");
        var rec = new ViewerRecorder(v).Start();
        Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        await Wait.UntilAsync(() => rec.Tiles.Count >= 2, "tiles at logon screen");
        // Kimse oturum açmamışken bant bekçisi oturumu kesmez (bilgilendirilecek kullanıcı yok).
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.False(rec.Closed.Task.IsCompleted);
        Assert.Empty(indicator.Shown);

        // Kullanıcı oturum açtı → arayüz ajanı bağlanır → etkin oturum bildirilir, bant hemen görünür.
        Volatile.Write(ref userLoggedOn, true);
        var (ui, _, uiLink) = await StartUiAsync(hub, agentSide, indicator, cts.Token);
        await using var u = ui;
        await Wait.UntilAsync(() => indicator.Shown.Count == 1, "banner shown after logon");
        Assert.True(indicator.Shown.Single().Unattended);
        Assert.False(rec.Closed.Task.IsCompleted);

        await cts.CancelAsync();
        await captureLink.WaitAsync(TimeSpan.FromSeconds(10));
        await uiLink.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Session_ends_when_banner_process_is_gone_while_a_user_is_logged_on()
    {
        var agentSide = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        var indicator = new RecordingIndicator();
        using var hub = new AgentHub(() => true, "ServisPC", new RawEncoder(), uiGrace: TimeSpan.FromMilliseconds(400));
        int bannerLost = 0;
        hub.BannerUnavailable += () => Interlocked.Increment(ref bannerLost);
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(), wrapPlatform: _ => hub.Platform));
        hub.Bind(h.Agent);
        using var cts = new CancellationTokenSource();
        using var uiCts = new CancellationTokenSource();
        var (capture, _, captureLink) = await StartCaptureAsync(hub, agentSide, cts.Token);
        await using var c = capture;
        var (ui, _, uiLink) = await StartUiAsync(hub, agentSide, indicator, uiCts.Token);

        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        await Wait.UntilAsync(() => indicator.Shown.Count == 1, "banner shown");

        // Kullanıcı (veya uzak taraf) arayüz sürecini sonlandırdı: bant yok → oturum kesilir.
        await uiCts.CancelAsync();
        await ui.DisposeAsync();
        await uiLink.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(hub.Ui);
        Assert.Equal("user", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal(1, Volatile.Read(ref bannerLost));

        await cts.CancelAsync();
        await captureLink.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Agent_with_wrong_identity_is_dropped()
    {
        using var hub = new AgentHub(() => true, "x", new RawEncoder());
        var (svc, agt) = await PipePair();
        var linkTask = hub.RunLinkAsync(svc, AgentRole.Capture, (pid, _) => pid == 1, CancellationToken.None);
        var agentSide = new FakePlatform(FakeConsent.Reject());
        await using var server = new CaptureAgentServer(agt, CaptureServices(agentSide), 999, 1);
        var serverTask = server.RunAsync(CancellationToken.None);
        await linkTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(hub.Capture);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
    }

    [Fact]
    public async Task Ui_agent_on_capture_pipe_is_dropped_and_vice_versa()
    {
        using var hub = new AgentHub(() => true, "x", new RawEncoder());
        var agentSide = new FakePlatform(FakeConsent.Reject());
        var (svc1, agt1) = await PipePair();
        var link1 = hub.RunLinkAsync(svc1, AgentRole.Capture, (_, _) => true, CancellationToken.None);
        await using (var uiServer = new UiAgentServer(agt1, UiServices(agentSide, new RecordingIndicator()), 5, 1))
        {
            _ = uiServer.RunAsync(CancellationToken.None);
            await link1.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Null(hub.Capture);
        Assert.Null(hub.Ui);

        var (svc2, agt2) = await PipePair();
        var link2 = hub.RunLinkAsync(svc2, AgentRole.Ui, (_, _) => true, CancellationToken.None);
        await using (var capServer = new CaptureAgentServer(agt2, CaptureServices(agentSide), 6, 1))
        {
            _ = capServer.RunAsync(CancellationToken.None);
            await link2.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Null(hub.Ui);
        Assert.Null(hub.Capture);
    }

    [Fact]
    public async Task Capture_agent_rejects_ui_messages_from_service()
    {
        var (svc, agt) = await PipePair();
        var agentSide = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        await using var server = new CaptureAgentServer(agt, CaptureServices(agentSide), 7, 1);
        var serverTask = server.RunAsync(CancellationToken.None);
        await using var raw = await RawServiceAsync(svc);
        raw.Notify(AgentMessage.ConsentAsk, AgentCodec.EncodeConsentAsk(new ConsentRequest("x", new string('a', 64), "1", false, null)));
        await Assert.ThrowsAsync<AgentProtocolException>(() => serverTask.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Ui_agent_rejects_capture_and_input_messages_from_service()
    {
        foreach (var (type, payload) in new[]
                 {
                     (AgentMessage.CaptureNext, AgentCodec.EncodeU32(10)),
                     (AgentMessage.Key, Messages.EncodeKey(new KeyMessage(0x1E, false, false))),
                     (AgentMessage.ClipboardChanged, "x"u8.ToArray()), // A→S mesajı servisten gelemez
                 })
        {
            var (svc, agt) = await PipePair();
            var agentSide = new FakePlatform(FakeConsent.Reject());
            await using var server = new UiAgentServer(agt, UiServices(agentSide, new RecordingIndicator()), 7, 1);
            var serverTask = server.RunAsync(CancellationToken.None);
            await using var raw = await RawServiceAsync(svc);
            raw.Notify(type, payload);
            await Assert.ThrowsAsync<AgentProtocolException>(() => serverTask.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Empty(agentSide.RecordingInput.Events);
        }
    }

    [Fact]
    public async Task Ui_link_rejects_frames_and_capture_link_rejects_ui_notifications()
    {
        // Kullanıcı süreci (arayüz kanalı) servise büyük "kare" yollayamaz; yükü okunmadan kanal kapanır.
        using var hub = new AgentHub(() => true, "x", new RawEncoder());
        var (svc, agt) = await PipePair();
        var link = hub.RunLinkAsync(svc, AgentRole.Ui, (_, _) => true, CancellationToken.None);
        await using (var raw = new AgentChannel(agt, _ => true))
        {
            _ = raw.RunAsync(CancellationToken.None);
            raw.Notify(AgentMessage.Hello, AgentCodec.EncodeHello(1, 1, AgentRole.Ui));
            await Wait.UntilAsync(() => hub.Ui is not null, "ui linked");
            raw.Notify(AgentMessage.Frame, 9, new byte[AgentLimits.MaxControlPayload + 10]);
            await link.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Null(hub.Ui);

        var (svc2, agt2) = await PipePair();
        var link2 = hub.RunLinkAsync(svc2, AgentRole.Capture, (_, _) => true, CancellationToken.None);
        await using (var raw = new AgentChannel(agt2, _ => true))
        {
            _ = raw.RunAsync(CancellationToken.None);
            raw.Notify(AgentMessage.Hello, AgentCodec.EncodeHello(1, 1, AgentRole.Capture));
            await Wait.UntilAsync(() => hub.Capture is not null, "capture linked");
            raw.Notify(AgentMessage.DisconnectRequest, []); // SYSTEM yakalama süreci oturumu kesemez/pano gönderemez
            await link2.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Null(hub.Capture);
    }

    // ── Yardımcılar ──────────────────────────────────────────────────────────
    private static async Task<(CaptureAgentServer Server, Task Run, Task Link)> StartCaptureAsync(AgentHub hub, FakePlatform p, CancellationToken ct)
    {
        var (svc, agt) = await PipePair();
        var link = hub.RunLinkAsync(svc, AgentRole.Capture, (pid, session) => pid == 4242 && session == 1, ct);
        var server = new CaptureAgentServer(agt, CaptureServices(p), 4242, 1);
        var run = server.RunAsync(CancellationToken.None);
        await Wait.UntilAsync(() => hub.Capture is not null, "capture agent linked");
        return (server, run, link);
    }

    private static async Task<(UiAgentServer Server, Task Run, Task Link)> StartUiAsync(AgentHub hub, FakePlatform p,
        RecordingIndicator indicator, CancellationToken ct)
    {
        var (svc, agt) = await PipePair();
        var link = hub.RunLinkAsync(svc, AgentRole.Ui, (pid, session) => pid == 4343 && session == 1, ct);
        var server = new UiAgentServer(agt, UiServices(p, indicator), 4343, 1);
        var run = server.RunAsync(CancellationToken.None);
        await Wait.UntilAsync(() => hub.Ui is not null, "ui agent linked");
        return (server, run, link);
    }

    /// <summary>Servis gibi davranan ham kanal: HELLO'yu alır, WELCOME gönderir.</summary>
    private static async Task<AgentChannel> RawServiceAsync(Stream svc)
    {
        var raw = new AgentChannel(svc, _ => true);
        var hello = new TaskCompletionSource<AgentFrame>();
        raw.OnMessage = f => { hello.TrySetResult(f); return ValueTask.CompletedTask; };
        _ = raw.RunAsync(CancellationToken.None);
        Assert.Equal(AgentMessage.Hello, (await hello.Task.WaitAsync(TimeSpan.FromSeconds(5))).Type);
        raw.Notify(AgentMessage.Welcome, "{\"v\":2}"u8.ToArray());
        return raw;
    }

    private static CaptureAgentServices CaptureServices(FakePlatform p) => new()
    {
        CreateCapturer = p.CreateCapturer,
        Input = p.RecordingInput,
    };

    private static UiAgentServices UiServices(FakePlatform p, RecordingIndicator ind) => new()
    {
        Clipboard = p.FakeClipboard,
        Consent = p.Consent,
        Indicator = ind,
    };

    private static async Task<(Stream Service, Stream Agent)> PipePair()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var client = new TcpClient { NoDelay = true };
        var accept = l.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        var server = await accept;
        server.NoDelay = true;
        return (server.GetStream(), client.GetStream());
    }

    private sealed class RecordingIndicator : ISessionIndicator
    {
        public ConcurrentQueue<SessionInfo> Shown { get; } = new();
        public ConcurrentQueue<string> Hidden { get; } = new();
        public event Action? DisconnectRequested;
        public void Show(SessionInfo session) => Shown.Enqueue(session);
        public void Hide(string reason) => Hidden.Enqueue(reason);
        public void RequestDisconnect() => DisconnectRequested?.Invoke();
    }

    private sealed class GrantAll : IUnattendedAccess
    {
        public UnattendedDecision Authenticate(byte[] viewerSpkiSha256, string password) =>
            new(UnattendedOutcome.Granted, UnattendedAccess.GrantedPermissions, "ok");
        public void AllowDevice(byte[] viewerSpkiSha256, string displayName) { }
    }
}
