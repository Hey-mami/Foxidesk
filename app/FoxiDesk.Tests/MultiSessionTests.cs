using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S5-4: aynı host'a aynı anda birden fazla izleyici (her biri kendi onayıyla), paylaşılan yakalama.</summary>
public sealed class MultiSessionTests
{
    private static readonly Permissions All = new(true, true, true);
    private static readonly Permissions ViewOnly = new(true, false, false);

    /// <summary>Ada göre karar veren onay: "Ali" → tümü, "Veli" → yalnızca izleme, diğerleri → ret.</summary>
    private static FakeConsent ByName() => new((req, _) => Task.FromResult(req.PeerName switch
    {
        "Ali" => new ConsentResult(true, All),
        "Veli" => new ConsentResult(true, ViewOnly),
        _ => new ConsentResult(false, Permissions.None),
    }));

    private sealed class Viewer : IAsyncDisposable
    {
        public required SoftwareDeviceIdentity Identity { get; init; }
        public required ViewerSession Session { get; init; }
        public required ViewerRecorder Rec { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            Identity.Dispose();
        }
    }

    private static async Task<Viewer> LanViewer(LanHarness h, string name)
    {
        var id = SoftwareDeviceIdentity.CreateEphemeral();
        var s = await ViewerConnector.ConnectLanAsync(h.Endpoint, h.Agent.Id, id, name, new MemoryKnownHosts(),
            TestTimings.Fast, CancellationToken.None);
        return new Viewer { Identity = id, Session = s, Rec = new ViewerRecorder(s).Start() };
    }

    private static async Task<Viewer> RelayViewer(Harness h, string name)
    {
        var id = SoftwareDeviceIdentity.CreateEphemeral();
        var s = await ViewerConnector.ConnectAsync(h.Relay.Endpoint, id, h.HostId, name, new MemoryKnownHosts(),
            TestTimings.Fast, CancellationToken.None);
        return new Viewer { Identity = id, Session = s, Rec = new ViewerRecorder(s).Start() };
    }

    private static Task<ConsentResult> ConsentOf(Viewer v) => v.Rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public async Task Two_viewers_each_get_own_consent_rejected_one_does_not_piggyback()
    {
        await using var h = await LanHarness.StartAsync(ByName());
        await using var a = await LanViewer(h, "Ali");
        Assert.True((await ConsentOf(a)).Accepted);
        await Wait.UntilAsync(() => !a.Rec.Tiles.IsEmpty, "Ali görüntü alıyor");

        // İkinci izleyici, ilk oturum kabul edilmiş olsa da KENDİ onayından geçer ve reddedilir.
        await using var b = await LanViewer(h, "Mallory");
        var cb = await ConsentOf(b);
        Assert.False(cb.Accepted);
        Assert.Equal(Permissions.None, cb.Permissions);
        Assert.Equal("rejected", await b.Rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(b.Rec.Tiles);
        Assert.Equal(2, ((FakeConsent)h.Platform.Consent).Requests.Count);
        Assert.Equal(["Ali", "Mallory"], ((FakeConsent)h.Platform.Consent).Requests.Select(r => r.PeerName));

        // İlk oturum etkilenmez.
        int before = a.Rec.Tiles.Count;
        await Wait.UntilAsync(() => a.Rec.Tiles.Count > before + 2, "Ali hâlâ kare alıyor");
        Assert.False(a.Rec.Closed.Task.IsCompleted);
        Assert.Single(h.Agent.ActiveSessions);
    }

    [Fact]
    public async Task Two_accepted_viewers_share_one_capturer_and_both_get_frames()
    {
        await using var h = await Harness.StartAsync(ByName());
        await using var a = await RelayViewer(h, "Ali");
        await using var b = await RelayViewer(h, "Veli");
        Assert.True((await ConsentOf(a)).Accepted);
        Assert.True((await ConsentOf(b)).Accepted);
        Assert.Equal(All, a.Session.Permissions);
        Assert.Equal(ViewOnly, b.Session.Permissions);

        await Wait.UntilAsync(() => a.Rec.Tiles.Count > 3 && b.Rec.Tiles.Count > 3, "iki izleyici de kare alıyor");
        Assert.Equal(1, h.Platform.CapturersCreated); // yakalama paylaşılır
        Assert.Equal(HostAgentStatus.InSession, h.Agent.Status);
        Assert.Equal(2, h.Agent.ActiveSessions.Count);
        Assert.Equal(2, h.Started.Count);
        // Her ikisi de ekran bilgisi ve imleç şeklini aldı (geç katılan dahil).
        Assert.NotEmpty(a.Rec.ScreenInfos);
        Assert.NotEmpty(b.Rec.ScreenInfos);
        await Wait.UntilAsync(() => a.Rec.Cursors.Any(c => c.Shape is not null) && b.Rec.Cursors.Any(c => c.Shape is not null), "imleç şekli");

        // Denetim kayıtları oturum kimliğiyle ayrılır.
        var ids = h.Audit.Events.Where(e => e.Event == "start").Select(e => e.SessionId).ToList();
        Assert.Equal(2, ids.Distinct().Count());
        Assert.All(ids, id => Assert.False(string.IsNullOrEmpty(id)));
        // SessionInfo.PeerId: izleyicinin doğrulanmış anahtarından türetilen 9 haneli ID.
        var infoA = h.Agent.ActiveSessions.Single(i => i.PeerName == "Ali");
        Assert.Equal(LanId.For(a.Identity), infoA.PeerId);
    }

    [Fact]
    public async Task Input_follows_each_viewers_own_permissions()
    {
        await using var h = await Harness.StartAsync(ByName());
        await using var a = await RelayViewer(h, "Ali");
        await using var b = await RelayViewer(h, "Veli");
        await ConsentOf(a);
        await ConsentOf(b);
        await Wait.UntilAsync(() => !a.Rec.ScreenInfos.IsEmpty && !b.Rec.ScreenInfos.IsEmpty, "ekran bilgisi");
        await Wait.UntilAsync(() => h.Agent.Sessions.Count == 2 && h.Agent.Status == HostAgentStatus.InSession, "iki oturum");

        await b.Session.SendKeyAsync(0x20, false, false); // Veli: yalnızca izleme → yok sayılır
        await b.Session.SendTextAsync("veli");
        await a.Session.SendKeyAsync(0x1E, false, false); // Ali: kontrol izni var
        await a.Session.SendTextAsync("ali");
        await Wait.UntilAsync(() => h.Platform.RecordingInput.Events.Contains("text:ali"), "Ali girdisi");
        await Task.Delay(200);
        Assert.Contains("key:30:False:False", h.Platform.RecordingInput.Events);
        Assert.DoesNotContain("key:32:False:False", h.Platform.RecordingInput.Events);
        Assert.DoesNotContain("text:veli", h.Platform.RecordingInput.Events);
    }

    [Fact]
    public async Task Disconnecting_one_viewer_keeps_the_other()
    {
        await using var h = await LanHarness.StartAsync(ByName());
        await using var a = await LanViewer(h, "Ali");
        await using var b = await LanViewer(h, "Veli");
        await ConsentOf(a);
        await ConsentOf(b);
        await Wait.UntilAsync(() => h.Agent.ActiveSessions.Count == 2, "iki oturum");
        await Wait.UntilAsync(() => !a.Rec.Tiles.IsEmpty && !b.Rec.Tiles.IsEmpty, "kareler");

        var veli = h.Agent.ActiveSessions.Single(i => i.PeerName == "Veli");
        Assert.True(h.Agent.DisconnectSession(veli.SessionId));
        Assert.Equal("user", await b.Rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await Wait.UntilAsync(() => h.Agent.ActiveSessions.Count == 1, "bir oturum kaldı");
        Assert.False(h.Agent.DisconnectSession(veli.SessionId)); // artık yok

        int before = a.Rec.Tiles.Count;
        await Wait.UntilAsync(() => a.Rec.Tiles.Count > before + 2, "Ali hâlâ kare alıyor");
        Assert.False(a.Rec.Closed.Task.IsCompleted);
        Assert.Equal(HostAgentStatus.InSession, h.Agent.Status);
        Assert.Equal(1, h.Agent.Screens.ActiveFeeds);
        Assert.Equal(1, h.Platform.CapturersCreated);
        Assert.Equal(0, h.Platform.CapturersDisposed);

        // "Hepsini kes": kalan oturum da biter, yakalayıcı kapanır.
        h.Agent.DisconnectActiveSession();
        Assert.Equal("user", await a.Rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await Wait.UntilAsync(() => h.Agent.Status == HostAgentStatus.Online && !h.Agent.HasActiveSession, "online");
        Assert.Equal(0, h.Agent.Screens.ActiveFeeds);
        Assert.Equal(1, h.Platform.CapturersDisposed);
    }

    [Fact]
    public async Task Limit_reached_gives_busy_without_consent_prompt()
    {
        await using var h = await LanHarness.StartAsync(ByName());
        Assert.Equal(HostAgent.DefaultMaxSessions, h.Agent.MaxSessions);
        await using var a = await LanViewer(h, "Ali");
        await using var b = await LanViewer(h, "Veli");
        await ConsentOf(a);
        await ConsentOf(b);

        await using var c = await LanViewer(h, "Ali");
        Assert.False((await ConsentOf(c)).Accepted);
        Assert.Equal("busy", await c.Rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(2, ((FakeConsent)h.Platform.Consent).Requests.Count); // üçüncü için pencere açılmadı
        Assert.Contains(h.Audit.Events, e => e.Event == "reject" && e.Detail == "busy");

        // Sınır yükseltilince yeni izleyici kabul edilir; üst sınır 4.
        h.Agent.MaxSessions = 99;
        Assert.Equal(HostAgent.MaxSessionsLimit, h.Agent.MaxSessions);
        h.Agent.MaxSessions = 0;
        Assert.Equal(1, h.Agent.MaxSessions);
        h.Agent.MaxSessions = 3;
        await using var d = await LanViewer(h, "Veli");
        Assert.True((await ConsentOf(d)).Accepted);
        await Wait.UntilAsync(() => h.Agent.ActiveSessions.Count == 3, "üç oturum");
    }

    [Fact]
    public async Task Pending_consent_counts_toward_limit()
    {
        // Onay bekleyen istekler sınıra sayılır: aynı anda onay penceresi yağdırılamaz.
        var gate = new TaskCompletionSource<ConsentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await LanHarness.StartAsync(new FakeConsent((_, ct) => gate.Task.WaitAsync(ct)));
        h.Agent.MaxSessions = 2;
        await using var a = await LanViewer(h, "a");
        await using var b = await LanViewer(h, "b");
        await Wait.UntilAsync(() => ((FakeConsent)h.Platform.Consent).Requests.Count == 2, "iki onay bekliyor");
        await using var c = await LanViewer(h, "c");
        Assert.Equal("busy", await c.Rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        gate.SetResult(new ConsentResult(true, ViewOnly));
        Assert.True((await ConsentOf(a)).Accepted);
        Assert.True((await ConsentOf(b)).Accepted);
    }

    [Fact]
    public async Task Viewer_on_other_monitor_gets_own_capturer_and_others_are_unaffected()
    {
        await using var h = await LanHarness.StartAsync(ByName());
        await using var a = await LanViewer(h, "Ali");
        await using var b = await LanViewer(h, "Veli");
        await ConsentOf(a);
        await ConsentOf(b);
        await Wait.UntilAsync(() => !a.Rec.Tiles.IsEmpty && !b.Rec.Tiles.IsEmpty, "kareler");
        Assert.Equal(1, h.Platform.CapturersCreated);

        await b.Session.SelectMonitorAsync(1);
        await Wait.UntilAsync(() => b.Rec.ScreenInfos.Any(s => s.Active == 1), "Veli monitör 1");
        await Wait.UntilAsync(() => b.Rec.Tiles.Any(t => t.ScreenWidth == 128), "Veli monitör 1 karesi");
        Assert.Equal(2, h.Platform.CapturersCreated);
        Assert.Equal(2, h.Agent.Screens.ActiveFeeds);
        Assert.DoesNotContain(a.Rec.ScreenInfos, s => s.Active == 1);
        int before = a.Rec.Tiles.Count;
        await Wait.UntilAsync(() => a.Rec.Tiles.Count > before + 2, "Ali hâlâ monitör 0");
        Assert.All(a.Rec.Tiles, t => Assert.Equal(256, t.ScreenWidth));

        // Ali de monitör 1'e geçerse aynı yakalayıcıyı paylaşır; boşta kalan yakalayıcı kapanır.
        await a.Session.SelectMonitorAsync(1);
        await Wait.UntilAsync(() => a.Rec.ScreenInfos.Any(s => s.Active == 1), "Ali monitör 1");
        await Wait.UntilAsync(() => h.Agent.Screens.ActiveFeeds == 1, "tek yakalayıcı");
        Assert.Equal(2, h.Platform.CapturersCreated);
        Assert.Equal(1, h.Platform.CapturersDisposed);
    }

    [Fact]
    public async Task Single_viewer_switching_monitor_reuses_capturer()
    {
        await using var h = await LanHarness.StartAsync(ByName());
        await using var a = await LanViewer(h, "Ali");
        await ConsentOf(a);
        await Wait.UntilAsync(() => !a.Rec.Tiles.IsEmpty, "kareler");
        await a.Session.SelectMonitorAsync(1);
        await Wait.UntilAsync(() => a.Rec.Tiles.Any(t => t.ScreenWidth == 128), "monitör 1 karesi");
        Assert.Equal(1, h.Platform.CapturersCreated); // tek izleyici: yakalayıcı monitör değiştirir (servis modu ile uyumlu)
    }

    // ── S6-0 bağımsız inceleme bulguları ─────────────────────────────────────
    private static FakeConsent AcceptAll() => new((_, _) => Task.FromResult(new ConsentResult(true, All)));

    [Fact]
    public async Task Second_viewer_starts_on_primary_monitor_not_on_first_viewers_choice()
    {
        await using var h = await LanHarness.StartAsync(AcceptAll());
        await using var a = await LanViewer(h, "Ali");
        await ConsentOf(a);
        await Wait.UntilAsync(() => !a.Rec.Tiles.IsEmpty, "kareler");
        await a.Session.SelectMonitorAsync(1);
        await Wait.UntilAsync(() => a.Rec.Tiles.Any(t => t.ScreenWidth == 128), "Ali monitör 1");

        await using var b = await LanViewer(h, "Veli");
        await ConsentOf(b);
        await Wait.UntilAsync(() => !b.Rec.ScreenInfos.IsEmpty, "Veli ekran bilgisi");
        Assert.True(b.Rec.ScreenInfos.TryPeek(out var first));
        Assert.Equal(0, first.Active); // birincil monitör; Ali'nin seçimi devralınmaz
        Assert.Equal(2, h.Agent.Screens.ActiveFeeds);
    }

    [Fact]
    public async Task One_viewer_leaving_does_not_release_keys_held_by_other_viewer()
    {
        await using var h = await LanHarness.StartAsync(AcceptAll());
        await using var a = await LanViewer(h, "Ali");
        await using var b = await LanViewer(h, "Veli");
        await ConsentOf(a);
        await ConsentOf(b);
        await Wait.UntilAsync(() => h.Agent.ActiveSessions.Count == 2, "iki oturum");
        await Wait.UntilAsync(() => !a.Rec.ScreenInfos.IsEmpty, "Ali ekran bilgisi");
        var input = h.Platform.RecordingInput.Events;
        await b.Session.SendKeyAsync(0x2A, false, false); // Veli Shift'e basılı tutuyor
        await a.Session.SendKeyAsync(0x1D, false, false); // Ali Ctrl'e basılı tutuyor
        await a.Session.SendMouseAsync(new MouseInput(MouseKind.Down, MouseButton.Left, 100, 200, 0));
        await Wait.UntilAsync(() => input.Contains("key:42:False:False") && input.Contains("mouse:Down:Left:100:200:0:m0"), "basılı tuşlar");

        await a.Session.DisposeAsync(); // Ali ayrılıyor
        await Wait.UntilAsync(() => h.Agent.ActiveSessions.Count == 1, "bir oturum");
        await Wait.UntilAsync(() => input.Contains("key:29:True:False") && input.Contains("mouse:Up:Left:100:200:0:m0"),
            "yalnızca Ali'nin tuşları bırakıldı");
        await Task.Delay(200);
        Assert.DoesNotContain("releaseAll", input); // Veli'nin Shift'i basılı kalır
        Assert.DoesNotContain("key:42:True:False", input);

        // Son kontrol oturumu bitince genel "hepsini bırak" yine yapılır.
        await b.Session.DisposeAsync();
        await Wait.UntilAsync(() => input.Contains("releaseAll"), "son oturum: hepsini bırak");
    }
}
