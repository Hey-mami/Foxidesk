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
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeHello("{\"v\":2,\"pid\":5,\"session\":1}"u8));
        Assert.Throws<AgentProtocolException>(() => AgentCodec.DecodeHello("{\"v\":1,\"pid\":-5,\"session\":1}"u8));
        Assert.Equal((42, 3), AgentCodec.DecodeHello(AgentCodec.EncodeHello(42, 3)));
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

    // ── Uçtan uca: viewer → relay → HostAgent(servis vekili) → kanal → ajan → sahte platform ──
    [Fact]
    public async Task Service_proxy_runs_a_full_session_through_the_agent()
    {
        var agentSide = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        var indicator = new RecordingIndicator();
        var hub = new AgentHub(() => true, "ServisPC", new RawEncoder());
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(), wrapPlatform: _ => hub.Platform));
        hub.Bind(h.Agent);
        using var cts = new CancellationTokenSource();
        var (svc, agt) = await PipePair();
        var linkTask = hub.RunLinkAsync(svc, (pid, session) => pid == 4242 && session == 1, cts.Token);
        await using var server = new AgentServer(agt, Services(agentSide, indicator), 4242, 1);
        var serverTask = server.RunAsync(CancellationToken.None);
        await Wait.UntilAsync(() => hub.Current is not null, "agent linked");

        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(consent.Accepted);
        Assert.Single(((FakeConsent)agentSide.Consent).Requests); // panel ajanın oturumunda gösterildi
        Assert.Empty(((FakeConsent)h.Platform.Consent).Requests);
        await Wait.UntilAsync(() => indicator.Shown.Count == 1, "banner shown");

        // Kareler ajandan geliyor.
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles");
        Assert.True(agentSide.FramesCaptured > 0);

        // Girdi ve pano ajana ulaşıyor.
        await v.SendKeyAsync(0x1E, false, false);
        await v.SendMouseAsync(new MouseInput(MouseKind.Move, MouseButton.Left, 100, 200, 0));
        await v.SendClipboardAsync("uzak");
        await Wait.UntilAsync(() => agentSide.RecordingInput.Events.Contains("key:30:False:False"), "key");
        await Wait.UntilAsync(() => agentSide.RecordingInput.Events.Any(e => e.StartsWith("mouse:Move", StringComparison.Ordinal)), "mouse");
        await Wait.UntilAsync(() => agentSide.FakeClipboard.Set.Contains("uzak"), "clipboard to agent");
        agentSide.FakeClipboard.RaiseLocalChange("yerel");
        await Wait.UntilAsync(() => rec.Clipboard.Contains("yerel"), "clipboard from agent");

        // Banttaki "Bağlantıyı kes" oturumu bitirir; bant kapanır.
        indicator.RequestDisconnect();
        Assert.Equal("user", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        await Wait.UntilAsync(() => indicator.Hidden.Count == 1, "banner hidden");
        await Wait.UntilAsync(() => agentSide.RecordingInput.Events.Contains("releaseAll"), "release all");

        await cts.CancelAsync();
        await linkTask.WaitAsync(TimeSpan.FromSeconds(10));
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Without_agent_consent_is_rejected_and_never_silently_granted()
    {
        var hub = new AgentHub(() => true, "ServisPC", new RawEncoder());
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Accept(new Permissions(true, true, true)),
            wrapPlatform: _ => hub.Platform));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.False((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
    }

    [Fact]
    public async Task No_interactive_user_means_reject_without_prompt()
    {
        var agentSide = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        var hub = new AgentHub(() => false, "ServisPC", new RawEncoder());
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(), wrapPlatform: _ => hub.Platform));
        using var cts = new CancellationTokenSource();
        var (svc, agt) = await PipePair();
        var linkTask = hub.RunLinkAsync(svc, (_, _) => true, cts.Token);
        await using var server = new AgentServer(agt, Services(agentSide, new RecordingIndicator()), 1, 1);
        _ = server.RunAsync(CancellationToken.None);
        await Wait.UntilAsync(() => hub.Current is not null, "agent linked");
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.False((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        Assert.Empty(((FakeConsent)agentSide.Consent).Requests);
        await cts.CancelAsync();
        await linkTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Agent_with_wrong_identity_is_dropped()
    {
        var hub = new AgentHub(() => true, "x", new RawEncoder());
        var (svc, agt) = await PipePair();
        var linkTask = hub.RunLinkAsync(svc, (pid, _) => pid == 1, CancellationToken.None);
        var agentSide = new FakePlatform(FakeConsent.Reject());
        await using var server = new AgentServer(agt, Services(agentSide, new RecordingIndicator()), 999, 1);
        var serverTask = server.RunAsync(CancellationToken.None);
        await linkTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(hub.Current);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
    }

    [Fact]
    public async Task Agent_rejects_unexpected_service_messages()
    {
        var (svc, agt) = await PipePair();
        var agentSide = new FakePlatform(FakeConsent.Reject());
        await using var server = new AgentServer(agt, Services(agentSide, new RecordingIndicator()), 7, 1);
        var serverTask = server.RunAsync(CancellationToken.None);
        await using var raw = new AgentChannel(svc);
        var hello = new TaskCompletionSource<AgentFrame>();
        raw.OnMessage = f => { hello.TrySetResult(f); return ValueTask.CompletedTask; };
        _ = raw.RunAsync(CancellationToken.None);
        Assert.Equal(AgentMessage.Hello, (await hello.Task.WaitAsync(TimeSpan.FromSeconds(5))).Type);
        raw.Notify(AgentMessage.Welcome, "{\"v\":1}"u8.ToArray());
        raw.Notify(AgentMessage.ClipboardChanged, "x"u8.ToArray()); // A→S mesajı servisten gelemez
        await Assert.ThrowsAsync<AgentProtocolException>(() => serverTask.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private static AgentServices Services(FakePlatform p, RecordingIndicator ind) => new()
    {
        CreateCapturer = p.CreateCapturer,
        Input = p.RecordingInput,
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
}
