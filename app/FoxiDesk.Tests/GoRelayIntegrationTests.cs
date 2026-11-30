using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>
/// Gerçek Go relay (relay/) + gerçek C# host/viewer. `go` PATH'te yoksa test atlanır (geçer).
/// İki dilin protokol uyumunu doğrular: kayıt imzası, pin, eşleştirme, iç TLS, oturum.
/// </summary>
public sealed class GoRelayIntegrationTests
{
    [Fact]
    public async Task Csharp_host_and_viewer_work_through_real_go_relay()
    {
        await using var relay = await GoRelay.StartAsync();
        if (relay is null) return; // go yok: atla

        var platform = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var audit = new MemoryAuditLog();
        await using var agent = new HostAgent(relay.Endpoint, hostId, platform, audit) { Timings = TestTimings.Fast };
        using var cts = new CancellationTokenSource();
        var assigned = Wait.ForEventAsync<string>(a => agent.IdAssigned += a, 20_000);
        var logs = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void OnLog(string m) => logs.Enqueue($"{DateTime.UtcNow:HH:mm:ss.fff} {m}");
        FoxiDesk.Core.Diagnostics.CoreLog.Message += OnLog;
        try
        {
            agent.StatusChanged += st => OnLog("status " + st);
            var run = agent.RunAsync(cts.Token);
            string id;
            try { id = await assigned; }
            catch (TimeoutException)
            {
                Assert.Fail("Host 20 sn içinde ID alamadı.\nCore logları:\n" + string.Join("\n", logs)
                            + "\nRelay çıktısı:\n" + relay.Output);
                return;
            }
            await RunSessionAsync(relay, agent, platform, hostId, viewerId, id, cts, run);
        }
        finally { FoxiDesk.Core.Diagnostics.CoreLog.Message -= OnLog; }
    }

    private static async Task RunSessionAsync(GoRelay relay, HostAgent agent, FakePlatform platform,
        SoftwareDeviceIdentity hostId, SoftwareDeviceIdentity viewerId, string id, CancellationTokenSource cts, Task run)
    {
        Assert.Matches("^[1-9][0-9]{8}$", id);

        await using var v = await ViewerConnector.ConnectAsync(relay.Endpoint, viewerId, id, "Ali",
            new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None);
        var rec = new ViewerRecorder(v).Start();

        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(consent.Accepted);
        Assert.Equal(SecurityCode.Compute(hostId.SpkiSha256, viewerId.SpkiSha256), v.SecurityCode);
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles via go relay", 15_000);

        await v.SendKeyAsync(0x1E, up: false, extended: false);
        await v.SendKeyAsync(0x1E, up: true, extended: false);
        await Wait.UntilAsync(() => platform.RecordingInput.Events.Contains("key:30:True:False"), "key via go relay", 15_000);

        await cts.CancelAsync();
        try { await run.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }

        // Relay logları yalnızca meta veri içermeli: viewer adı ("Ali") iç TLS içinde gitti, logda olmamalı.
        Assert.DoesNotContain("\"Ali\"", relay.Output);
    }
}
