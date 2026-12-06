using System.Net;
using System.Net.Sockets;
using System.Text;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>
/// S6-4: bilgisayar adıyla bağlanma — duyuruda isteğe bağlı ad (yalnızca ilke), düşman ad doğrulaması, çakışma,
/// DNS adıyla bağlanma (ad kimlik değildir: ID TLS'te doğrulanır).
/// </summary>
public sealed class LanNameTests
{
    private static readonly IPEndPoint From = new(IPAddress.Parse("10.0.0.9"), 45100);

    [Fact]
    public void Announce_without_name_is_byte_identical_to_v1()
    {
        Assert.Equal("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000}",
            Encoding.UTF8.GetString(LanPacket.Announce("482913075", 45000)));
        var withName = LanPacket.Announce("482913075", 45000, "MUHASEBE-PC03");
        Assert.True(LanPacket.TryParse(withName, out var m));
        Assert.Equal("MUHASEBE-PC03", m.Name);
        Assert.True(LanPacket.TryParse(LanPacket.Announce("482913075", 45000), out var plain));
        Assert.Null(plain.Name);
        Assert.Throws<ArgumentException>(() => LanPacket.Announce("482913075", 45000, "bad name"));
        Assert.Throws<ArgumentException>(() => LanPacket.Announce("482913075", 45000, "pc.corp.example")); // tek etiket
    }

    [Theory]
    [InlineData("\"pc03\"", true)]
    [InlineData("\"\"", false)]
    [InlineData("\"pc 03\"", false)]
    [InlineData("\"pc\\u0000\"", false)]
    [InlineData("\"pc\\u202e03\"", false)]
    [InlineData("\"pç03\"", false)]
    [InlineData("\"482913075\"", false)]
    [InlineData("\"10.0.0.1\"", false)]
    [InlineData("\"pc.corp\"", false)]
    [InlineData("\"-pc\"", false)]
    [InlineData("5", false)]
    [InlineData("null", false)]
    [InlineData("[\"pc\"]", false)]
    public void Name_field_is_validated(string value, bool ok)
    {
        var json = "{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000,\"name\":" + value + "}";
        Assert.Equal(ok, LanPacket.TryParse(Encoding.UTF8.GetBytes(json), out _));
    }

    [Fact]
    public void Name_rules_duplicate_and_query_with_name()
    {
        Assert.False(LanPacket.TryParse("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000,\"name\":\"a\",\"name\":\"b\"}"u8, out _));
        Assert.False(LanPacket.TryParse("{\"p\":\"foxidesk-lan\",\"v\":1,\"q\":1,\"name\":\"a\"}"u8, out _));
        var longName = new string('a', 64);
        Assert.False(LanPacket.TryParse(Encoding.UTF8.GetBytes(
            "{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000,\"name\":\"" + longName + "\"}"), out _));
    }

    [Fact]
    public async Task Discovery_records_names_and_name_change_raises_event()
    {
        var hub = new FakeLanHub();
        var tb = hub.Join("10.0.0.2", 45100);
        await using var b = new LanDiscovery("222222222", () => tb, TimeProvider.System);
        int changes = 0;
        b.DevicesChanged += _ => Interlocked.Increment(ref changes);
        await b.HandlePacketAsync(LanPacket.Announce("333333333", 45000, "PC03"), From, tb, CancellationToken.None);
        Assert.Equal("PC03", Assert.Single(b.Devices).Name);
        await b.HandlePacketAsync(LanPacket.Announce("333333333", 45000, "PC03"), From, tb, CancellationToken.None);
        Assert.Equal(1, changes);
        await b.HandlePacketAsync(LanPacket.Announce("333333333", 45000), From, tb, CancellationToken.None);
        Assert.Null(Assert.Single(b.Devices).Name);
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Announced_name_is_sent_only_after_opt_in()
    {
        var hub = new FakeLanHub();
        var ta = hub.Join("10.0.0.1", 45100);
        var tb = hub.Join("10.0.0.2", 45100);
        await using var a = new LanDiscovery("111111111", () => ta, TimeProvider.System) { AnnounceInterval = TimeSpan.FromMilliseconds(100) };
        await using var b = new LanDiscovery("222222222", () => tb, TimeProvider.System) { AnnounceInterval = TimeSpan.FromMilliseconds(100) };
        a.Start();
        b.Start();
        a.SetAnnounce(45000);
        await Wait.UntilAsync(() => b.Devices.Count == 1, "duyuru");
        Assert.Null(b.Devices[0].Name); // varsayılan: ad yok (W-6)
        a.SetAnnounceName("MUHASEBE-PC03");
        await Wait.UntilAsync(() => b.Devices.Count == 1 && b.Devices[0].Name == "MUHASEBE-PC03", "adlı duyuru");
        Assert.Throws<ArgumentException>(() => a.SetAnnounceName("kötü ad"));
    }

    [Fact]
    public void Name_lookup_is_case_insensitive_and_detects_collisions()
    {
        var now = DateTimeOffset.UtcNow;
        var ep = new IPEndPoint(IPAddress.Loopback, 45000);
        var one = new LanDevice("111111111", ep, now) { Name = "MUHASEBE-PC03" };
        var other = new LanDevice("222222222", ep, now) { Name = "IK-PC01" };
        var spoof = new LanDevice("333333333", ep, now) { Name = "muhasebe-pc03" };
        var unnamed = new LanDevice("444444444", ep, now);

        Assert.Equal(LanNameMatch.One, LanNames.Find([one, other, unnamed], "muhasebe-PC03", out var d));
        Assert.Equal("111111111", d!.Id);
        Assert.Equal(LanNameMatch.None, LanNames.Find([one, other], "YOK-PC", out _));
        Assert.Equal(LanNameMatch.None, LanNames.Find([one], "482913075", out _));
        Assert.Equal(LanNameMatch.Ambiguous, LanNames.Find([one, other, spoof], "MUHASEBE-PC03", out d));
        Assert.Null(d);
        Assert.True(LanNames.IsDuplicated([one, other, spoof], one));
        Assert.False(LanNames.IsDuplicated([one, other, spoof], other));
        Assert.False(LanNames.IsDuplicated([one, unnamed], unnamed));
    }

    [Fact]
    public async Task Connect_by_dns_name_tries_ports_and_verifies_key()
    {
        await using var h = await LanHarness.StartAsync(FakeConsent.Reject());
        int port = h.Agent.LanPort!.Value;
        // İlk denenen port kapalı (dinleyen yok); bir sonraki host'un portu.
        await using var v = await ViewerConnector.ConnectLanByNameAsync("muhasebe-pc03.corp.example", h.Agent.Id, h.ViewerIdentity, "Ali",
            h.KnownHosts, ViewerOptions.Default, TestTimings.Fast, _ => Task.FromResult(new[] { IPAddress.IPv6Loopback, IPAddress.Loopback }),
            CancellationToken.None, firstPort: port - 1, portAttempts: 2);
        Assert.Equal(h.Agent.Id, v.TargetId);

        // Ad başka bir cihaza çözülürse (beklenen ID farklı) TLS'te kesilir.
        using var other = SoftwareDeviceIdentity.CreateEphemeral();
        await Assert.ThrowsAsync<LanIdMismatchException>(() => ViewerConnector.ConnectLanByNameAsync("pc03", LanId.For(other), h.ViewerIdentity, "Ali",
            new MemoryKnownHosts(), ViewerOptions.Default, TestTimings.Fast, _ => Task.FromResult(new[] { IPAddress.Loopback }),
            CancellationToken.None, firstPort: port, portAttempts: 1));
    }

    [Fact]
    public async Task Connect_by_name_errors()
    {
        using var id = SoftwareDeviceIdentity.CreateEphemeral();
        var known = new MemoryKnownHosts();
        Task<ViewerSession> Go(string name, Func<string, Task<IPAddress[]>> resolve) =>
            ViewerConnector.ConnectLanByNameAsync(name, null, id, "A", known, ViewerOptions.Default, TestTimings.Fast, resolve,
                CancellationToken.None, firstPort: 1, portAttempts: 1);
        Assert.Equal("bad_request", (await Assert.ThrowsAsync<RelayException>(() => Go("kötü ad", _ => Task.FromResult(Array.Empty<IPAddress>())))).Code);
        Assert.Equal(LanErrorCodes.NameNotFound, (await Assert.ThrowsAsync<RelayException>(() =>
            Go("yok-pc", _ => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound))))).Code);
        Assert.Equal(LanErrorCodes.NameNotFound, (await Assert.ThrowsAsync<RelayException>(() =>
            Go("v6-only", _ => Task.FromResult(new[] { IPAddress.IPv6Loopback })))).Code);
        Assert.Equal(RelayErrorCodes.Unreachable, (await Assert.ThrowsAsync<RelayException>(() =>
            Go("kapali-pc", _ => Task.FromResult(new[] { IPAddress.Loopback })))).Code);
    }
}
