using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Principal;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Service;
using FoxiDesk.Tests.TestSupport;
using FoxiDesk.Windows.Audit;
using FoxiDesk.Windows.Identity;
using FoxiDesk.Windows.Policy;
using Microsoft.Win32;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// S6-3/S6-4 Windows testleri. CI koşucusu domain üyesi değil: Kerberos burada denenemez, bu yüzden aynı SSPI yolu
/// (NegotiateAuthentication + kanal bağı + SPN ilkesi + WindowsPrincipal üyeliği) yalnızca-test NTLM anahtarıyla
/// koşucunun kendi hesabıyla döngüde sınanır. Gerçek domain (Kerberos) adımları SERVIS-TEST.md'dedir.
/// </summary>
public sealed class DomainAuthWindowsTests(ITestOutputHelper output)
{
    private const string LoopSpn = "HOST/localhost";

    private static string CurrentUserSid()
    {
        using var me = WindowsIdentity.GetCurrent();
        return me.User!.Value;
    }

    private static async Task<(SecureChannelResult Host, SecureChannelResult Viewer)> TlsAsync(IDeviceIdentity host, IDeviceIdentity viewer)
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var client = new TcpClient();
        var accept = l.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        var server = await accept;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ht = SecureChannel.AuthenticateAsHostAsync(server.GetStream(), host, SecureChannel.CreateServerContext(host), cts.Token);
        var vt = SecureChannel.AuthenticateAsViewerAsync(client.GetStream(), viewer, "482913075", new MemoryKnownHosts(), cts.Token);
        await Task.WhenAll(ht, vt);
        return (ht.Result, vt.Result);
    }

    /// <summary>İstemci ve sunucu bağlamlarını en çok 6 tur döndürür; son durumları verir.</summary>
    private static (DomainAuthStatus Client, DomainAuthStatus Server, string? Error) Exchange(IDomainAuthContext c, IDomainAuthServerContext s)
    {
        var cs = c.Step(default);
        for (int i = 0; i < ProtocolLimits.MaxDomainAuthRounds && cs.Status != DomainAuthStatus.Failed; i++)
        {
            var ss = s.Step(cs.Output ?? []);
            if (ss.Status == DomainAuthStatus.Failed)
                return (cs.Status, ss.Status, ss.Error);
            if (ss.Status == DomainAuthStatus.Completed && cs.Status == DomainAuthStatus.Completed)
                return (cs.Status, ss.Status, null);
            if (ss.Status == DomainAuthStatus.Completed)
            {
                var last = ss.Output is { Length: > 0 } ? c.Step(ss.Output) : cs;
                return (last.Status, ss.Status, last.Error);
            }
            cs = c.Step(ss.Output ?? []);
        }
        return (cs.Status, DomainAuthStatus.Continue, cs.Error);
    }

    [WindowsFact]
    public async Task Ntlm_loopback_with_channel_binding_completes_and_checks_membership()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (h, v) = await TlsAsync(hostId, viewerId);
        await using var _h = h.Stream;
        await using var _v = v.Stream;

        var auth = new NegotiateDomainAuthenticator { SpnOverride = LoopSpn, PackageOverride = DomainAuthPackages.Ntlm };
        var client = new NegotiateDomainClient { AllowNtlmForTesting = true };
        using var server = auth.Begin(EndpointBinding.ForServer(h.Stream), DomainAuthPackages.Ntlm);
        using var ctx = client.Begin(LoopSpn, DomainAuthPackages.Ntlm, EndpointBinding.ForClient(v.Stream));
        var (cst, sst, err) = Exchange(ctx, server);
        output.WriteLine($"client={cst} server={sst} err={err}");
        Assert.Equal(DomainAuthStatus.Completed, sst);
        Assert.Equal(DomainAuthStatus.Completed, cst);

        var p = Assert.IsType<DomainPrincipal>(server.Principal);
        string me = CurrentUserSid();
        Assert.Equal(me, p.UserSid, ignoreCase: true);
        Assert.Equal(DomainAuthPackages.Ntlm, p.Package);
        Assert.False(p.IsAnonymousOrGuest);
        output.WriteLine($"user={p.UserName}");
        Assert.True(server.IsMember(me));
        Assert.False(server.IsMember("S-1-5-21-1111111111-2222222222-3333333333-1105"));
    }

    [WindowsFact]
    public async Task Token_bound_to_another_tls_connection_is_rejected()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var otherHost = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (h, v) = await TlsAsync(hostId, viewerId);
        var (h2, v2) = await TlsAsync(otherHost, viewerId);
        await using var a = h.Stream;
        await using var b = v.Stream;
        await using var c = h2.Stream;
        await using var d = v2.Stream;

        // Saldırgan: viewer'ın belirteci kendi (farklı sertifikalı) TLS bağlantısına bağlı; gerçek host'a aktarır.
        var auth = new NegotiateDomainAuthenticator { SpnOverride = LoopSpn, PackageOverride = DomainAuthPackages.Ntlm };
        var client = new NegotiateDomainClient { AllowNtlmForTesting = true };
        using var server = auth.Begin(EndpointBinding.ForServer(h.Stream), DomainAuthPackages.Ntlm);
        using var ctx = client.Begin(LoopSpn, DomainAuthPackages.Ntlm, EndpointBinding.ForClient(v2.Stream));
        var (cst, sst, err) = Exchange(ctx, server);
        output.WriteLine($"client={cst} server={sst} err={err}");
        Assert.NotEqual(DomainAuthStatus.Completed, sst);
        Assert.Null(server.Principal);
    }

    [WindowsFact]
    public async Task Wrong_target_name_is_rejected_by_spn_policy()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (h, v) = await TlsAsync(hostId, viewerId);
        await using var _h = h.Stream;
        await using var _v = v.Stream;
        var auth = new NegotiateDomainAuthenticator { SpnOverride = LoopSpn, PackageOverride = DomainAuthPackages.Ntlm };
        var client = new NegotiateDomainClient { AllowNtlmForTesting = true };
        using var server = auth.Begin(EndpointBinding.ForServer(h.Stream), DomainAuthPackages.Ntlm);
        using var ctx = client.Begin("HOST/baska-pc.corp.example", DomainAuthPackages.Ntlm, EndpointBinding.ForClient(v.Stream));
        var (cst, sst, err) = Exchange(ctx, server);
        output.WriteLine($"client={cst} server={sst} err={err}");
        Assert.NotEqual(DomainAuthStatus.Completed, sst);
    }

    [WindowsFact]
    public async Task Kerberos_only_client_never_falls_back_to_ntlm_off_domain()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (h, v) = await TlsAsync(hostId, viewerId);
        await using var _h = h.Stream;
        await using var _v = v.Stream;
        var client = new NegotiateDomainClient();
        Assert.Throws<ArgumentException>(() => client.Begin(LoopSpn, DomainAuthPackages.Ntlm, EndpointBinding.ForClient(v.Stream)));
        Assert.Throws<ArgumentException>(() => client.Begin(LoopSpn, DomainAuthPackages.Negotiate, EndpointBinding.ForClient(v.Stream)));

        // Domain dışı koşucuda Kerberos bileti alınamaz: tamamlanmamalı (NTLM'e sessizce düşmemeli).
        // Domain dışı koşucuda sunucu tarafı Kerberos kimlik bilgisi bile alınamayabilir ("No credentials are available"):
        // Begin istisna fırlatır; HostSession bunu yakalayıp "domain_unavailable" ile reddeder. Bu da "NTLM'e düşmedi" demektir.
        var auth = new NegotiateDomainAuthenticator { SpnOverride = LoopSpn };
        IDomainAuthServerContext server;
        IDomainAuthContext ctx;
        DomainAuthStatus cst, sst;
        string? err;
        try
        {
            server = auth.Begin(EndpointBinding.ForServer(h.Stream), DomainAuthPackages.Kerberos);
            ctx = client.Begin(LoopSpn, DomainAuthPackages.Kerberos, EndpointBinding.ForClient(v.Stream));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            output.WriteLine("begin: " + ex.Message);
            return;
        }
        using var _server = server;
        using var _ctx = ctx;
        try
        {
            (cst, sst, err) = Exchange(ctx, server);
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
        {
            output.WriteLine("exception: " + ex.GetType().Name);
            return;
        }
        output.WriteLine($"client={cst} server={sst} err={err}");
        Assert.False(cst == DomainAuthStatus.Completed && sst == DomainAuthStatus.Completed
                     && server.Principal?.Package != DomainAuthPackages.Kerberos,
            "Kerberos istenirken NTLM ile tamamlandı");
    }

    [WindowsFact]
    public async Task End_to_end_host_session_grants_member_and_denies_non_member()
    {
        string me = CurrentUserSid();
        foreach (var (group, expectGrant) in new[] { (me, true), ("S-1-5-21-1111111111-2222222222-3333333333-1105", false) })
        {
            var access = new DomainUnattendedAccess(
                new NegotiateDomainAuthenticator { SpnOverride = LoopSpn, PackageOverride = DomainAuthPackages.Ntlm },
                () => new DomainAuthPolicy(true, [group], false, true)) { AllowNtlmForTesting = true };
            var consent = FakeConsent.Reject();
            await using var h = await Harness.StartAsync(new Harness(consent, domainAuth: access));
            await using var v = await h.ConnectDomainAsync(new NegotiateDomainClient { AllowNtlmForTesting = true });
            var rec = new ViewerRecorder(v).Start();
            var c = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(20));
            output.WriteLine($"group={group} accepted={c.Accepted} audit={string.Join(",", h.Audit.Events.Select(e => e.Event + ":" + e.Detail))}");
            Assert.Equal(expectGrant, c.Accepted);
            Assert.Empty(consent.Requests);
            if (expectGrant)
            {
                var ok = h.Audit.Events.Single(e => e.Event == "unattended_ok");
                Assert.Equal(me, ok.UserSid, ignoreCase: true);
                Assert.False(string.IsNullOrEmpty(ok.User));
            }
            else
            {
                Assert.Equal("domain_not_member", h.Audit.Events.Single(e => e.Event == "unattended_fail").Detail);
            }
        }
    }

    [WindowsFact]
    public void Registry_policy_reads_flags_groups_and_ignores_garbage()
    {
        string path = @"Software\FoxiDeskTests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(path))
            {
                key.SetValue(ManagedPolicyRegistrySource.DomainAuthEnabled, 1, RegistryValueKind.DWord);
                key.SetValue(ManagedPolicyRegistrySource.DomainAuthAllowNtlm, 0, RegistryValueKind.DWord);
                key.SetValue(ManagedPolicyRegistrySource.LanAnnounceComputerName, 7, RegistryValueKind.DWord); // 0/1 dışı sayı → açık (HostPolicy ile aynı)
                key.SetValue(ManagedPolicyRegistrySource.EventLogEnabled, "1", RegistryValueKind.String);    // tür yanlış → yok
                key.SetValue(ManagedPolicyRegistrySource.DomainAuthGroups, new[]
                {
                    "s-1-5-21-1111111111-2222222222-3333333333-1105", "CORP\\IT-Destek", "çöp", "",
                }, RegistryValueKind.MultiString);
            }
            var src = new ManagedPolicyRegistrySource(RegistryHive.CurrentUser, path)
            {
                TranslateName = n => n == "CORP\\IT-Destek" ? "S-1-5-21-1111111111-2222222222-3333333333-1200" : null,
            };
            var p = src.Read();
            Assert.True(p.DomainAuthEnabled);
            Assert.False(p.DomainAuthAllowNtlm);
            Assert.True(p.LanAnnounceComputerName);
            Assert.Null(p.EventLogEnabled);
            Assert.Null(p.DomainAuthRequireKnownDevice);
            Assert.Equal(new[]
            {
                "S-1-5-21-1111111111-2222222222-3333333333-1105", "S-1-5-21-1111111111-2222222222-3333333333-1200",
            }, p.DomainAuthGroups);
            Assert.True(p.AnnounceComputerName);
            Assert.True(p.WriteEventLog);
            // Hata avı 2: hafif tek-değer yolu aynı sonucu verir (grup çevirisi yapmaz).
            Assert.True(src.AnnounceComputerName());
            Assert.True(src.WriteEventLog());
            Assert.True(src.ReadFlag(ManagedPolicyRegistrySource.DomainAuthEnabled));
            Assert.Null(src.ReadFlag(ManagedPolicyRegistrySource.EventLogEnabled));
            using (var key = Registry.CurrentUser.OpenSubKey(path, writable: true)!)
                key.SetValue(ManagedPolicyRegistrySource.EventLogEnabled, 0, RegistryValueKind.DWord);
            Assert.False(src.WriteEventLog());
            Assert.False(src.Read().WriteEventLog);

            Assert.Equal(ManagedPolicy.None, new ManagedPolicyRegistrySource(RegistryHive.CurrentUser, path + @"\yok").Read());
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\FoxiDeskTests", throwOnMissingSubKey: false);
        }
    }

    [WindowsFact]
    public void Event_log_writes_metadata_with_stable_ids_when_admin()
    {
        string source = "FoxiDeskTest" + Guid.NewGuid().ToString("N")[..8];
        if (!EventLogAuditLog.EnsureSource(source))
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase),
                "CI koşucusu yönetici olmalı: olay kaynağı oluşturulamadı.");
            output.WriteLine("ATLANDI: yönetici değil.");
            return;
        }
        try
        {
            bool enabled = false;
            var log = new EventLogAuditLog(source, () => enabled);
            var e = new AuditEvent(DateTimeOffset.UtcNow, "unattended_ok", "Ali\r\nevent=forged", null, null, null, "domain")
            {
                SessionId = "s1", User = "CORP\\ali", UserSid = "S-1-5-21-1-2-3-1105",
            };
            log.Write(e); // kapalı → yazılmaz
            enabled = true;
            log.Write(e);

            using var app = new EventLog(EventLogAuditLog.LogName);
            EventLogEntry? found = null;
            for (int i = app.Entries.Count - 1, n = 0; i >= 0 && n < 200 && found is null; i--, n++)
            {
                var entry = app.Entries[i];
                if (entry.Source == source)
                    found = entry;
            }
            Assert.NotNull(found);
            Assert.Equal(AuditEventIds.For("unattended_ok").Id, (int)found!.InstanceId);
            Assert.Contains("CORP\\ali", found.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("\nevent=forged", found.Message, StringComparison.Ordinal);
            int count = 0;
            for (int i = app.Entries.Count - 1, n = 0; i >= 0 && n < 200; i--, n++)
                if (app.Entries[i].Source == source) count++;
            Assert.Equal(1, count);
        }
        finally
        {
            try { EventLog.DeleteEventSource(source); }
            catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException) { }
        }
    }
}
