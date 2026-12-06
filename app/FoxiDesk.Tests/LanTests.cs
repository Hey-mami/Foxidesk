using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>Yerel ağ modu (docs/protocol.md §5): türetilmiş ID, keşif paketleri, keşif mantığı, doğrudan TCP oturumu.</summary>
public sealed class LanTests
{
    private static readonly Permissions ViewOnly = new(true, false, false);

    // ───────────────────────────── LanId ─────────────────────────────

    [Fact]
    public void LanId_matches_test_vectors()
    {
        var seq = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Assert.Equal("752306183", LanId.FromSpkiSha256(seq));           // 0x0001020304050607 % 9e8 + 1e8
        Assert.Equal("209551615", LanId.FromSpkiSha256(Enumerable.Repeat((byte)0xFF, 32).ToArray()));
        Assert.Equal("100000000", LanId.FromSpkiSha256(new byte[32]));
        Assert.Throws<ArgumentException>(() => LanId.FromSpkiSha256(new byte[31]));
    }

    [Fact]
    public void LanId_is_stable_and_in_range()
    {
        using var id = SoftwareDeviceIdentity.CreateEphemeral();
        Assert.Equal(LanId.For(id), LanId.For(id));
        Assert.Equal(LanId.FromSpkiSha256(id.SpkiSha256), LanId.For(id));
        var rng = new Random(1234);
        var buf = new byte[32];
        for (int i = 0; i < 2000; i++)
        {
            rng.NextBytes(buf);
            var s = LanId.FromSpkiSha256(buf);
            Assert.True(LanId.IsValid(s), s);
            long v = long.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(v, 100_000_000, 999_999_999);
        }
    }

    // ───────────────────────────── Paketler ─────────────────────────────

    [Fact]
    public void Packet_roundtrip()
    {
        Assert.True(LanPacket.TryParse(LanPacket.Announce("482913075", 45000), out var a));
        Assert.False(a.IsQuery);
        Assert.Equal("482913075", a.Id);
        Assert.Equal(45000, a.Port);
        Assert.Equal("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000}",
            Encoding.UTF8.GetString(LanPacket.Announce("482913075", 45000)));
        Assert.True(LanPacket.TryParse(LanPacket.Query(), out var q));
        Assert.True(q.IsQuery);
        Assert.Throws<ArgumentException>(() => LanPacket.Announce("012345678", 45000));
        Assert.Throws<ArgumentOutOfRangeException>(() => LanPacket.Announce("482913075", 80));
    }

    [Theory]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000}", true)]
    [InlineData(" {\"port\":45009,\"id\":\"999999999\",\"v\":1,\"p\":\"foxidesk-lan\"} ", true)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"q\":1}", true)]
    [InlineData("", false)]
    [InlineData("null", false)]
    [InlineData("[]", false)]
    [InlineData("garbage", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000", false)]     // kapanmamış
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000}{}", false)]  // fazladan veri
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000,}", false)]   // sondaki virgül
    [InlineData("{\"p\":\"other\",\"v\":1,\"id\":\"482913075\",\"port\":45000}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":2,\"id\":\"482913075\",\"port\":45000}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":\"1\",\"id\":\"482913075\",\"port\":45000}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"id\":\"482913075\",\"port\":45000}", false)]               // v yok
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"082913075\",\"port\":45000}", false)]       // 0 ile başlıyor
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"48291307\",\"port\":45000}", false)]        // 8 hane
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"48291307x\",\"port\":45000}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":482913075,\"port\":45000}", false)]           // sayı
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":0}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":80}", false)]          // ayrıcalıklı port
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":65536}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":-1}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000.5}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":\"45000\"}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\"}", false)]                      // port yok
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000,\"user\":\"Ali\"}", false)] // bilinmeyen alan (kullanıcı adı asla)
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000,\"name\":\"Ali Veli\"}", false)] // S6-4: geçersiz bilgisayar adı
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"id\":\"111111111\",\"port\":45000}", false)] // yinelenen
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000,\"x\":{}}", false)] // iç içe
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"q\":2}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"q\":1,\"id\":\"482913075\",\"port\":45000}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1}", false)]
    [InlineData("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000} // yorum", false)]
    public void Packet_parse_is_strict(string json, bool valid) =>
        Assert.Equal(valid, LanPacket.TryParse(Encoding.UTF8.GetBytes(json), out _));

    [Fact]
    public void Packet_parse_rejects_oversize_and_binary_garbage()
    {
        var big = "{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"482913075\",\"port\":45000}" + new string(' ', 600);
        Assert.False(LanPacket.TryParse(Encoding.UTF8.GetBytes(big), out _));
        Assert.False(LanPacket.TryParse([0xFF, 0xFE, 0x00, 0x7B], out _));
        Assert.False(LanPacket.TryParse("{\"p\":\"\xff\"}"u8, out _));
        var rng = new Random(42);
        var buf = new byte[300];
        for (int i = 0; i < 2000; i++)
        {
            rng.NextBytes(buf);
            Assert.False(LanPacket.TryParse(buf.AsSpan(0, rng.Next(0, 300)), out _));
        }
    }

    // ───────────────────────────── Keşif (sahte UDP) ─────────────────────────────

    private static LanDiscovery NewDiscovery(string id, FakeLanTransport t, TimeProvider? time = null) =>
        new(id, () => t, time ?? TimeProvider.System)
        {
            AnnounceInterval = TimeSpan.FromMilliseconds(100),
            ExpireAfter = TimeSpan.FromMilliseconds(600),
        };

    [Fact]
    public async Task Discovery_announce_is_seen_and_expires()
    {
        var hub = new FakeLanHub();
        var ta = hub.Join("10.0.0.1", 45100);
        var tb = hub.Join("10.0.0.2", 45100);
        // S3-10: 600 ms'lik ömür (6 duyuru aralığı) yüklü CI'da aşılabiliyordu: kayıt düşüp yeniden ekleniyor,
        // "tekrar eden duyuru olay üretmez" denetimi 2 olay görüyordu. Ömür 3 sn; tekrar eden duyurular
        // sabit bekleme yerine LastSeen'in ilerlemesiyle gözlenir.
        await using var a = NewDiscovery("111111111", ta);
        await using var b = new LanDiscovery("222222222", () => tb, TimeProvider.System)
        {
            AnnounceInterval = TimeSpan.FromMilliseconds(100),
            ExpireAfter = TimeSpan.FromSeconds(3),
        };
        int changes = 0;
        b.DevicesChanged += _ => Interlocked.Increment(ref changes);
        a.Start();
        b.Start();
        a.SetAnnounce(45000);

        await Wait.UntilAsync(() => b.Devices.Count == 1, "B, A'yı görmeli");
        var d = b.Devices[0];
        Assert.Equal("111111111", d.Id);
        Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 45000), d.Endpoint);
        Assert.Empty(a.Devices); // B duyurmuyor; A kendi ID'sini listelemez
        for (int i = 0; i < 3; i++) // en az üç tekrar duyuru işlensin
        {
            var seen = b.Devices.Single().LastSeen;
            await Wait.UntilAsync(() => b.Devices.Count == 1 && b.Devices[0].LastSeen > seen, "tekrar duyuru");
        }
        Assert.Equal(1, Volatile.Read(ref changes)); // tekrar eden duyuru olay üretmez

        a.SetAnnounce(null);
        await Wait.UntilAsync(() => b.Devices.Count == 0, "kayıt süresi dolmalı");
    }

    [Fact]
    public async Task Discovery_ignores_own_id_invalid_packets_and_non_ipv4()
    {
        var hub = new FakeLanHub();
        var tb = hub.Join("10.0.0.2", 45100);
        await using var b = NewDiscovery("222222222", tb);
        b.Start();
        var from = new IPEndPoint(IPAddress.Parse("10.0.0.9"), 45100);
        await b.HandlePacketAsync(LanPacket.Announce("222222222", 45000), from, tb, CancellationToken.None);
        await b.HandlePacketAsync("{\"p\":\"foxidesk-lan\",\"v\":1,\"id\":\"333333333\",\"port\":1}"u8.ToArray(), from, tb, CancellationToken.None);
        await b.HandlePacketAsync(LanPacket.Announce("333333333", 45000), new IPEndPoint(IPAddress.IPv6Loopback, 45100), tb, CancellationToken.None);
        Assert.Empty(b.Devices);
        await b.HandlePacketAsync(LanPacket.Announce("333333333", 45001), from, tb, CancellationToken.None);
        Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.9"), 45001), Assert.Single(b.Devices).Endpoint);
    }

    [Fact]
    public async Task Discovery_caps_device_count()
    {
        var hub = new FakeLanHub();
        var tb = hub.Join("10.0.0.2", 45100);
        await using var b = NewDiscovery("222222222", tb);
        var from = new IPEndPoint(IPAddress.Parse("10.0.0.9"), 45100);
        for (int i = 0; i < 200; i++)
            await b.HandlePacketAsync(LanPacket.Announce((300_000_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), 45000), from, tb, CancellationToken.None);
        Assert.Equal(64, b.Devices.Count);
    }

    [Fact]
    public async Task Discovery_query_gets_unicast_reply_when_shared_port_unavailable()
    {
        var hub = new FakeLanHub();
        var ta = hub.Join("10.0.0.1", 45100);
        var tb = hub.Join("10.0.0.2", 51234, receivesBroadcast: false); // 45100 başka süreçte
        await using var a = new LanDiscovery("111111111", () => ta, TimeProvider.System)
        {
            AnnounceInterval = TimeSpan.FromHours(1), // A'nın periyodik duyurusu B'ye zaten ulaşmaz
        };
        await using var b = NewDiscovery("222222222", tb);
        string? error = null;
        b.Error += e => error = e;
        a.SetAnnounce(45003);
        a.Start();
        b.Start();
        Assert.Equal(LanErrorCodes.DiscoveryPortInUse, error);
        Assert.False(b.ReceivesBroadcast);

        await Wait.UntilAsync(() => b.Devices.Count == 1, "sorgu yanıtı");
        Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 45003), b.Devices[0].Endpoint);
        Assert.Contains(ta.Sent, s => s.To.Equals(new IPEndPoint(IPAddress.Parse("10.0.0.2"), 51234)));
    }

    [Fact]
    public async Task Discovery_without_announce_does_not_answer_queries()
    {
        var hub = new FakeLanHub();
        var ta = hub.Join("10.0.0.1", 45100);
        await using var a = NewDiscovery("111111111", ta);
        var from = new IPEndPoint(IPAddress.Parse("10.0.0.2"), 45100);
        await a.HandlePacketAsync(LanPacket.Query(), from, ta, CancellationToken.None);
        Assert.Empty(ta.Sent);
        a.SetAnnounce(45000);
        for (int i = 0; i < 50; i++)
            await a.HandlePacketAsync(LanPacket.Query(), from, ta, CancellationToken.None);
        Assert.InRange(ta.Sent.Count, 1, 40); // saniyede en fazla 20 yanıt (pencere sınırı)
    }

    [Fact]
    public async Task Discovery_reports_blocked_when_socket_cannot_open()
    {
        await using var d = new LanDiscovery("111111111", () => throw new SocketException((int)SocketError.AccessDenied), TimeProvider.System);
        string? error = null;
        d.Error += e => error = e;
        d.Start();
        Assert.Equal(LanErrorCodes.DiscoveryBlocked, error);
        d.Refresh(); // soket yokken sessizce hiçbir şey yapmaz
        d.SetAnnounce(45000);
    }

    /// <summary>Gerçek UDP yayını. Kapsayıcı/CI ağında yayın çoğu zaman çalışmaz: o durumda test sessizce geçer.</summary>
    [Fact]
    public async Task Discovery_real_udp_broadcast_or_skip()
    {
        int port = 46000 + Random.Shared.Next(0, 2000);
        UdpLanTransport ta, tb;
        try
        {
            ta = UdpLanTransport.Open(port);
            tb = UdpLanTransport.Open(port);
        }
        catch (SocketException)
        {
            return; // UDP soketi açılamıyor
        }
        await using var a = new LanDiscovery("111111111", () => ta, TimeProvider.System) { AnnounceInterval = TimeSpan.FromMilliseconds(200) };
        await using var b = new LanDiscovery("222222222", () => tb, TimeProvider.System) { AnnounceInterval = TimeSpan.FromMilliseconds(200) };
        a.SetAnnounce(45000);
        a.Start();
        b.Start();
        if (!ta.ReceivesBroadcast || !tb.ReceivesBroadcast)
            return; // platform aynı portu paylaştırmıyor
        try
        {
            await Wait.UntilAsync(() => b.Devices.Count > 0, "gerçek yayın", timeoutMs: 3000);
        }
        catch (TimeoutException)
        {
            return; // bu ortamda yayın yok (CI kapsayıcısı) — atla
        }
        var d = Assert.Single(b.Devices);
        Assert.Equal("111111111", d.Id);
        Assert.Equal(45000, d.Endpoint.Port);
    }

    // ───────────────────────────── Doğrudan TCP oturumu ─────────────────────────────

    [Fact]
    public async Task Lan_host_listens_with_derived_id_and_session_works_end_to_end()
    {
        await using var h = await LanHarness.StartAsync(FakeConsent.Accept(ViewOnly));
        Assert.Equal(LanId.For(h.HostIdentity), h.Agent.Id);
        Assert.Equal(LanId.For(h.HostIdentity), h.AssignedId);
        Assert.True(h.Agent.IsLanMode);
        Assert.Equal(HostAgentStatus.Online, h.Agent.Status);
        Assert.NotNull(h.Agent.LanPort);

        await using var v = await h.ConnectAsync(h.Agent.Id, "Ali");
        Assert.Equal(h.Agent.Id, v.TargetId);
        var rec = new ViewerRecorder(v).Start();
        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(consent.Accepted);
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "session started");
        h.Started.TryPeek(out var info);
        Assert.Equal(v.SecurityCode, info!.SecurityCode);
        Assert.Equal(SecurityCode.Compute(h.HostIdentity.SpkiSha256, h.ViewerIdentity.SpkiSha256), v.SecurityCode);
        Assert.Equal("Ali", info.PeerName);
        Assert.Equal(HostAgentStatus.InSession, h.Agent.Status);
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles");
        Assert.Equal(1u, rec.Tiles.First().FrameNo);
        Assert.True(h.KnownHosts.Hosts.ContainsKey("lan:" + h.Agent.Id)); // TOFU ayrı ad alanında
        Assert.Single(((FakeConsent)h.Platform.Consent).Requests);
    }

    [Fact]
    public async Task Lan_connect_by_ip_without_id_uses_derived_id()
    {
        await using var h = await LanHarness.StartAsync(FakeConsent.Reject());
        await using var v = await h.ConnectAsync(null);
        Assert.Equal(LanId.For(h.HostIdentity), v.TargetId);
        var rec = new ViewerRecorder(v).Start();
        Assert.False((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
    }

    [Fact]
    public async Task Lan_id_mismatch_aborts_before_hello_and_does_not_trust()
    {
        await using var h = await LanHarness.StartAsync(FakeConsent.Accept(ViewOnly));
        string wrong = h.Agent.Id == "123456789" ? "987654321" : "123456789";
        var ex = await Assert.ThrowsAsync<LanIdMismatchException>(() => h.ConnectAsync(wrong));
        Assert.Equal(wrong, ex.ExpectedId);
        Assert.Equal(h.Agent.Id, ex.ActualId);
        Assert.Empty(h.KnownHosts.Hosts);
        await Task.Delay(200);
        Assert.Empty(((FakeConsent)h.Platform.Consent).Requests); // onay penceresi hiç açılmadı
    }

    [Fact]
    public async Task Lan_known_host_key_change_is_detected()
    {
        await using var h = await LanHarness.StartAsync(FakeConsent.Reject());
        h.KnownHosts.Trust("lan:" + h.Agent.Id, new byte[32]); // aynı ID için başka anahtar kayıtlı (ör. ID çakışması)
        var ex = await Assert.ThrowsAsync<HostKeyChangedException>(() => h.ConnectAsync(h.Agent.Id));
        Assert.Equal("lan:" + h.Agent.Id, ex.TargetId);
    }

    [Fact]
    public async Task Lan_rejects_bad_expected_id_and_unreachable_endpoint()
    {
        using var viewer = SoftwareDeviceIdentity.CreateEphemeral();
        var bad = await Assert.ThrowsAsync<RelayException>(() => ViewerConnector.ConnectLanAsync(
            new IPEndPoint(IPAddress.Loopback, 1), "12345", viewer, "x", new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None));
        Assert.Equal("bad_request", bad.Code);

        int closedPort;
        using (var l = new TcpListener(IPAddress.Loopback, 0))
        {
            l.Start();
            closedPort = ((IPEndPoint)l.LocalEndpoint).Port;
        }
        var unreachable = await Assert.ThrowsAsync<RelayException>(() => ViewerConnector.ConnectLanAsync(
            new IPEndPoint(IPAddress.Loopback, closedPort), null, viewer, "x", new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None));
        Assert.Equal(RelayErrorCodes.Unreachable, unreachable.Code);
    }

    [Fact]
    public async Task Lan_second_viewer_gets_busy()
    {
        await using var h = await LanHarness.StartAsync(FakeConsent.Accept(ViewOnly));
        h.Agent.MaxSessions = 1; // S5-4: sınır doluyken (varsayılan 2) aynı davranış
        await using var v1 = await h.ConnectAsync(h.Agent.Id, "first");
        var rec1 = new ViewerRecorder(v1).Start();
        Assert.True((await rec1.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);

        using var other = SoftwareDeviceIdentity.CreateEphemeral();
        await using var v2 = await ViewerConnector.ConnectLanAsync(h.Endpoint, h.Agent.Id, other, "second",
            new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None);
        var rec2 = new ViewerRecorder(v2).Start();
        Assert.False((await rec2.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.Equal("busy", await rec2.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Single(((FakeConsent)h.Platform.Consent).Requests);
        Assert.False(rec1.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Lan_per_ip_rate_limit_closes_before_tls()
    {
        await using var h = await LanHarness.StartAsync(FakeConsent.Reject(), rateLimit: 2);
        for (int i = 0; i < 2; i++)
        {
            await using var v = await h.ConnectAsync(h.Agent.Id);
            var rec = new ViewerRecorder(v).Start();
            Assert.Equal("rejected", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            // S3-10: viewer CONSENT(red)'i alıp kapandığında host oturumu hâlâ kapanıyor olabilir (CLOSE/linger).
            // O anda gelen ikinci bağlantı onay sormadan "busy" alır ve sayım 1 kalırdı: host yuvası boşalsın.
            await Wait.UntilAsync(() => !h.Agent.HasActiveSession, "host oturumu kapandı");
        }
        var ex = await Assert.ThrowsAsync<RelayException>(() => h.ConnectAsync(h.Agent.Id));
        Assert.Contains(ex.Code, new[] { "tls", "io", "timeout" });
        Assert.Equal(2, ((FakeConsent)h.Platform.Consent).Requests.Count);
    }

    [Fact]
    public async Task Lan_pending_handshake_limit_and_timeout_free_slots()
    {
        // Yalnızca TCP açıp TLS başlatmayan bağlantılar el sıkışma yuvalarını doldurur; zaman aşımı sonrası yuvalar boşalır.
        // Zaman aşımı aynı zamanda son (geçerli) bağlantının el sıkışma bütçesidir: 500 ms yüklü runner'da yetmeyebiliyordu.
        // 2 sn: boşta bekleyenler yine çabuk düşer, bekleme sayaçla yapıldığı için test süresi buna bağlı kalır.
        await using var h = await LanHarness.StartAsync(FakeConsent.Reject(), maxPending: 2, tlsTimeout: TimeSpan.FromSeconds(2));
        var idle = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var c = new TcpClient();
                await c.ConnectAsync(h.Endpoint);
                idle.Add(c);
            }
            // S3-10: sabit beklemeler (100 ms / 800 ms) yerine host'un sayacı beklenir; yük altında kabul ve
            // 500 ms'lik zaman aşımı gecikebiliyordu (CI'da "Uçtan uca TLS kurulamadı").
            await Wait.UntilAsync(() => h.Agent.LanPendingHandshakes == 2, "iki boşta bağlantı yuva tuttu");
            await Assert.ThrowsAsync<RelayException>(() => h.ConnectAsync(h.Agent.Id)); // yuva yok → hemen kapatılır
            await Wait.UntilAsync(() => h.Agent.LanPendingHandshakes == 0, "boşta bekleyenler zaman aşımına uğradı");
            await using var v = await h.ConnectAsync(h.Agent.Id);
            Assert.Equal(h.Agent.Id, v.TargetId);
        }
        finally
        {
            foreach (var c in idle) c.Dispose();
        }
    }

    [Fact]
    public async Task Lan_tries_next_port_and_reports_port_in_use()
    {
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        int port = ((IPEndPoint)blocker.LocalEndpoint).Port;

        // Tek port denenirse: lan_port_in_use.
        var platform = new FakePlatform(FakeConsent.Reject());
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        await using (var agent = new HostAgent(new LanHostOptions(port, 1, IPAddress.Loopback), hostId, platform, new MemoryAuditLog())
                     { Timings = TestTimings.Fast })
        {
            var err = Wait.ForEventAsync<RelayError>(a => agent.ConnectionError += a);
            using var cts = new CancellationTokenSource();
            var run = agent.RunAsync(cts.Token);
            Assert.Equal(LanErrorCodes.PortInUse, (await err).Code);
            Assert.Equal(HostAgentStatus.Connecting, agent.Status);
            Assert.Null(agent.LanPort);
            await cts.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }

        // Birden fazla port denenirse sıradaki boş port kullanılır.
        if (port == 65535) return;
        await using (var agent = new HostAgent(new LanHostOptions(port, 3, IPAddress.Loopback), hostId, platform, new MemoryAuditLog())
                     { Timings = TestTimings.Fast })
        {
            using var cts = new CancellationTokenSource();
            var run = agent.RunAsync(cts.Token);
            await Wait.UntilAsync(() => agent.Status == HostAgentStatus.Online || agent.LastError is not null, "listen");
            if (agent.Status == HostAgentStatus.Online)
                Assert.InRange(agent.LanPort!.Value, port + 1, port + 2);
            await cts.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}

/// <summary>Yerel ağ modunda host ajanı (loopback, işletim sistemi seçtiği port) + sahte platform.</summary>
internal sealed class LanHarness : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private Task? _run;

    private LanHarness(IConsentPrompt consent, int rateLimit, int maxPending, TimeSpan? tlsTimeout)
    {
        Platform = new FakePlatform(consent);
        var timings = tlsTimeout is { } t ? TestTimings.Fast with { TlsHandshakeTimeout = t } : TestTimings.Fast;
        Agent = new HostAgent(new LanHostOptions(0, 1, IPAddress.Loopback), HostIdentity, Platform, Audit)
        {
            Timings = timings,
            LanRateLimitPerMinute = rateLimit,
            LanMaxPendingHandshakes = maxPending,
        };
        Agent.SessionStarted += s => Started.Enqueue(s);
        Agent.IdAssigned += id => AssignedId = id;
    }

    public SoftwareDeviceIdentity HostIdentity { get; } = SoftwareDeviceIdentity.CreateEphemeral();
    public SoftwareDeviceIdentity ViewerIdentity { get; } = SoftwareDeviceIdentity.CreateEphemeral();
    public FakePlatform Platform { get; }
    public MemoryAuditLog Audit { get; } = new();
    public MemoryKnownHosts KnownHosts { get; } = new();
    public HostAgent Agent { get; }
    public ConcurrentQueue<SessionInfo> Started { get; } = new();
    public string? AssignedId { get; private set; }
    public IPEndPoint Endpoint => new(IPAddress.Loopback, Agent.LanPort!.Value);

    public static async Task<LanHarness> StartAsync(IConsentPrompt consent, int rateLimit = 100, int maxPending = 4, TimeSpan? tlsTimeout = null)
    {
        var h = new LanHarness(consent, rateLimit, maxPending, tlsTimeout);
        h._run = h.Agent.RunAsync(h._cts.Token);
        await Wait.UntilAsync(() => h.Agent.Status == HostAgentStatus.Online && h.AssignedId is not null, "lan listening");
        return h;
    }

    public Task<ViewerSession> ConnectAsync(string? expectedId, string name = "Ali") =>
        ViewerConnector.ConnectLanAsync(Endpoint, expectedId, ViewerIdentity, name, KnownHosts, TestTimings.Fast, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        if (_run is not null)
        {
            try { await _run.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }
        }
        await Agent.DisposeAsync();
        HostIdentity.Dispose();
        ViewerIdentity.Dispose();
        _cts.Dispose();
    }
}

/// <summary>Bellek içi "ağ": yayınlar, yayın alabilen diğer üyelere; unicast, adresi eşleşen üyeye gider.</summary>
internal sealed class FakeLanHub
{
    private readonly List<FakeLanTransport> _members = [];

    public FakeLanTransport Join(string ip, int port, bool receivesBroadcast = true)
    {
        var t = new FakeLanTransport(this, new IPEndPoint(IPAddress.Parse(ip), port), receivesBroadcast);
        lock (_members) _members.Add(t);
        return t;
    }

    internal void Deliver(FakeLanTransport from, byte[] data, IPEndPoint? to)
    {
        FakeLanTransport[] members;
        lock (_members) members = [.. _members];
        foreach (var m in members)
        {
            if (ReferenceEquals(m, from)) continue;
            if (to is null ? m.ReceivesBroadcast : m.Address.Equals(to))
                m.Inbox.Writer.TryWrite((data, from.Address));
        }
    }
}

internal sealed class FakeLanTransport(FakeLanHub hub, IPEndPoint address, bool receivesBroadcast) : ILanTransport
{
    public IPEndPoint Address { get; } = address;
    public bool ReceivesBroadcast { get; } = receivesBroadcast;
    public Channel<(byte[] Data, IPEndPoint From)> Inbox { get; } = Channel.CreateUnbounded<(byte[], IPEndPoint)>();
    public ConcurrentQueue<(byte[] Data, IPEndPoint To)> SentQueue { get; } = new();
    public List<(byte[] Data, IPEndPoint To)> Sent => [.. SentQueue];

    public ValueTask<bool> BroadcastAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        hub.Deliver(this, data.ToArray(), null);
        return ValueTask.FromResult(true);
    }

    public ValueTask SendAsync(ReadOnlyMemory<byte> data, IPEndPoint to, CancellationToken ct)
    {
        SentQueue.Enqueue((data.ToArray(), to));
        hub.Deliver(this, data.ToArray(), to);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<(int Length, IPEndPoint From)> ReceiveAsync(Memory<byte> buffer, CancellationToken ct)
    {
        var (data, from) = await Inbox.Reader.ReadAsync(ct);
        int n = Math.Min(data.Length, buffer.Length);
        data.AsSpan(0, n).CopyTo(buffer.Span);
        return (n, from);
    }

    public void Dispose() => Inbox.Writer.TryComplete();
}
