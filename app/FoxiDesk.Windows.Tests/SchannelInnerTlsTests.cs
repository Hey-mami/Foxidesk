using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Windows.Tests;

/// <summary>Gerçek Go relay'i sınıftaki tüm testler için bir kez derleyip başlatır (yalnızca Windows'ta).</summary>
public sealed class GoRelayFixture : IAsyncLifetime
{
    internal GoRelay? Relay { get; private set; }

    public async Task InitializeAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        Relay = await GoRelay.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (Relay is not null) await Relay.DisposeAsync();
    }
}

/// <summary>
/// En önemli Windows testi: uçtan uca iç TLS (SslStream, karşılıklı sertifika) Windows SChannel üzerinde
/// gerçek Go relay ile çalışıyor mu? Viewer'ın istemci sertifikası gönderilmeli ("No credentials are available"
/// hatası çıkmamalı), iki taraf da karşı tarafın SPKI'sini görmeli, güvenlik kodları eşit olmalı, karolar gelmeli.
/// </summary>
public sealed class SchannelInnerTlsTests(GoRelayFixture fixture, ITestOutputHelper output) : IClassFixture<GoRelayFixture>
{
    [WindowsFact]
    public async Task Cng_host_and_cng_viewer_complete_session_over_schannel()
    {
        using var hostKey = new TestCngKey();
        using var viewerKey = new TestCngKey();
        using var host = hostKey.Create(Path.Combine(hostKey.Dir, "device.cer"));
        using var viewer = viewerKey.Create(Path.Combine(viewerKey.Dir, "device.cer"));
        await RunSessionAsync(host, viewer, "CNG/CNG");
    }

    [WindowsFact]
    public async Task Software_host_and_software_viewer_complete_session_over_schannel()
    {
        using var host = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewer = SoftwareDeviceIdentity.CreateEphemeral();
        await RunSessionAsync(host, viewer, "Software/Software");
    }

    [WindowsFact]
    public async Task Cng_host_and_software_viewer_complete_session_over_schannel()
    {
        using var hostKey = new TestCngKey();
        using var host = hostKey.Create(Path.Combine(hostKey.Dir, "device.cer"));
        using var viewer = SoftwareDeviceIdentity.CreateEphemeral();
        await RunSessionAsync(host, viewer, "CNG/Software");
    }

    private async Task RunSessionAsync(IDeviceIdentity hostId, IDeviceIdentity viewerId, string label)
    {
        var relay = fixture.Relay;
        if (relay is null)
        {
            // CI'da Go kurulu olmalı (setup-go); orada atlamak bu testin amacını boşa çıkarır.
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase),
                "CI ortamında `go` bulunamadı: gerçek relay derlenemedi, SChannel testi çalıştırılamıyor.");
            output.WriteLine("ATLANDI: `go` PATH'te yok, gerçek relay başlatılamadı.");
            return;
        }

        var platform = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        var audit = new MemoryAuditLog();
        await using var agent = new HostAgent(relay.Endpoint, hostId, platform, audit) { Timings = TestTimings.Fast };
        var started = new TaskCompletionSource<SessionInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.SessionStarted += s => started.TrySetResult(s);
        using var cts = new CancellationTokenSource();
        var assigned = Wait.ForEventAsync<string>(a => agent.IdAssigned += a, 20_000);
        var run = agent.RunAsync(cts.Token);
        string id = await assigned;
        Assert.Matches("^[1-9][0-9]{8}$", id);
        output.WriteLine($"[{label}] host ID: {id}");

        ViewerSession v;
        try
        {
            v = await ViewerConnector.ConnectAsync(relay.Endpoint, viewerId, id, "Ali",
                new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None);
        }
        catch (RelayException e)
        {
            output.WriteLine("Relay çıktısı:\n" + relay.Output);
            Assert.Fail($"[{label}] Viewer bağlanamadı ({e.Code}): {e.Message}. " +
                        "Kod 'tls' ise SChannel karşılıklı TLS el sıkışması başarısız (ör. 'No credentials are available').");
            throw; // erişilmez
        }

        await using (v)
        {
            var rec = new ViewerRecorder(v).Start();

            var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(consent.Accepted, $"[{label}] Onay kabul edilmeliydi.");

            var info = await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            string expectedCode = SecurityCode.Compute(hostId.SpkiSha256, viewerId.SpkiSha256);
            Assert.True(expectedCode == v.SecurityCode,
                $"[{label}] Viewer güvenlik kodu beklenenden farklı: {v.SecurityCode} != {expectedCode}");
            Assert.True(info.SecurityCode == v.SecurityCode,
                $"[{label}] Host ve viewer güvenlik kodları eşit olmalı: host {info.SecurityCode}, viewer {v.SecurityCode}");
            // Host viewer'ın SPKI'sini gördüyse istemci sertifikası SChannel tarafından gerçekten gönderilmiştir.
            Assert.True(Convert.ToHexStringLower(viewerId.SpkiSha256) == info.PeerFingerprintHex,
                $"[{label}] Host, viewer'ın istemci sertifikasını görmeli: {info.PeerFingerprintHex}");
            Assert.True(Convert.ToHexStringLower(hostId.SpkiSha256) == v.PeerFingerprintHex,
                $"[{label}] Viewer, host'un sunucu sertifikasını görmeli: {v.PeerFingerprintHex}");
            output.WriteLine($"[{label}] güvenlik kodu: {v.SecurityCode}");

            await Wait.UntilAsync(() => rec.Tiles.Count >= 3, $"[{label}] karolar Go relay üzerinden gelmeli",
                () => $"karo {rec.Tiles.Count}, ekran bilgisi {rec.ScreenInfos.Count}, " +
                      $"kapandı: {(rec.Closed.Task.IsCompleted ? rec.Closed.Task.Result : "hayır")}, PING/PONG {v.RttCounters}, " +
                      $"yakalanan kare {platform.FramesCaptured}", 15_000);
            output.WriteLine($"[{label}] {rec.Tiles.Count} karo güncellemesi alındı.");
        }

        await cts.CancelAsync();
        try { await run.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }

        Assert.False(relay.Output.Contains("\"Ali\"", StringComparison.Ordinal),
            "Relay logu içerik (viewer adı) içermemeli; yalnızca meta veri.");
    }
}
