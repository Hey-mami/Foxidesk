using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Cryptography;
using System.Text;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Service;
using FoxiDesk.Core.Session;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>
/// S6-3: domain grubuyla katılımsız erişim — mesaj biçimi, ilke, karar/kilitleme ve uçtan uca akış (sahte Kerberos).
/// Sahte belirteç, iç TLS kanal bağının baytlarını taşır: host kendi bağıyla karşılaştırır (gerçek SSPI'nin yaptığı gibi).
/// Gerçek Kerberos/NTLM: FoxiDesk.Windows.Tests (NegotiateLoopbackTests) ve docs/SERVIS-TEST.md bölüm 6 (elle, gerçek domain).
/// </summary>
public sealed class DomainAuthTests
{
    private const string Group = "S-1-5-21-1111111111-2222222222-3333333333-1105";   // CORP\IT-Destek
    private const string OtherGroup = "S-1-5-21-1111111111-2222222222-3333333333-1200";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1601";
    private const string Spn = "HOST/muhasebe-pc03.corp.example";

    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));

    private static DomainAuthPolicy Policy(params string[] groups) => new(groups.Length > 0, groups, false, true);

    private DomainUnattendedAccess Access(FakeDomainAuthenticator auth, DomainAuthPolicy? policy = null, Func<byte[], bool>? known = null) =>
        new(auth, () => policy ?? Policy(Group), known, _time);

    private static byte[] Spki(byte seed) => SHA256.HashData([seed]);

    // ── Mesaj biçimi ─────────────────────────────────────────────────────────
    [Fact]
    public void Message_codes_are_in_the_service_range()
    {
        Assert.Equal(0x52, (int)MessageType.DomainAuthInfo);
        Assert.Equal(0x53, (int)MessageType.DomainAuthToken);
    }

    [Fact]
    public void Info_round_trip_and_hostile_inputs()
    {
        var info = DomainAuthMessages.DecodeInfo(DomainAuthMessages.EncodeInfo(new DomainAuthInfo(Spn, "Kerberos")));
        Assert.Equal(Spn, info.Spn);
        Assert.Equal("Kerberos", info.Package);
        foreach (var bad in new[]
        {
            "{}", "{\"spn\":\"HOST/pc\"}", "{\"pkg\":\"Kerberos\"}", "{\"spn\":5,\"pkg\":\"Kerberos\"}",
            "{\"spn\":\"HOST/pc\",\"pkg\":\"SSP\"}", "{\"spn\":\"HOST/pc\",\"pkg\":\"kerberos\"}",
            "{\"spn\":\"http/pc\",\"pkg\":\"Kerberos\"}", "{\"spn\":\"HOST/\",\"pkg\":\"Kerberos\"}",
            "{\"spn\":\"HOST/pc/extra\",\"pkg\":\"Kerberos\"}", "{\"spn\":\"HOST/p c\",\"pkg\":\"Kerberos\"}",
            "{\"spn\":\"HOST/192.168.1.5\",\"pkg\":\"Kerberos\"}", "{\"spn\":\"HOST/p\\u0131c\",\"pkg\":\"Kerberos\"}",
            "not json", "[]", "null",
        })
            Assert.Throws<ProtocolException>(() => DomainAuthMessages.DecodeInfo(Encoding.UTF8.GetBytes(bad)));
        Assert.Throws<ProtocolException>(() => DomainAuthMessages.DecodeInfo(new byte[2000]));
        Assert.Throws<ArgumentException>(() => DomainAuthMessages.EncodeInfo(new DomainAuthInfo("HOST/-x", "Kerberos")));
        Assert.Throws<ArgumentException>(() => DomainAuthMessages.EncodeInfo(new DomainAuthInfo(Spn, "Digest")));
        Assert.Equal("Negotiate", DomainAuthMessages.DecodeInfo(DomainAuthMessages.EncodeInfo(new DomainAuthInfo(Spn, "Negotiate"))).Package);
    }

    [Fact]
    public void Token_size_limits()
    {
        Assert.Equal(new byte[] { 1, 2 }, DomainAuthMessages.DecodeToken([1, 2]));
        Assert.Equal(65536, DomainAuthMessages.DecodeToken(new byte[65536]).Length);
        Assert.Throws<ProtocolException>(() => DomainAuthMessages.DecodeToken([]));
        Assert.Throws<ProtocolException>(() => DomainAuthMessages.DecodeToken(new byte[65537]));
        Assert.Throws<ArgumentOutOfRangeException>(() => DomainAuthMessages.EncodeToken([]));
    }

    [Fact]
    public void Hello_carries_domain_capability_only_when_true()
    {
        var plain = Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleViewer) with { Unattended = true });
        Assert.DoesNotContain("domainAuth", Encoding.UTF8.GetString(plain), StringComparison.Ordinal);
        Assert.False(Messages.DecodeHello(plain).DomainAuth);
        var dom = Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleViewer) with { Unattended = true, DomainAuth = true });
        Assert.True(Messages.DecodeHello(dom).DomainAuth);
    }

    [Theory]
    [InlineData("MUHASEBE-PC03", true, true)]
    [InlineData("pc1", true, true)]
    [InlineData("muhasebe-pc03.corp.example", false, true)]
    [InlineData("a", true, true)]
    [InlineData("", false, false)]
    [InlineData("-pc", false, false)]
    [InlineData("pc-", false, false)]
    [InlineData("pc..corp", false, false)]
    [InlineData(".pc", false, false)]
    [InlineData("pc.", false, false)]
    [InlineData("pc_03", false, false)]
    [InlineData("pc 03", false, false)]
    [InlineData("pç03", false, false)]
    [InlineData("482913075", false, false)]       // ID gibi görünür
    [InlineData("192.168.1.20", false, false)]    // IP gibi görünür
    [InlineData("pc‮03", false, false)]
    public void Host_name_rules(string name, bool computer, bool dns)
    {
        Assert.Equal(computer, HostNames.IsValidComputerName(name));
        Assert.Equal(dns, HostNames.IsValidDnsName(name));
    }

    [Fact]
    public void Host_name_length_limits()
    {
        Assert.True(HostNames.IsValidComputerName(new string('a', 63)));
        Assert.False(HostNames.IsValidComputerName(new string('a', 64)));
        string fqdn = string.Join('.', Enumerable.Repeat(new string('a', 63), 3)) + "." + new string('b', 61); // 253
        Assert.True(HostNames.IsValidDnsName(fqdn));
        Assert.False(HostNames.IsValidDnsName(fqdn + "b"));
    }

    // ── SID ve ilke ──────────────────────────────────────────────────────────
    [Theory]
    [InlineData(Group, true, false)]
    [InlineData("s-1-5-21-1-2-3-1105", true, false)]
    [InlineData("S-1-1-0", true, true)]                          // Everyone
    [InlineData("S-1-5-11", true, true)]                         // Authenticated Users
    [InlineData("S-1-5-32-544", true, true)]                     // BUILTIN\Administrators (domain grubu değil)
    [InlineData("S-1-5-32-545", true, true)]                     // BUILTIN\Users
    [InlineData("S-1-5-21-1-2-3-513", true, true)]               // Domain Users
    [InlineData("S-1-5-21-1-2-3-515", true, true)]               // Domain Computers
    [InlineData("S-1-5-21-1-2-3-514", true, true)]               // Domain Guests
    [InlineData("S-1-5-21-1-2-3-512", true, false)]              // Domain Admins (dar; izin verilir)
    [InlineData("S-1-5-21-1-2-3", true, true)]                   // alan SID'i, grup değil
    [InlineData("S-1-5-21-1-2-3-4294967296", false, true)]       // 32 bit aşımı
    [InlineData("S-1-5-21-01-2-3-1105", false, true)]            // baştaki sıfır
    [InlineData("S-1-5--1105", false, true)]
    [InlineData("S-1-", false, true)]
    [InlineData("X-1-5-21-1-2-3-1105", false, true)]
    [InlineData("S-1-5-21-1-2-3-1105 ", false, true)]
    [InlineData("CORP\\IT-Destek", false, true)]
    public void Sid_validation_and_breadth(string sid, bool valid, bool tooBroad)
    {
        Assert.Equal(valid, DomainSids.IsValid(sid));
        Assert.Equal(tooBroad, DomainSids.IsTooBroad(sid));
    }

    [Fact]
    public void Policy_overrides_local_setting_and_filters_broad_groups()
    {
        var config = new ServiceConfig();
        config.DomainAuth.Enabled = true;
        config.DomainAuth.AllowedGroups.Add(new DomainGroup { Sid = Group, Name = "IT-Destek" });

        var local = DomainAuthPolicy.Effective(config, ManagedPolicy.None);
        Assert.True(local.Enabled);
        Assert.False(local.ByPolicy);
        Assert.Equal([Group], local.AllowedGroupSids);

        // İlke kapatırsa yerel ayar açamaz.
        Assert.False(DomainAuthPolicy.Effective(config, new ManagedPolicy { DomainAuthEnabled = false }).Enabled);

        // İlke grupları yerel listeyi ezer; geniş/geçersiz SID'ler atılır.
        var p = DomainAuthPolicy.Effective(new ServiceConfig(), new ManagedPolicy
        {
            DomainAuthEnabled = true,
            DomainAuthGroups = ["S-1-1-0", "S-1-5-21-1-2-3-513", "bozuk", OtherGroup.ToLowerInvariant(), OtherGroup],
            DomainAuthRequireKnownDevice = true,
        });
        Assert.True(p.Enabled);
        Assert.True(p.ByPolicy);
        Assert.True(p.RequireKnownDevice);
        Assert.Equal([OtherGroup], p.AllowedGroupSids);

        // Açık ama yalnızca geniş gruplar: erişim yok.
        Assert.False(DomainAuthPolicy.Effective(new ServiceConfig(), new ManagedPolicy
        {
            DomainAuthEnabled = true,
            DomainAuthGroups = ["S-1-5-11", "S-1-5-21-1-2-3-513"],
        }).Enabled);

        // Varsayılan: kapalı.
        Assert.False(DomainAuthPolicy.Effective(new ServiceConfig(), ManagedPolicy.None).Enabled);
        Assert.False(ManagedPolicy.None.AnnounceComputerName);
        Assert.True(ManagedPolicy.None.WriteEventLog);
    }

    [Fact]
    public void Service_config_round_trips_and_rejects_bad_group_sids()
    {
        var c = new ServiceConfig();
        c.DomainAuth.Enabled = true;
        c.DomainAuth.AllowedGroups.Add(new DomainGroup { Sid = Group.ToLowerInvariant(), Name = "IT‮Destek" });
        var back = ServiceConfigJson.Deserialize(ServiceConfigJson.Serialize(c));
        Assert.True(back.DomainAuth.Enabled);
        Assert.Equal(Group, back.DomainAuth.AllowedGroups.Single().Sid);
        Assert.Equal("ITDestek", back.DomainAuth.AllowedGroups.Single().Name);
        Assert.False(ServiceConfigJson.Deserialize("{}"u8).DomainAuth.Enabled); // eski dosya: kapalı
        Assert.Throws<InvalidDataException>(() => ServiceConfigJson.Deserialize(
            "{\"domainAuth\":{\"enabled\":true,\"allowedGroups\":[{\"sid\":\"Everyone\"}]}}"u8));
    }

    // ── Karar ve kilitleme ───────────────────────────────────────────────────
    [Fact]
    public void Admission_requires_enabled_policy_domain_membership_and_kerberos()
    {
        var spki = Spki(1);
        Assert.Equal("domain_disabled", Access(new FakeDomainAuthenticator(), DomainAuthPolicy.Disabled).Admit(spki).Detail);
        Assert.Equal("domain_not_joined", Access(new FakeDomainAuthenticator { Spn = null }).Admit(spki).Detail);
        Assert.Equal("domain_pkg", Access(new FakeDomainAuthenticator { PackageName = "NTLM" }).Admit(spki).Detail);
        var ok = Access(new FakeDomainAuthenticator()).Admit(spki);
        Assert.True(ok.Admitted);
        Assert.Equal(Spn, ok.ServicePrincipalName);
        Assert.Equal("Kerberos", ok.Package);
    }

    [Fact]
    public void Require_known_device_policy()
    {
        var known = Spki(1);
        var policy = Policy(Group) with { RequireKnownDevice = true };
        var a = Access(new FakeDomainAuthenticator(), policy, s => s.AsSpan().SequenceEqual(known));
        Assert.True(a.Admit(known).Admitted);
        Assert.Equal("domain_unknown_device", a.Admit(Spki(2)).Detail);
    }

    [Fact]
    public void Decision_checks_package_account_and_group_membership()
    {
        var auth = new FakeDomainAuthenticator();
        var a = Access(auth);
        var spki = Spki(1);

        var member = FakeServerContext.Completed(new DomainPrincipal("CORP\\ali", UserSid, "Kerberos", false), Group);
        var d = a.Complete(spki, member);
        Assert.Equal(UnattendedOutcome.Granted, d.Outcome);
        Assert.Equal("CORP\\ali", d.User);
        Assert.Equal(UserSid, d.UserSid);
        Assert.True(d.Permissions.Control);
        Assert.False(d.Permissions.FileTransfer);

        var notMember = a.Complete(spki, FakeServerContext.Completed(new DomainPrincipal("CORP\\veli", UserSid, "Kerberos", false), OtherGroup));
        Assert.Equal(UnattendedOutcome.Denied, notMember.Outcome);
        Assert.Equal("domain_not_member", notMember.Detail);
        Assert.Equal("CORP\\veli", notMember.User); // kim denedi: kayda geçer

        Assert.Equal("domain_pkg", a.Complete(spki, FakeServerContext.Completed(new DomainPrincipal("CORP\\ali", UserSid, "NTLM", false), Group)).Detail);
        Assert.Equal("domain_anonymous", a.Complete(spki, FakeServerContext.Completed(new DomainPrincipal("CORP\\Guest", UserSid, "Kerberos", true), Group)).Detail);
        Assert.Equal("domain_anonymous", a.Complete(spki, FakeServerContext.Completed(new DomainPrincipal("X", "bozuk", "Kerberos", false), Group)).Detail);
        Assert.Equal("domain_incomplete", a.Complete(spki, new FakeServerContext(new byte[1])).Detail);
    }

    [Fact]
    public void Ntlm_fallback_only_when_policy_explicitly_allows_it()
    {
        var spki = Spki(1);
        var ntlmUser = FakeServerContext.Completed(new DomainPrincipal("CORP\\ali", UserSid, "NTLM", false), Group);

        var kerberosOnly = Access(new FakeDomainAuthenticator());
        Assert.Equal("Kerberos", kerberosOnly.Admit(spki).Package);
        Assert.Equal("domain_pkg", kerberosOnly.Complete(spki, ntlmUser).Detail);

        var allowed = Access(new FakeDomainAuthenticator(), Policy(Group) with { AllowNtlm = true });
        Assert.Equal("Negotiate", allowed.Admit(spki).Package);
        Assert.Equal(UnattendedOutcome.Granted, allowed.Complete(spki, ntlmUser).Outcome);

        // Yerel ayar (service.json) NTLM'i açamaz; yalnızca ilke.
        Assert.False(DomainAuthPolicy.Effective(new ServiceConfig(), new ManagedPolicy { DomainAuthEnabled = true, DomainAuthGroups = [Group] }).AllowNtlm);
        Assert.True(DomainAuthPolicy.Effective(new ServiceConfig(), new ManagedPolicy { DomainAuthEnabled = true, DomainAuthGroups = [Group], DomainAuthAllowNtlm = true }).AllowNtlm);

        // Viewer: ilkesi yoksa host'un "Negotiate" isteğini reddeder.
        using var binding = new FakeBinding([1]);
        Assert.Throws<ArgumentException>(() => new NegotiateDomainClient().Begin(Spn, "Negotiate", binding));

        // Hata avı 2: viewer NTLM'e izin vermiyorsa (caps.domainNtlm yok) host ilkesi açık olsa da Kerberos ister.
        Assert.Equal("Kerberos", allowed.Admit(Spki(3), viewerAcceptsNtlm: false).Package);
        Assert.Equal("Negotiate", allowed.Admit(Spki(4), viewerAcceptsNtlm: true).Package);
        Assert.False(new NegotiateDomainClient().AcceptsNtlm);
        Assert.True(new NegotiateDomainClient { AllowNtlm = true }.AcceptsNtlm);
        Assert.False(((IDomainAuthClient)new FakeDomainClient()).AcceptsNtlm);
    }

    [Fact]
    public void Hello_carries_viewer_ntlm_preference_only_when_true()
    {
        var plain = Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleViewer) with { Unattended = true, DomainAuth = true });
        Assert.DoesNotContain("domainNtlm", Encoding.UTF8.GetString(plain), StringComparison.Ordinal);
        Assert.False(Messages.DecodeHello(plain).DomainNtlm);
        var ntlm = Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleViewer) with { Unattended = true, DomainAuth = true, DomainNtlm = true });
        Assert.True(Messages.DecodeHello(ntlm).DomainNtlm);
    }

    [Fact]
    public async Task Host_with_ntlm_policy_asks_kerberos_from_viewer_that_does_not_accept_ntlm()
    {
        var auth = new FakeDomainAuthenticator();
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(),
            domainAuth: Access(auth, Policy(Group) with { AllowNtlm = true })));
        var client = new FakeDomainClient(); // AcceptsNtlm = false; "Negotiate" gelirse Begin ArgumentException fırlatır
        await using var v = await h.ConnectDomainAsync(client);
        var rec = new ViewerRecorder(v).Start();
        Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        Assert.Equal("Kerberos", Assert.Single(auth.Packages));
    }

    [Fact]
    public void Failures_back_off_then_lock_per_device_and_success_resets()
    {
        var a = Access(new FakeDomainAuthenticator());
        var spki = Spki(1);
        var other = Spki(2);
        for (int i = 0; i < DomainUnattendedAccess.FreeAttempts; i++)
        {
            Assert.True(a.Admit(spki).Admitted);
            a.RecordFailure(spki);
        }
        Assert.Equal("domain_backoff", a.Admit(spki).Detail);
        Assert.True(a.Admit(other).Admitted); // başka cihaz etkilenmez
        _time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.True(a.Admit(spki).Admitted);

        for (int i = a.Failures(spki); i < DomainUnattendedAccess.LockAfterFailures; i++)
            a.RecordFailure(spki);
        _time.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal("domain_locked", a.Admit(spki).Detail);
        _time.Advance(TimeSpan.FromMinutes(31));
        Assert.True(a.Admit(spki).Admitted); // kilit bitti, sayaç sıfırdan

        var ok = a.Complete(spki, FakeServerContext.Completed(new DomainPrincipal("CORP\\ali", UserSid, "Kerberos", false), Group));
        Assert.Equal(UnattendedOutcome.Granted, ok.Outcome);
        Assert.Equal(0, a.Failures(spki));
    }

    [Fact]
    public void Global_rate_limit_caps_attempts_per_minute_from_fresh_keys()
    {
        var a = Access(new FakeDomainAuthenticator());
        for (int i = 0; i < DomainUnattendedAccess.MaxAttemptsPerMinute; i++)
            Assert.True(a.Admit(Spki((byte)i)).Admitted);
        Assert.Equal("domain_rate", a.Admit(Spki(200)).Detail);
        _time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(a.Admit(Spki(201)).Admitted);
    }

    [Fact]
    public void Device_table_is_bounded()
    {
        var a = Access(new FakeDomainAuthenticator());
        for (int i = 0; i < DomainUnattendedAccess.MaxTrackedDevices + 50; i++)
            a.RecordFailure(SHA256.HashData(BitConverter.GetBytes(i)));
        Assert.Equal(DomainUnattendedAccess.MaxTrackedDevices, a.TrackedDevices);
    }

    [Fact]
    public void Real_client_refuses_ntlm_bad_spn_and_missing_binding_before_touching_sspi()
    {
        var client = new NegotiateDomainClient();
        using var binding = new FakeBinding([1, 2, 3]);
        Assert.Throws<ArgumentException>(() => client.Begin(Spn, "NTLM", binding));
        Assert.Throws<ArgumentException>(() => client.Begin(Spn, "Negotiate", binding));
        Assert.Throws<ArgumentException>(() => client.Begin("HOST/-bad", "Kerberos", binding));
        Assert.Throws<ArgumentNullException>(() => client.Begin(Spn, "Kerberos", null));
    }

    [Fact]
    public async Task Password_and_domain_cannot_be_combined()
    {
        var o = ViewerOptions.Default with { UnattendedPassword = "x", DomainAuth = new FakeDomainClient() };
        using var id = SoftwareDeviceIdentity.CreateEphemeral();
        await Assert.ThrowsAsync<ArgumentException>(() => ViewerConnector.ConnectAsync(
            new RelayEndpoint("127.0.0.1", 1, new string('0', 64)), id, "482913075", "A", new MemoryKnownHosts(), o, CancellationToken.None));
    }

    // ── Uçtan uca (sahte relay + sahte Kerberos) ─────────────────────────────
    [Fact]
    public async Task Domain_member_gets_unattended_session_with_verified_user_and_no_prompt()
    {
        var consent = FakeConsent.Reject();
        var auth = new FakeDomainAuthenticator();
        await using var h = await Harness.StartAsync(new Harness(consent, domainAuth: Access(auth)));
        var client = new FakeDomainClient();
        await using var v = await h.ConnectDomainAsync(client);
        Assert.True(v.UnattendedRequested);
        Assert.True(v.DomainAuthRequested);
        var rec = new ViewerRecorder(v).Start();
        var c = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(c.Accepted);
        Assert.True(c.Permissions.Control);
        Assert.Empty(consent.Requests);
        Assert.Equal("muhasebe-pc03.corp.example", v.DomainAuthTarget);
        Assert.Equal(Spn, Assert.Single(client.Spns));
        // Hata avı 2: ID ile ilk başarılı karşılıklı doğrulamada SPN bu cihaz için sabitlendi (TOFU).
        Assert.Equal(Spn, h.KnownHosts.GetDomainSpn(h.HostId));

        await Wait.UntilAsync(() => !h.Started.IsEmpty, "session started");
        var info = h.Started.Single();
        Assert.True(info.Unattended);
        Assert.Equal("CORP\\ali", info.DomainUser);
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "tiles");

        var ok = h.Audit.Events.Single(e => e.Event == "unattended_ok");
        Assert.Equal("domain", ok.Detail);
        Assert.Equal("CORP\\ali", ok.User);
        Assert.Equal(UserSid, ok.UserSid);
        Assert.Equal("unattended_domain", h.Audit.Events.Single(e => e.Event == "accept").Detail);
        Assert.Equal("domain", h.Audit.Events.Single(e => e.Event == "unattended_request").Detail);
        // Belirteç içeriği hiçbir kayıtta yok.
        Assert.All(h.Audit.Events, e => Assert.DoesNotContain("tok:", (e.Detail ?? "") + e.User + e.PeerName, StringComparison.Ordinal));
        Assert.True(auth.Bindings.All(b => b.Length > 0));
    }

    [Theory]
    [InlineData("not_member", "domain_not_member", true)]
    [InlineData("disabled", "domain_disabled", false)]
    [InlineData("bad_binding", "domain_badbinding", true)]
    [InlineData("no_service", "domain_unavailable", false)]
    public async Task Domain_denials_never_prompt_and_report_one_reason(string kind, string auditDetail, bool infoSent)
    {
        var consent = FakeConsent.Accept(new Permissions(true, true, true));
        var auth = new FakeDomainAuthenticator { MemberOf = kind == "not_member" ? [OtherGroup] : [Group] };
        var access = kind == "no_service" ? null : Access(auth, kind == "disabled" ? DomainAuthPolicy.Disabled : null);
        await using var h = await Harness.StartAsync(new Harness(consent, domainAuth: access));
        var client = new FakeDomainClient { ForgeBinding = kind == "bad_binding" };
        await using var v = await h.ConnectDomainAsync(client);
        var rec = new ViewerRecorder(v).Start();
        var c = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(c.Accepted);
        Assert.Equal("unattended_denied", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Empty(consent.Requests);
        Assert.Empty(h.Started);
        Assert.Equal(infoSent, client.Spns.Count == 1); // kapalıyken host adı (SPN) hiç açıklanmaz
        var fail = h.Audit.Events.Single(e => e.Event == "unattended_fail");
        Assert.Equal(auditDetail, fail.Detail);
        if (kind == "not_member")
            Assert.Equal("CORP\\ali", fail.User);
        Assert.Contains("reject", h.Audit.Names);
    }

    [Fact]
    public void Banner_ipc_carries_sanitised_domain_user()
    {
        var info = new SessionInfo("s", "Ali", new string('a', 64), "123 456", new Permissions(true, true, false), DateTimeOffset.UtcNow)
        {
            Unattended = true,
            DomainUser = "CORP\\ali‮",
        };
        var back = AgentCodec.DecodeSessionStarted(AgentCodec.EncodeSessionStarted(info));
        Assert.True(back.Unattended);
        Assert.Equal("CORP\\ali", back.DomainUser);
        Assert.Null(AgentCodec.DecodeSessionStarted(AgentCodec.EncodeSessionStarted(info with { DomainUser = null })).DomainUser);
    }

    [Fact]
    public async Task Channel_binding_is_the_same_on_both_ends_and_differs_per_host_key()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var otherHost = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (hc, vc) = await SecurityTests.HandshakeAsync(hostId, viewerId, new MemoryKnownHosts());
        var (hc2, vc2) = await SecurityTests.HandshakeAsync(otherHost, viewerId, new MemoryKnownHosts());
        using var server = EndpointBinding.ForServer(hc.Stream)!;
        using var client = EndpointBinding.ForClient(vc.Stream)!;
        using var other = EndpointBinding.ForClient(vc2.Stream)!;
        Assert.Equal(BindingBytes(client), BindingBytes(server));
        Assert.NotEqual(BindingBytes(client), BindingBytes(other));
        var app = BindingBytes(server)[32..];
        Assert.Equal("tls-server-end-point:", Encoding.ASCII.GetString(app[..21]));
        Assert.Equal(SHA256.HashData(hostId.Certificate.RawData), app[21..]);
        foreach (var s in new[] { hc.Stream, vc.Stream, hc2.Stream, vc2.Stream })
            await s.DisposeAsync();
    }

    [Fact]
    public async Task Viewer_rejects_host_that_accepts_without_completing_mutual_authentication()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (hc, vc) = await SecurityTests.HandshakeAsync(hostId, viewerId, new MemoryKnownHosts());
        await using var host = new PeerConnection(hc.Stream, TestTimings.Fast);
        var viewerConn = new PeerConnection(vc.Stream, TestTimings.Fast);
        await using var v = new ViewerSession(viewerConn, "482913075", vc, "Host", TestTimings.Fast)
        {
            DomainAuthClient = new FakeDomainClient(),
            UnattendedRequested = true,
        };
        var rec = new ViewerRecorder(v).Start();
        // Kötü niyetli host: DOMAIN_AUTH_INFO göndermeden doğrudan kabul eder.
        await host.SendAsync(MessageType.Consent, Messages.EncodeConsent(new ConsentMessage(true, new Permissions(true, true, false), null)));
        Assert.Equal(CloseReasons.DomainAuthFailed, await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    // ── Hata avı 2: SPN denetimi (KrbRelay sınıfı: kötü niyetli host başka hizmete bilet ister) ──────────────
    [Theory]
    [InlineData("pc03", "pc03.corp.example", true)]
    [InlineData("PC03", "pc03.corp.example", true)]
    [InlineData("pc03.corp.example", "PC03.CORP.EXAMPLE", true)]
    [InlineData("pc03.corp.example.", "pc03.corp.example", true)]
    [InlineData("pc03.corp.example", "pc03", true)]
    [InlineData("pc03", "pc03", true)]
    [InlineData("pc03", "dc01.corp.example", false)]
    [InlineData("pc03.corp.example", "pc03.other.example", false)]
    [InlineData("pc03.corp.example", "dc01.corp.example", false)]
    [InlineData("pc03", "pc031.corp.example", false)]
    [InlineData("pc03", "pc0", false)]
    [InlineData("corp", "pc03.corp.example", false)]
    public void Spn_host_must_match_connected_name(string name, string spnHost, bool ok) =>
        Assert.Equal(ok, DomainSpnRules.HostMatches(name, spnHost));

    [Fact]
    public async Task Viewer_refuses_ticket_when_host_asks_for_a_different_spn_than_the_pinned_one()
    {
        var auth = new FakeDomainAuthenticator { Spn = "HOST/dc01.corp.example" }; // kötü niyetli host: DC'nin SPN'i
        await using var h = await Harness.StartAsync(new Harness(FakeConsent.Reject(), domainAuth: Access(auth)));
        h.KnownHosts.PinDomainSpn(h.HostId, Spn); // bu ID daha önce muhasebe-pc03 olarak doğrulanmıştı
        var client = new FakeDomainClient();
        await using var v = await h.ConnectDomainAsync(client);
        var rec = new ViewerRecorder(v).Start();
        Assert.Equal(CloseReasons.DomainSpnMismatch, await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Empty(client.Spns); // Begin HİÇ çağrılmadı: bilet yok
        Assert.Null(v.DomainAuthTarget);
        Assert.Equal(Spn, h.KnownHosts.GetDomainSpn(h.HostId)); // sabit değer değişmedi
        Assert.DoesNotContain("unattended_ok", h.Audit.Names);
    }

    [Theory]
    [InlineData("muhasebe-pc03", null, true)]
    [InlineData("muhasebe-pc03.corp.example", null, true)]
    [InlineData("pc07", null, false)]
    [InlineData("pc07.corp.example", null, false)]
    [InlineData(null, null, true)]              // ID: ilk kullanım (TOFU)
    [InlineData(null, "HOST/pc07.corp.example", false)]
    [InlineData(null, "HOST/MUHASEBE-PC03.corp.example", true)]
    public async Task Viewer_checks_spn_against_name_or_pin_before_requesting_a_ticket(string? name, string? pinned, bool begins)
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (hc, vc) = await SecurityTests.HandshakeAsync(hostId, viewerId, new MemoryKnownHosts());
        await using var host = new PeerConnection(hc.Stream, TestTimings.Fast);
        var pins = new MemoryKnownHosts();
        if (pinned is not null)
            pins.PinDomainSpn("lan:482913075", pinned);
        var client = new FakeDomainClient();
        await using var v = new ViewerSession(new PeerConnection(vc.Stream, TestTimings.Fast), "482913075", vc, "Host", TestTimings.Fast)
        {
            DomainAuthClient = client,
            UnattendedRequested = true,
            DomainSpn = new DomainSpnExpectation(name, "lan:482913075", pins),
        };
        string? started = null;
        v.DomainAuthStarted += t => started = t;
        var rec = new ViewerRecorder(v).Start();
        await host.SendAsync(MessageType.DomainAuthInfo, DomainAuthMessages.EncodeInfo(new DomainAuthInfo(Spn, "Kerberos")));
        if (begins)
        {
            var f = await host.ReadWithTimeoutAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            Assert.Equal(MessageType.DomainAuthToken, f.Type);
            Assert.Equal(Spn, Assert.Single(client.Spns));
            Assert.Equal("muhasebe-pc03.corp.example", started);
        }
        else
        {
            Assert.Equal(CloseReasons.DomainSpnMismatch, await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Empty(client.Spns);
            Assert.Null(started);
            Assert.Equal(pinned, pins.GetDomainSpn("lan:482913075"));
        }
    }

    [Fact]
    public async Task Viewer_without_pin_store_refuses_domain_auth_by_id()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (hc, vc) = await SecurityTests.HandshakeAsync(hostId, viewerId, new MemoryKnownHosts());
        await using var host = new PeerConnection(hc.Stream, TestTimings.Fast);
        var client = new FakeDomainClient();
        await using var v = new ViewerSession(new PeerConnection(vc.Stream, TestTimings.Fast), "482913075", vc, "Host", TestTimings.Fast)
        {
            DomainAuthClient = client,
            UnattendedRequested = true,
            DomainSpn = new DomainSpnExpectation(null, "482913075", null),
        };
        var rec = new ViewerRecorder(v).Start();
        await host.SendAsync(MessageType.DomainAuthInfo, DomainAuthMessages.EncodeInfo(new DomainAuthInfo(Spn, "Kerberos")));
        Assert.Equal(CloseReasons.DomainAuthFailed, await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(client.Spns);
    }

    [Fact]
    public void File_known_hosts_persists_spn_pins_and_rejects_bad_ones()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fd-spn-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "known_hosts.json");
            var a = new FileKnownHosts(path);
            Assert.Null(a.GetDomainSpn("482913075"));
            a.PinDomainSpn("482913075", Spn);
            Assert.Throws<ArgumentException>(() => a.PinDomainSpn("482913075", "HTTP/x"));
            Assert.Equal(Spn, new FileKnownHosts(path).GetDomainSpn("482913075"));
            File.WriteAllText(path, "{\"version\":1,\"hosts\":{},\"spns\":{\"1\":\"cifs/dc01\"}}");
            Assert.Throws<InvalidDataException>(() => new FileKnownHosts(path));
            File.WriteAllText(path, "{\"version\":1,\"hosts\":{}}"); // eski biçim
            Assert.Null(new FileKnownHosts(path).GetDomainSpn("1"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Viewer_without_domain_request_treats_domain_info_as_violation()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (hc, vc) = await SecurityTests.HandshakeAsync(hostId, viewerId, new MemoryKnownHosts());
        await using var host = new PeerConnection(hc.Stream, TestTimings.Fast);
        await using var v = new ViewerSession(new PeerConnection(vc.Stream, TestTimings.Fast), "482913075", vc, "Host", TestTimings.Fast);
        var rec = new ViewerRecorder(v).Start();
        await host.SendAsync(MessageType.DomainAuthInfo, DomainAuthMessages.EncodeInfo(new DomainAuthInfo(Spn, "Kerberos")));
        Assert.Equal(CloseReasons.Protocol, await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData("password_instead")]
    [InlineData("token_before_info")]
    [InlineData("info_from_viewer")]
    public async Task Host_treats_out_of_order_domain_messages_as_violation(string kind)
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (hc, vc) = await SecurityTests.HandshakeAsync(hostId, viewerId, new MemoryKnownHosts());
        var platform = new FakePlatform(FakeConsent.Never());
        var audit = new MemoryAuditLog();
        // Admit kapalı ilke ile hemen reddederse ihlal yarışmaz: "token_before_info" için INFO hiç gelmeyecek şekilde
        // yavaş bir ilke kullanılır (Admit beklerken belirteç gelir).
        var gate = new ManualResetEventSlim(false);
        var access = new DomainUnattendedAccess(new FakeDomainAuthenticator(), () => { gate.Wait(TimeSpan.FromSeconds(3)); return Policy(Group); }, null, _time);
        await using var hostConn = new PeerConnection(hc.Stream, TestTimings.Fast);
        var session = new HostSession(hostConn, hc, "sid", platform, TestTimings.Fast, audit.Write, false, CancellationToken.None)
        {
            DomainAuth = access,
        };
        var run = session.RunAsync();
        await using var v = new PeerConnection(vc.Stream, TestTimings.Fast);
        await v.SendAsync(MessageType.Hello, Messages.EncodeHello(HelloMessage.Create("x", ProtocolLimits.RoleViewer) with { Unattended = true, DomainAuth = true }));
        Assert.Equal(MessageType.Hello, (await v.ReadWithTimeoutAsync(TimeSpan.FromSeconds(5), CancellationToken.None)).Type);
        switch (kind)
        {
            case "password_instead":
                await v.SendAsync(MessageType.UnattendedAuth, Messages.EncodeUnattendedAuth("dogru-sifre-123"));
                break;
            case "token_before_info":
                await v.SendAsync(MessageType.DomainAuthToken, new byte[] { 1, 2, 3 });
                break;
            default:
                await v.SendAsync(MessageType.DomainAuthInfo, DomainAuthMessages.EncodeInfo(new DomainAuthInfo(Spn, "Kerberos")));
                break;
        }
        gate.Set();
        await run.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.DoesNotContain("unattended_ok", audit.Names);
        Assert.DoesNotContain("start", audit.Names);
    }

    // ── Sahteler ─────────────────────────────────────────────────────────────
    internal static byte[] BindingBytes(ChannelBinding b)
    {
        var bytes = new byte[b.Size];
        Marshal.Copy(b.DangerousGetHandle(), bytes, 0, b.Size);
        return bytes;
    }

    /// <summary>Sahte "Kerberos": belirteç = "tok:" + kullanıcı + kanal bağı baytları. Host kendi bağıyla karşılaştırır.</summary>
    internal sealed class FakeDomainAuthenticator : IDomainAuthenticator
    {
        public string? Spn { get; init; } = DomainAuthTests.Spn;
        public string PackageName { get; init; } = "Kerberos";
        public string[] MemberOf { get; init; } = [Group];
        public ConcurrentQueue<byte[]> Bindings { get; } = new();
        public string? ServicePrincipalName => Spn;
        public string Package => PackageName;

        public ConcurrentQueue<string> Packages { get; } = new();

        public IDomainAuthServerContext Begin(ChannelBinding? binding, string package)
        {
            Packages.Enqueue(package);
            var b = binding is null ? [] : BindingBytes(binding);
            Bindings.Enqueue(b);
            return new FakeServerContext(b) { MemberOf = MemberOf };
        }
    }

    internal sealed class FakeServerContext(byte[] binding) : IDomainAuthServerContext
    {
        public string[] MemberOf { get; init; } = [];
        public DomainPrincipal? Principal { get; private set; }

        public static FakeServerContext Completed(DomainPrincipal p, params string[] groups) =>
            new([]) { MemberOf = groups, Principal = p };

        public bool IsMember(string groupSid) => Principal is not null && MemberOf.Contains(groupSid, StringComparer.OrdinalIgnoreCase);

        public DomainAuthStep Step(ReadOnlySpan<byte> incoming)
        {
            var text = Encoding.Latin1.GetString(incoming);
            if (!text.StartsWith("tok:CORP\\ali|", StringComparison.Ordinal))
                return new DomainAuthStep(DomainAuthStatus.Failed, null, "InvalidToken");
            var presented = incoming[13..].ToArray();
            if (!presented.AsSpan().SequenceEqual(binding))
                return new DomainAuthStep(DomainAuthStatus.Failed, null, "BadBinding");
            Principal = new DomainPrincipal("CORP\\ali", UserSid, "Kerberos", false);
            return new DomainAuthStep(DomainAuthStatus.Completed, "mutual"u8.ToArray());
        }

        public void Dispose() { }
    }

    internal sealed class FakeDomainClient : IDomainAuthClient
    {
        public bool ForgeBinding { get; init; }
        public ConcurrentQueue<string> Spns { get; } = new();

        public IDomainAuthContext Begin(string servicePrincipalName, string package, ChannelBinding? binding)
        {
            ArgumentNullException.ThrowIfNull(binding);
            if (package != "Kerberos")
                throw new ArgumentException("pkg");
            Spns.Enqueue(servicePrincipalName);
            var b = BindingBytes(binding);
            if (ForgeBinding)
                b[^1] ^= 0xFF; // aradaki saldırganın TLS ucu: bağ farklı
            return new Ctx(b);
        }

        private sealed class Ctx(byte[] binding) : IDomainAuthContext
        {
            private bool _sent;

            public DomainAuthStep Step(ReadOnlySpan<byte> incoming)
            {
                if (!_sent)
                {
                    _sent = true;
                    return new DomainAuthStep(DomainAuthStatus.Continue, [.. "tok:CORP\\ali|"u8.ToArray(), .. binding]);
                }
                return incoming.SequenceEqual("mutual"u8)
                    ? new DomainAuthStep(DomainAuthStatus.Completed, null)
                    : new DomainAuthStep(DomainAuthStatus.Failed, null, "no_mutual");
            }

            public void Dispose() { }
        }
    }

    /// <summary>Gerçek istemcinin argüman denetimleri için sahte kanal bağı.</summary>
    private sealed class FakeBinding : ChannelBinding
    {
        private readonly int _size;

        public FakeBinding(byte[] data) : base(true)
        {
            _size = data.Length;
            SetHandle(Marshal.AllocHGlobal(data.Length));
            Marshal.Copy(data, 0, handle, data.Length);
        }

        public override int Size => _size;

        protected override bool ReleaseHandle()
        {
            Marshal.FreeHGlobal(handle);
            return true;
        }
    }
}
