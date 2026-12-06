using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Policy;
using FoxiDesk.Core.Session;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S6-2: merkezi ilke (Grup İlkesi) — okuma, öncelik ve host tarafında yaptırım.</summary>
public sealed class PolicyTests
{
    private static readonly Permissions All = new(true, true, true, FileTransfer: true, FileRead: true);
    private static readonly Permissions Control = new(true, true, false);

    // ── Okuma ve öncelik ─────────────────────────────────────────────────────
    [Fact]
    public void Empty_or_missing_source_is_unmanaged_and_keeps_defaults()
    {
        foreach (var p in new[] { HostPolicy.Read(null), HostPolicy.Read(new MemoryPolicySource()) })
        {
            Assert.Same(HostPolicy.None, p);
            Assert.False(p.IsManaged);
            Assert.True(p.IncomingAllowed);
            Assert.True(p.UnattendedAllowed); // yerel yönetici karar verir (varsayılan kapalı ayar UnattendedAccess'te)
            Assert.True(p.FileTransferAllowed);
            Assert.True(p.FileReadAllowed);
            Assert.True(p.ChatAllowed);
            Assert.True(p.AnnotationAllowed);
            Assert.True(p.SessionToolsAllowed);
            Assert.True(p.RemoteRestartAllowed);
            Assert.False(p.LanNameBroadcastAllowed); // S6-4: varsayılan KAPALI
            Assert.Equal(3, p.EffectiveMaxViewers(3));
            Assert.Equal(All, p.Restrict(All));
            Assert.Empty(p.Describe());
        }
    }

    [Fact]
    public void Policy_values_override_user_settings()
    {
        var src = new MemoryPolicySource()
            .Set(PolicyNames.DisableIncoming, 1)
            .Set(PolicyNames.AllowUnattended, 0)
            .Set(PolicyNames.AllowFileTransfer, 0)
            .Set(PolicyNames.AllowFileRead, 0)
            .Set(PolicyNames.MaxViewers, 1)
            .Set(PolicyNames.AllowChat, 0)
            .Set(PolicyNames.AllowAnnotation, 0)
            .Set(PolicyNames.AllowSessionTools, 1)
            .Set(PolicyNames.AllowRemoteRestart, 0)
            .Set(PolicyNames.AllowLanNameBroadcast, 1);
        var p = HostPolicy.Read(src);
        Assert.True(p.IsManaged);
        Assert.False(p.IncomingAllowed);
        Assert.False(p.UnattendedAllowed);
        Assert.False(p.ChatAllowed);
        Assert.False(p.AnnotationAllowed);
        Assert.True(p.SessionToolsAllowed);
        Assert.False(p.RemoteRestartAllowed);
        Assert.True(p.LanNameBroadcastAllowed);
        Assert.Equal(1, p.EffectiveMaxViewers(4)); // ilke kullanıcı seçiminin üstünde
        var r = p.Restrict(All);
        Assert.False(r.FileTransfer);
        Assert.False(r.FileRead);
        Assert.True(r.Control); // ilke yalnızca kendi alanını kısıtlar
        Assert.Equal(10, p.Describe().Count);
        Assert.Contains("Dosya alabilir: kapalı", p.Describe());
    }

    [Fact]
    public void Allow_policies_never_widen_permissions()
    {
        var p = HostPolicy.Read(new MemoryPolicySource().Set(PolicyNames.AllowFileRead, 1).Set(PolicyNames.AllowFileTransfer, 1));
        Assert.Equal(Control, p.Restrict(Control)); // onayda verilmeyen izin ilkeyle açılmaz
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-3, null)]
    [InlineData(1, 1)]
    [InlineData(4, 4)]
    [InlineData(99, 4)]
    public void MaxViewers_is_clamped(int raw, int? expected) =>
        Assert.Equal(expected, HostPolicy.Read(new MemoryPolicySource().Set(PolicyNames.MaxViewers, raw)).MaxViewers);

    [Fact]
    public void Max_viewers_policy_overrides_user_choice_but_is_a_ceiling_on_the_agent()
    {
        var p4 = HostPolicy.Read(new MemoryPolicySource().Set(PolicyNames.MaxViewers, 4));
        Assert.Equal(4, p4.EffectiveMaxViewers(2)); // arayüz: kullanıcının 2'sinin yerine 4
        Assert.Equal(1, p4.CapSessions(1));         // servis modu tek oturum: ilke onu genişletmez
        var p1 = HostPolicy.Read(new MemoryPolicySource().Set(PolicyNames.MaxViewers, 1));
        Assert.Equal(1, p1.CapSessions(4));
        Assert.Equal(3, HostPolicy.None.CapSessions(3));
    }

    [Fact]
    public void Any_nonzero_dword_is_true_and_tools_off_disables_restart()
    {
        var p = HostPolicy.Read(new MemoryPolicySource().Set(PolicyNames.AllowRemoteRestart, 7).Set(PolicyNames.AllowSessionTools, 0));
        Assert.True(p.AllowRemoteRestart);
        Assert.False(p.RemoteRestartAllowed); // araçlar kapalıysa yeniden başlatma da kapalı
    }

    [Fact]
    public void Throwing_source_is_treated_as_not_configured()
    {
        var p = HostPolicy.Read(new ThrowingSource());
        Assert.Same(HostPolicy.None, p);
    }

    [Fact]
    public void Policy_names_match_admx()
    {
        // ADMX'teki valueName'ler kod sabitleriyle birebir aynı olmalı (deploy/gpo).
        var admx = File.ReadAllText(Path.Combine(RepoRoot(), "deploy", "gpo", FoxiDesk.Core.Brand.ProductName + ".admx"));
        foreach (var f in typeof(PolicyNames).GetFields().Where(f => f.IsLiteral))
            Assert.Contains($"valueName=\"{f.GetRawConstantValue()}\"", admx, StringComparison.Ordinal);
        Assert.Contains($"key=\"{PolicyNames.RegistrySubKey}\"", admx, StringComparison.Ordinal);
        // Her $(string.X) / $(presentation.X) başvurusu her iki dilde de tanımlı olmalı (yoksa GPMC şablonu yüklemez).
        var refs = System.Text.RegularExpressions.Regex.Matches(admx, @"\$\((string|presentation)\.([A-Za-z0-9_]+)\)")
            .Select(m => (Kind: m.Groups[1].Value, Id: m.Groups[2].Value)).Distinct().ToList();
        Assert.NotEmpty(refs);
        foreach (var lang in new[] { "tr-TR", "en-US" })
        {
            var path = Path.Combine(RepoRoot(), "deploy", "gpo", lang, FoxiDesk.Core.Brand.ProductName + ".adml");
            var doc = System.Xml.Linq.XDocument.Load(path);
            var ids = doc.Descendants().Where(e => e.Name.LocalName is "string" or "presentation")
                .Select(e => (Kind: e.Name.LocalName, Id: (string?)e.Attribute("id") ?? "")).ToHashSet();
            foreach (var r in refs)
                Assert.True(ids.Contains(r), $"{lang}: {r.Kind}.{r.Id} eksik");
        }
        System.Xml.Linq.XDocument.Parse(admx); // geçerli XML
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "FoxiDesk.sln")))
            d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("FoxiDesk.sln bulunamadı");
    }

    private sealed class ThrowingSource : IPolicySource
    {
        public int? GetInt(string name) => throw new UnauthorizedAccessException();
        public string? GetString(string name) => throw new UnauthorizedAccessException();
    }

    // ── Host tarafında yaptırım (uçtan uca) ──────────────────────────────────
    private static Func<HostPolicy> Policy(MemoryPolicySource src) => () => HostPolicy.Read(src);

    [Fact]
    public async Task Disabled_incoming_rejects_without_asking_user_and_is_audited()
    {
        var consent = FakeConsent.Accept(All);
        await using var h = await Harness.StartAsync(new Harness(consent) { Agent = { Policy = Policy(new MemoryPolicySource().Set(PolicyNames.DisableIncoming, 1)) } });
        await using var v = await h.ConnectAsync();
        var r = new ViewerRecorder(v).Start();
        Assert.False((await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.Equal(CloseReasons.Rejected, await r.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(consent.Requests); // kullanıcıya sorulmadı
        Assert.Empty(r.Tiles);
        Assert.Contains(h.Audit.Events, e => e.Event == "reject" && e.Detail == "policy");
        Assert.Equal("?", v.PeerName); // hata avı 2: ret öncesi HELLO'da ad gönderilmez (boş ad viewer'da "?" = ad yok)
    }

    [Fact]
    public async Task Host_name_is_sent_when_incoming_is_allowed()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(All));
        await using var v = await h.ConnectAsync();
        Assert.Equal("HostPC", v.PeerName);
    }

    [Fact]
    public async Task Policy_is_reread_per_connection()
    {
        var src = new MemoryPolicySource().Set(PolicyNames.DisableIncoming, 1);
        var consent = FakeConsent.Accept(Control);
        await using var h = await Harness.StartAsync(new Harness(consent) { Agent = { Policy = Policy(src) } });
        await using (var v1 = await h.ConnectAsync())
        {
            var r1 = new ViewerRecorder(v1).Start();
            Assert.False((await r1.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        }
        src.Remove(PolicyNames.DisableIncoming); // GPO yenilendi
        await using var v2 = await h.ConnectAsync();
        var r2 = new ViewerRecorder(v2).Start();
        Assert.True((await r2.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
    }

    [Fact]
    public async Task File_permissions_are_clamped_even_if_consent_grants_them()
    {
        var consent = FakeConsent.Accept(All);
        var h0 = new Harness(consent) { Agent = { Policy = Policy(new MemoryPolicySource().Set(PolicyNames.AllowFileRead, 0).Set(PolicyNames.AllowFileTransfer, 0)) } };
        h0.Platform.FileRoots = new FileRootList([new FileRoot("T", "Geçici", Path.GetTempPath())], []);
        await using var h = await Harness.StartAsync(h0);
        await using var v = await h.ConnectAsync();
        var r = new ViewerRecorder(v).Start();
        var c = await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(c.Accepted);
        Assert.False(c.Permissions.FileRead);
        Assert.False(c.Permissions.FileTransfer);
        Assert.True(c.Permissions.Control);
        var req = Assert.Single(consent.Requests);
        Assert.False(req.OfferFileRead);      // onay panelinde seçenek gösterilmez
        Assert.False(req.OfferFileTransfer);
        // Oturum sırasında da açılamaz.
        await Wait.UntilAsync(() => h.Agent.ActiveSessions.Count == 1, "oturum");
        var sid = h.Sessions.Single().SessionId;
        Assert.False(h.Agent.SetFileReadAllowed(sid, true));
        Assert.False(h.Sessions.Single().Info!.Permissions.FileRead);
    }

    [Fact]
    public async Task Max_viewers_policy_limits_concurrent_sessions()
    {
        var consent = FakeConsent.Accept(Control);
        var h0 = new Harness(consent) { Agent = { Policy = Policy(new MemoryPolicySource().Set(PolicyNames.MaxViewers, 1)) } };
        h0.Agent.MaxSessions = 4; // kullanıcı 4 seçmiş; ilke 1
        await using var h = await Harness.StartAsync(h0);
        await using var a = await h.ConnectAsync("Ali");
        var ra = new ViewerRecorder(a).Start();
        Assert.True((await ra.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        await using var b = await h.ConnectAsync("Veli");
        var rb = new ViewerRecorder(b).Start();
        Assert.False((await rb.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.Equal(CloseReasons.Busy, await rb.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Chat_annotation_tools_and_unattended_are_withdrawn_by_policy()
    {
        var src = new MemoryPolicySource()
            .Set(PolicyNames.AllowChat, 0).Set(PolicyNames.AllowAnnotation, 0)
            .Set(PolicyNames.AllowSessionTools, 0).Set(PolicyNames.AllowUnattended, 0);
        var h0 = new Harness(FakeConsent.Accept(Control), unattended: new GrantAll(), collab: true) { Agent = { Policy = Policy(src) } };
        h0.Agent.Tools = new FakeTools();
        await using var h = await Harness.StartAsync(h0);

        await using var v = await h.ConnectAsync();
        var r = new ViewerRecorder(v).Start();
        Assert.True((await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.False(v.PeerSupportsChat);
        Assert.False(v.PeerSupportsAnnotation);
        // Hata avı 2: bant düğmeleri oturuma özgü değeri kullanır (ajan geneli ChatEnabled/AnnotationSupported true olsa da).
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");
        var sid = h.Started.First().SessionId;
        Assert.True(h.Agent.ChatEnabled);
        Assert.False(h.Agent.IsChatAvailable(sid));
        Assert.False(h.Agent.IsAnnotationAvailable(sid));
        await Task.Delay(300);
        Assert.Null(v.HostTools); // TOOLS_INFO gönderilmedi
        Assert.False(Assert.Single(((FakeConsent)h.Platform.Consent).Requests).OfferUnattendedAllowlist);
        await v.DisposeAsync();

        // Katılımsız: doğru şifre bile olsa ilke yasaklıyorsa reddedilir.
        await using var u = await h.ConnectUnattendedAsync("dogru-sifre");
        var ru = new ViewerRecorder(u).Start();
        Assert.False((await ru.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.Equal(CloseReasons.UnattendedDenied, await ru.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Remote_restart_policy_blocks_without_prompting()
    {
        var tools = new FakeTools { Answer = true };
        var h0 = new Harness(FakeConsent.Accept(Control)) { Agent = { Policy = Policy(new MemoryPolicySource().Set(PolicyNames.AllowRemoteRestart, 0)) } };
        h0.Agent.Tools = tools;
        await using var h = await Harness.StartAsync(h0);
        await using var v = await h.ConnectAsync();
        var r = new ViewerRecorder(v).Start();
        Assert.True((await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        await Wait.UntilAsync(() => v.HostTools is not null, "tools info");
        Assert.False(v.HostTools!.CanRestart);
        Assert.True(v.HostTools.CanLock); // diğer araçlar açık
        v.EnforceLocalPermissions = false; // kötü niyetli viewer yine de ister
        var res = await v.RequestRestartAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.False(res.Ok);
        Assert.Equal(RestartReasons.NoPermission, res.Reason);
        Assert.Equal(0, tools.Confirms);
        Assert.Equal(0, tools.Restarts);
    }

    [Fact]
    public async Task Throwing_policy_provider_falls_back_to_unmanaged()
    {
        var h0 = new Harness(FakeConsent.Accept(Control)) { Agent = { Policy = () => throw new InvalidOperationException("x") } };
        await using var h = await Harness.StartAsync(h0);
        await using var v = await h.ConnectAsync();
        var r = new ViewerRecorder(v).Start();
        Assert.True((await r.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
    }

    private sealed class GrantAll : IUnattendedAccess
    {
        public UnattendedDecision Authenticate(byte[] viewerSpkiSha256, string password) =>
            new(UnattendedOutcome.Granted, new Permissions(true, true, true), "ok");
        public void AllowDevice(byte[] viewerSpkiSha256, string displayName) { }
    }
}
