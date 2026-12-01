using System.Collections.Concurrent;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S1-8: host'un relay'e kayıt hataları arayüze ve loga ulaşmalı.</summary>
public sealed class HostAgentErrorTests
{
    private sealed class Rig : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private Task? _run;

        public Rig(RelayEndpoint endpoint)
        {
            Platform = new FakePlatform(FakeConsent.Reject());
            Agent = new HostAgent(endpoint, Identity, Platform, new MemoryAuditLog()) { Timings = TestTimings.Fast };
            Agent.ConnectionError += e => Errors.Enqueue(e);
            Agent.IdAssigned += id => Ids.Enqueue(id);
        }

        public SoftwareDeviceIdentity Identity { get; } = SoftwareDeviceIdentity.CreateEphemeral();
        public FakePlatform Platform { get; }
        public HostAgent Agent { get; }
        public ConcurrentQueue<RelayError> Errors { get; } = new();
        public ConcurrentQueue<string> Ids { get; } = new();

        public Rig Start()
        {
            _run = Agent.RunAsync(_cts.Token);
            return this;
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            if (_run is not null)
                await _run.WaitAsync(TimeSpan.FromSeconds(10));
            await Agent.DisposeAsync();
            Identity.Dispose();
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task Wrong_pin_raises_connection_error_once_and_sets_last_error()
    {
        await using var relay = new FakeRelay();
        await using var rig = new Rig(relay.WrongPinEndpoint).Start();

        await Wait.UntilAsync(() => !rig.Errors.IsEmpty, "ConnectionError");
        Assert.True(rig.Errors.TryPeek(out var first));
        Assert.Equal(RelayErrorCodes.Pin, first.Code);
        Assert.Equal(RelayErrorCodes.Pin, rig.Agent.LastError?.Code);
        Assert.Equal(HostAgentStatus.Connecting, rig.Agent.Status);
        Assert.Null(rig.Agent.Id);

        // Ajan geri çekilerek yeniden dener (LastError.At ilerler) ama olay seyreltilir: aynı kod → tek olay.
        var at = new HashSet<DateTimeOffset>();
        await Wait.UntilAsync(() => { if (rig.Agent.LastError is { } e) at.Add(e.At); return at.Count >= 3; }, "retries");
        Assert.Single(rig.Errors);
        Assert.Equal(0, relay.Registrations);
    }

    [Fact]
    public async Task Closed_port_is_unreachable_then_clears_when_relay_comes_up()
    {
        int port = FakeRelay.FreePort();
        await using var relay = new FakeRelay(port, start: false);
        await using var rig = new Rig(relay.Endpoint).Start();

        await Wait.UntilAsync(() => !rig.Errors.IsEmpty, "ConnectionError");
        Assert.True(rig.Errors.TryPeek(out var e));
        Assert.Equal(RelayErrorCodes.Unreachable, e.Code); // "timeout" değil
        Assert.Equal(RelayErrorCodes.Unreachable, rig.Agent.LastError?.Code);
        Assert.Equal(HostAgentStatus.Connecting, rig.Agent.Status);

        relay.Start();
        await Wait.UntilAsync(() => !rig.Ids.IsEmpty, "IdAssigned");
        Assert.Null(rig.Agent.LastError);
        await Wait.UntilAsync(() => rig.Agent.Status == HostAgentStatus.Online, "online");
        Assert.Single(rig.Errors);
    }

    [Fact]
    public async Task Viewer_to_closed_port_is_unreachable_not_timeout()
    {
        int port = FakeRelay.FreePort();
        using var id = SoftwareDeviceIdentity.CreateEphemeral();
        var ex = await Assert.ThrowsAsync<RelayException>(() => ViewerConnector.ConnectAsync(
            new RelayEndpoint("127.0.0.1", port, new string('a', 64)), id, "123456789", "x",
            new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None));
        Assert.Equal(RelayErrorCodes.Unreachable, ex.Code);
    }

    [Fact]
    public async Task Core_warnings_reach_public_diagnostics_hook()
    {
        var lines = new ConcurrentQueue<string>();
        void OnWarning(string l) => lines.Enqueue(l);
        CoreDiagnostics.Warning += OnWarning;
        try
        {
            await using var relay = new FakeRelay();
            await using var rig = new Rig(relay.WrongPinEndpoint).Start();
            await Wait.UntilAsync(() => lines.Any(l => l.Contains("relay register failed: pin", StringComparison.Ordinal)), "warning");
        }
        finally
        {
            CoreDiagnostics.Warning -= OnWarning;
        }
    }
}
