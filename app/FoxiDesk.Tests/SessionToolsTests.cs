using System.Collections.Concurrent;
using System.Text;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Service;
using FoxiDesk.Core.Session;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S5-3: oturum araçları — mesajlar (0x70–0x7C), izinler, yeniden başlatma onayı, kalite tercihi, WoL.</summary>
public sealed class SessionToolsTests
{
    private static readonly Permissions ViewOnly = new(true, false, false);
    private static readonly Permissions Control = new(true, true, false);

    // ── Mesaj biçimleri ──────────────────────────────────────────────────────
    [Fact]
    public void Tool_codes_stay_in_assigned_range()
    {
        foreach (var t in new[] { MessageType.ToolsInfo, MessageType.SysInfoRequest, MessageType.SysInfo, MessageType.QualityPref,
                     MessageType.QualityState, MessageType.RestartRequest, MessageType.RestartResult, MessageType.LockRequest })
        {
            Assert.InRange((int)t, 0x70, 0x7C);
            Assert.True(ToolMessages.IsToolMessage(t));
        }
        Assert.False(ToolMessages.IsToolMessage(MessageType.Pong));
        Assert.False(ToolMessages.IsToolMessage(MessageType.UnattendedAuth));
    }

    [Fact]
    public void SysInfo_round_trips_and_sanitizes_hostile_text()
    {
        var info = new RemoteSystemInfo("Windows 11 Pro", "PC‮-1", "ali", "Intel i5", 8, 16L << 30, 4L << 30,
            [new RemoteDisk("C:", 500L << 30, 100L << 30)], [new RemoteDisplay("Monitör 1", 1920, 1080, true)],
            TimeSpan.FromHours(5), ["192.168.1.20"]);
        var back = ToolMessages.DecodeSysInfo(ToolMessages.EncodeSysInfo(info));
        Assert.Equal("PC-1", back.MachineName); // bidi karakteri atıldı
        Assert.Equal("ali", back.UserName);
        Assert.Equal(8, back.Cores);
        Assert.Equal(16L << 30, back.RamTotalBytes);
        Assert.Equal("C:", Assert.Single(back.Disks).Name);
        Assert.Equal(1920, Assert.Single(back.Displays).Width);
        Assert.Equal(TimeSpan.FromHours(5), back.Uptime);
        Assert.Equal("192.168.1.20", Assert.Single(back.IpAddresses));
    }

    [Fact]
    public void SysInfo_rejects_missing_fields_and_oversized_arrays()
    {
        Assert.Throws<ProtocolException>(() => ToolMessages.DecodeSysInfo("{\"os\":\"x\"}"u8));
        var ips = string.Join(",", Enumerable.Range(0, 17).Select(i => $"\"10.0.0.{i}\""));
        Assert.Throws<ProtocolException>(() => ToolMessages.DecodeSysInfo(Encoding.UTF8.GetBytes($"{{\"os\":\"x\",\"machine\":\"y\",\"ips\":[{ips}]}}")));
        // Negatif sayılar 0'a çekilir, uzun metin kısaltılır.
        var d = ToolMessages.DecodeSysInfo(Encoding.UTF8.GetBytes($"{{\"os\":\"{new string('a', 500)}\",\"machine\":\"y\",\"ramTotal\":-5,\"cores\":-1}}"));
        Assert.Equal(0, d.RamTotalBytes);
        Assert.Equal(0, d.Cores);
        Assert.True(d.Os.Length <= ToolMessages.MaxTextChars);
        Assert.Null(d.UserName);
    }

    [Fact]
    public void Tools_info_ignores_invalid_mac_and_quality_names_fall_back()
    {
        var t = ToolMessages.DecodeToolsInfo("{\"restart\":true,\"mac\":\"FF-FF-FF-FF-FF-FF\"}"u8);
        Assert.True(t.CanRestart);
        Assert.Null(t.MacAddress); // yayın adresi MAC olarak kabul edilmez
        Assert.Equal("AA-BB-CC-00-11-22", ToolMessages.DecodeToolsInfo("{\"mac\":\"aa:bb:cc:00:11:22\"}"u8).MacAddress);
        Assert.Equal(QualityPreset.Balanced, ToolMessages.DecodeQualityPref("{\"preset\":\"turbo\"}"u8));
        Assert.Equal(QualityPreset.Fastest, ToolMessages.DecodeQualityPref(ToolMessages.EncodeQualityPref(QualityPreset.Fastest)));
        Assert.Throws<ProtocolException>(() => ToolMessages.DecodeQualityPref("{}"u8));
        Assert.Equal("unknown", ToolMessages.DecodeRestartResult("{\"ok\":false,\"reason\":\"<script>\"}"u8).Reason);
    }

    [Theory]
    [InlineData("AA-BB-CC-DD-EE-FF", true)]
    [InlineData("a0:b1:c2:d3:e4:f5", true)]
    [InlineData("a0b1c2d3e4f5", true)]
    [InlineData("01-00-5E-00-00-01", false)] // çok noktaya yayın
    [InlineData("00-00-00-00-00-00", false)]
    [InlineData("AA-BB:CC-DD-EE-FF", false)]
    [InlineData("AA-BB-CC-DD-EE", false)]
    [InlineData("GG-BB-CC-DD-EE-FF", false)]
    [InlineData("", false)]
    public void Mac_address_parsing(string text, bool ok) => Assert.Equal(ok, MacAddress.TryNormalize(text, out _));

    [Fact]
    public void Wake_on_lan_packet_is_six_ff_and_sixteen_macs()
    {
        var p = WakeOnLan.BuildPacket("02-23-45-67-89-AB");
        Assert.Equal(102, p.Length);
        Assert.All(p[..6], b => Assert.Equal(0xFF, b));
        for (int i = 0; i < 16; i++)
            Assert.Equal(new byte[] { 0x02, 0x23, 0x45, 0x67, 0x89, 0xAB }, p[(6 + i * 6)..(12 + i * 6)]);
        Assert.Throws<ArgumentException>(() => WakeOnLan.BuildPacket("bozuk"));
        Assert.Contains(System.Net.IPAddress.Broadcast, WakeOnLan.BroadcastTargets());
    }

    [Fact]
    public void Quality_presets_change_aimd_bounds()
    {
        long now = 0;
        var q = new AdaptiveQuality(AdaptiveLimits.Default, () => now);
        Assert.Equal(70, q.JpegQuality);
        q.SetPreset(QualityPreset.Fastest);
        Assert.Equal(QualityPreset.Fastest, q.Preset);
        Assert.True(q.JpegQuality <= 55);
        Assert.True(q.BitrateBps <= 4_000_000);
        Assert.True(q.Fps <= 20);
        // Artışlar yeni tavanı aşmaz.
        for (uint i = 1; i < 50; i++)
        {
            q.OnSent(i, 1000);
            now += 1100;
            q.OnAck(i);
        }
        Assert.True(q.JpegQuality <= 55);
        Assert.True(q.Fps <= 20);
        q.SetPreset(QualityPreset.BestQuality);
        Assert.True(q.JpegQuality >= 70);
        Assert.True(q.BitrateBps >= AdaptiveLimits.Default.MaxBitrate / 4);
        q.SetPreset(QualityPreset.Balanced);
        Assert.InRange(q.JpegQuality, AdaptiveLimits.Default.MinJpegQuality, AdaptiveLimits.Default.MaxJpegQuality);
    }

    // ── Uçtan uca ────────────────────────────────────────────────────────────
    private static async Task<Harness> StartAsync(Permissions perms, FakeTools tools, IUnattendedAccess? ua = null)
    {
        var h = new Harness(FakeConsent.Accept(perms), unattended: ua);
        h.Agent.Tools = tools;
        return await Harness.StartAsync(h);
    }

    private static async Task<(ViewerSession V, ViewerRecorder R)> ConnectAsync(Harness h)
    {
        var v = await h.ConnectAsync();
        var r = new ViewerRecorder(v).Start();
        Assert.True((await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        await Wait.UntilAsync(() => v.HostTools is not null, "tools info");
        return (v, r);
    }

    [Fact]
    public async Task Tools_info_and_system_info_after_consent()
    {
        var tools = new FakeTools { Mac = "02-11-22-33-44-55" };
        await using var h = await StartAsync(Control, tools);
        var (v, _) = await ConnectAsync(h);
        await using var _v = v;
        Assert.Equal("02-11-22-33-44-55", v.HostTools!.MacAddress);
        Assert.True(v.HostTools.CanRestart);
        Assert.True(v.HostTools.CanLock);
        Assert.True(v.HostTools.SystemInfo);

        var info = await v.RequestSystemInfoAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.NotNull(info);
        Assert.Equal("TEST-PC", info!.MachineName);
        Assert.Contains("sysinfo", h.Audit.Names);
        Assert.True(v.BytesReceived > 0);
        // Hemen ikinci istek: hız sınırı (2 sn) → yanıt yok, istisna yok.
        Assert.Null(await v.RequestSystemInfoAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None));
    }

    [Fact]
    public async Task View_only_session_cannot_restart_or_lock()
    {
        var tools = new FakeTools();
        await using var h = await StartAsync(ViewOnly, tools);
        var (v, _) = await ConnectAsync(h);
        await using var _v = v;
        Assert.False(v.HostTools!.CanRestart);
        Assert.False(v.HostTools.CanLock);
        var local = await v.RequestRestartAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(RestartReasons.NoPermission, local.Reason); // ağa gitmedi

        v.EnforceLocalPermissions = false; // kötü niyetli viewer
        var remote = await v.RequestRestartAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.False(remote.Ok);
        Assert.Equal(RestartReasons.NoPermission, remote.Reason);
        await v.LockAsync();
        await Task.Delay(300);
        Assert.Equal(0, tools.Restarts);
        Assert.Equal(0, tools.Locks);
        Assert.Equal(0, tools.Confirms);
        Assert.Contains(h.Audit.Events, e => e.Event == "restart_denied" && e.Detail == RestartReasons.NoPermission);
    }

    [Fact]
    public async Task Restart_requires_host_confirmation_and_is_audited()
    {
        var tools = new FakeTools { Answer = false };
        await using var h = await StartAsync(Control, tools);
        var (v, r) = await ConnectAsync(h);
        await using var _v = v;

        var no = await v.RequestRestartAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.False(no.Ok);
        Assert.Equal(RestartReasons.Rejected, no.Reason);
        Assert.Equal(0, tools.Restarts);
        Assert.Equal("Ali", tools.LastPeer);

        tools.Answer = true;
        var yes = await v.RequestRestartAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.True(yes.Ok);
        Assert.True(v.RestartAccepted);
        await Wait.UntilAsync(() => tools.Restarts == 1, "restart");
        Assert.Equal(SessionToolReasons.Restart, await r.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("restart_request", h.Audit.Names);
        Assert.Contains(h.Audit.Events, e => e.Event == "restart" && e.Detail == "confirmed");
        Assert.Contains(h.Audit.Events, e => e.Event == "restart_denied" && e.Detail == RestartReasons.Rejected);
    }

    [Theory]
    [InlineData(RestartConfirmation.Busy, RestartReasons.Busy)]
    [InlineData(RestartConfirmation.Unavailable, RestartReasons.Unavailable)]
    public async Task Busy_or_missing_prompt_is_reported_as_such_not_as_rejected(RestartConfirmation answer, string reason)
    {
        var tools = new FakeTools { Override = answer };
        await using var h = await StartAsync(Control, tools);
        var (v, _) = await ConnectAsync(h);
        await using var _v = v;
        var res = await v.RequestRestartAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.False(res.Ok);
        Assert.Equal(reason, res.Reason);
        Assert.Equal(0, tools.Restarts);
        Assert.Contains(h.Audit.Events, e => e.Event == "restart_denied" && e.Detail == reason);
        Assert.DoesNotContain(h.Audit.Events, e => e.Detail == RestartReasons.Rejected);
    }

    [Fact]
    public async Task Unattended_restart_needs_owner_setting_and_never_prompts()
    {
        var ua = new GrantingUnattended();
        var tools = new FakeTools { Answer = true, UnattendedAllowed = false };
        await using (var h = await StartAsync(Control, tools, ua))
        {
            await using var v = await h.ConnectUnattendedAsync("herhangi-bir-sifre");
            var r = new ViewerRecorder(v).Start();
            Assert.True((await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
            await Wait.UntilAsync(() => v.HostTools is not null, "tools info");
            Assert.False(v.HostTools!.CanRestart);
            v.EnforceLocalPermissions = false;
            var res = await v.RequestRestartAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            Assert.Equal(RestartReasons.NoPermission, res.Reason);
            Assert.Equal(0, tools.Confirms); // katılımsızda kimseye sorulmaz
        }

        var allowed = new FakeTools { UnattendedAllowed = true };
        await using (var h = await StartAsync(Control, allowed, ua))
        {
            await using var v = await h.ConnectUnattendedAsync("herhangi-bir-sifre");
            var r = new ViewerRecorder(v).Start();
            Assert.True((await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
            await Wait.UntilAsync(() => v.HostTools is not null, "tools info");
            Assert.True(v.HostTools!.CanRestart);
            var res = await v.RequestRestartAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            Assert.True(res.Ok);
            await Wait.UntilAsync(() => allowed.Restarts == 1, "restart");
            Assert.Equal(0, allowed.Confirms);
            Assert.Contains(h.Audit.Events, e => e.Event == "restart" && e.Detail == "unattended");
        }
    }

    [Fact]
    public async Task Lock_and_quality_preset_reach_host()
    {
        var tools = new FakeTools();
        await using var h = await StartAsync(Control, tools);
        var (v, _) = await ConnectAsync(h);
        await using var _v = v;
        var state = new TaskCompletionSource<QualityState>(TaskCreationOptions.RunContinuationsAsynchronously);
        v.QualityStateReceived += s => state.TrySetResult(s);
        await v.SetQualityAsync(QualityPreset.Fastest);
        var s = await state.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(QualityPreset.Fastest, s.Preset);
        Assert.True(s.JpegQuality <= 55);
        Assert.Equal(QualityPreset.Fastest, v.HostQuality!.Preset);

        await v.LockAsync();
        await Wait.UntilAsync(() => tools.Locks == 1, "lock");
        await v.LockAsync(); // saniyede en fazla bir
        await Task.Delay(200);
        Assert.Equal(1, tools.Locks);
        Assert.Contains("lock", h.Audit.Names);
    }

    [Fact]
    public async Task Host_without_tools_sends_no_tools_info()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Control));
        await using var v = await h.ConnectAsync();
        var r = new ViewerRecorder(v).Start();
        await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Wait.UntilAsync(() => !r.Tiles.IsEmpty, "tiles");
        Assert.Null(v.HostTools);
        Assert.Null(await v.RequestSystemInfoAsync(TimeSpan.FromMilliseconds(500), CancellationToken.None));
    }

    [Fact]
    public async Task Service_mode_asks_ui_agent_and_rejects_without_one()
    {
        var uiTools = new FakeToolsUi { Answer = true };
        using var hub = new AgentHub(() => true, "ServisPC", new RawEncoder());
        var tools = new ProxyTools(() => AgentToolsUi.For(hub));
        // Arayüz ajanı yokken: kimse sorulamaz → "unavailable" (sessiz kabul yok).
        Assert.Null(AgentToolsUi.For(hub));
        Assert.Equal(RestartConfirmation.Unavailable, await tools.ConfirmRestartAsync("Ali", CancellationToken.None));

        using var cts = new CancellationTokenSource();
        var (svc, agt) = await PipePair();
        var link = hub.RunLinkAsync(svc, AgentRole.Ui, (pid, session) => pid == 4343 && session == 1, cts.Token);
        var server = new UiAgentServer(agt, new UiAgentServices
        {
            Clipboard = new FakeClipboard(),
            Consent = FakeConsent.Reject(),
            Indicator = new NullIndicator(),
            Tools = uiTools,
        }, 4343, 1);
        var run = server.RunAsync(CancellationToken.None);
        await using var _s = server;
        await Wait.UntilAsync(() => hub.Ui is not null, "ui agent linked");

        Assert.Equal(RestartConfirmation.Yes, await tools.ConfirmRestartAsync("Ali\u202E", CancellationToken.None));
        Assert.Equal("Ali", uiTools.LastPeer); // ad ajanda da temizlenir
        uiTools.Answer = false;
        Assert.Equal(RestartConfirmation.No, await tools.ConfirmRestartAsync("Ali", CancellationToken.None));
        // Hata avı 2: ajandaki pencere meşgul → "busy" ayrı iletilir (Hayır sayılmaz).
        uiTools.Override = RestartConfirmation.Busy;
        Assert.Equal(RestartConfirmation.Busy, await tools.ConfirmRestartAsync("Ali", CancellationToken.None));
        uiTools.Override = null;
        AgentToolsUi.For(hub)!.LockWorkstation();
        await Wait.UntilAsync(() => uiTools.Locks == 1, "lock via ui agent");

        // İptal: pencere kapanır, yanıt Hayır.
        uiTools.Block = true;
        using var cancel = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AgentToolsUi.For(hub)!.ConfirmRestartAsync("Ali", cancel.Token));
        await Wait.UntilAsync(() => uiTools.Cancelled == 1, "dialog cancelled");

        await cts.CancelAsync();
        await link.WaitAsync(TimeSpan.FromSeconds(10));
        // Servis ucu kapanınca Windows soketi RST ile kesebilir (okunmamış veri): ajan döngüsünün G/Ç hatasıyla bitmesi
        // burada beklenen bir kapanıştır; testin konusu yeniden başlatma yanıtlarıdır.
        try { await run.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (IOException) { }
    }

    private static async Task<(Stream Service, Stream Agent)> PipePair()
    {
        using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var client = new System.Net.Sockets.TcpClient { NoDelay = true };
        var accept = l.AcceptTcpClientAsync();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, ((System.Net.IPEndPoint)l.LocalEndpoint).Port);
        var server = await accept;
        return (server.GetStream(), client.GetStream());
    }

    private sealed class ProxyTools(Func<IHostToolsUi?> ui)
    {
        public Task<RestartConfirmation> ConfirmRestartAsync(string peer, CancellationToken ct) =>
            ui() is { } u ? u.ConfirmRestartAsync(peer, ct) : Task.FromResult(RestartConfirmation.Unavailable);
    }

    private sealed class NullIndicator : ISessionIndicator
    {
        public event Action? DisconnectRequested { add { } remove { } }
        public void Show(SessionInfo session) { }
        public void Hide(string reason) { }
    }

    private sealed class FakeToolsUi : IHostToolsUi
    {
        private int _locks, _cancelled;
        public volatile bool Answer;
        public volatile bool Block;
        public RestartConfirmation? Override { get; set; }
        public string? LastPeer { get; private set; }
        public int Locks => Volatile.Read(ref _locks);
        public int Cancelled => Volatile.Read(ref _cancelled);

        public async Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct)
        {
            LastPeer = peerName;
            if (Block)
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { Interlocked.Increment(ref _cancelled); throw; }
            }
            return Override ?? (Answer ? RestartConfirmation.Yes : RestartConfirmation.No);
        }

        public void LockWorkstation() => Interlocked.Increment(ref _locks);
    }

    private sealed class GrantingUnattended : IUnattendedAccess
    {
        public UnattendedDecision Authenticate(byte[] viewerSpkiSha256, string password) =>
            new(UnattendedOutcome.Granted, new Permissions(true, true, true), "ok");
        public void AllowDevice(byte[] viewerSpkiSha256, string displayName) { }
    }
}

internal sealed class FakeTools : IHostSessionTools
{
    private int _restarts, _locks, _confirms;
    public string? Mac { get; set; } = "02-00-00-00-00-01";
    public volatile bool Answer = true;
    /// <summary>Hata avı 2: verilirse <see cref="Answer"/> yerine döner (meşgul / arayüz yok).</summary>
    public RestartConfirmation? Override { get; set; }
    public bool UnattendedAllowed { get; set; }
    public int Restarts => Volatile.Read(ref _restarts);
    public int Locks => Volatile.Read(ref _locks);
    public int Confirms => Volatile.Read(ref _confirms);
    public string? LastPeer { get; private set; }
    public ConcurrentQueue<IReadOnlyList<MonitorInfo>> DisplayRequests { get; } = new();

    public RemoteSystemInfo GetSystemInfo(IReadOnlyList<MonitorInfo> displays)
    {
        DisplayRequests.Enqueue(displays);
        return SystemInfoBasics.Collect(displays, "ali") with { MachineName = "TEST-PC" };
    }

    public string? GetMacAddress() => Mac;
    public bool CanRestart => true;
    public bool UnattendedRestartAllowed => UnattendedAllowed;

    public Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct)
    {
        Interlocked.Increment(ref _confirms);
        LastPeer = peerName;
        return Task.FromResult(Override ?? (Answer ? RestartConfirmation.Yes : RestartConfirmation.No));
    }

    public void Restart() => Interlocked.Increment(ref _restarts);
    public bool CanLock => true;
    public void LockWorkstation() => Interlocked.Increment(ref _locks);
}
