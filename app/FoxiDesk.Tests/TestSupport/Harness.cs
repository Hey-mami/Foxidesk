using System.Collections.Concurrent;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Tests.TestSupport;

internal static class TestTimings
{
    public static readonly Timings Fast = new()
    {
        RelayHandshakeTimeout = TimeSpan.FromSeconds(5),
        ViewerPairTimeout = TimeSpan.FromSeconds(8),
        RelayPingInterval = TimeSpan.FromMilliseconds(300),
        RelaySilenceTimeout = TimeSpan.FromSeconds(5),
        ReconnectBase = TimeSpan.FromMilliseconds(50),
        ReconnectMax = TimeSpan.FromMilliseconds(200),
        HelloTimeout = TimeSpan.FromSeconds(5),
        TlsHandshakeTimeout = TimeSpan.FromSeconds(5),
        ConsentTimeout = TimeSpan.FromSeconds(2),
        PingInterval = TimeSpan.FromMilliseconds(200),
        SilenceTimeout = TimeSpan.FromSeconds(3),
        WriteTimeout = TimeSpan.FromSeconds(5),
        LingerTimeout = TimeSpan.FromMilliseconds(500),
        CaptureTimeout = TimeSpan.FromMilliseconds(20),
    };
}

internal static class Wait
{
    public static Task UntilAsync(Func<bool> condition, string what, int timeoutMs = 10_000) =>
        UntilAsync(condition, what, null, timeoutMs);

    /// <param name="details">Zaman aşımında iletiye eklenecek durum (tanı).</param>
    public static async Task UntilAsync(Func<bool> condition, string what, Func<string>? details, int timeoutMs = 10_000)
    {
        StallWatch.EnsureStarted();
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException("Beklenen durum oluşmadı: " + what +
                                           (details is null ? "" : " — " + details()) + " " + StallWatch.Report());
            await Task.Delay(10);
        }
    }

    public static Task<T> ForEventAsync<T>(Action<Action<T>> subscribe, int timeoutMs = 10_000)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        subscribe(v => tcs.TrySetResult(v));
        return tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
    }
}

/// <summary>Sahte relay + host ajanı + sahte platform.</summary>
internal sealed class Harness : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private Task? _run;

    /// <param name="wrapPlatform">S4-2: host'a sahte platform yerine verilecek platform (ör. servis vekili).</param>
    public Harness(IConsentPrompt consent, Timings? hostTimings = null, IUnattendedAccess? unattended = null,
        ISecureAttention? sas = null, Func<FakePlatform, IHostPlatform>? wrapPlatform = null, bool collab = false,
        FoxiDesk.Core.Service.DomainUnattendedAccess? domainAuth = null)
    {
        StallWatch.EnsureStarted();
        Platform = new FakePlatform(consent);
        Agent = new HostAgent(Relay.Endpoint, HostIdentity, wrapPlatform?.Invoke(Platform) ?? Platform, Audit)
        {
            Timings = hostTimings ?? TestTimings.Fast,
            Unattended = unattended,
            DomainAuth = domainAuth, // S6-3
            Sas = sas,
            ChatEnabled = collab,          // S5-1
            AnnotationSupported = collab,
        };
        Agent.SessionCreated = s => Sessions.Enqueue(s);
        Agent.SessionStarted += s => Started.Enqueue(s);
        Agent.SessionEnded += (s, r) => Ended.Enqueue((s, r));
        Agent.StatusChanged += st => Statuses.Enqueue(st);
    }

    public FakeRelay Relay { get; } = new();
    public SoftwareDeviceIdentity HostIdentity { get; } = SoftwareDeviceIdentity.CreateEphemeral();
    public SoftwareDeviceIdentity ViewerIdentity { get; } = SoftwareDeviceIdentity.CreateEphemeral();
    public FakePlatform Platform { get; }
    public MemoryAuditLog Audit { get; } = new();
    public MemoryKnownHosts KnownHosts { get; } = new();
    public HostAgent Agent { get; }
    public ConcurrentQueue<HostSession> Sessions { get; } = new();
    public ConcurrentQueue<SessionInfo> Started { get; } = new();
    public ConcurrentQueue<(SessionInfo Info, string Reason)> Ended { get; } = new();
    public ConcurrentQueue<HostAgentStatus> Statuses { get; } = new();
    public string HostId => FakeRelay.IdFor(HostIdentity.SubjectPublicKeyInfo);

    /// <param name="hostTimings">Host ajanının zamanlamaları (varsayılan <see cref="TestTimings.Fast"/>).</param>
    public static Task<Harness> StartAsync(IConsentPrompt consent, Timings? hostTimings = null) =>
        StartAsync(new Harness(consent, hostTimings));

    public static async Task<Harness> StartAsync(Harness h)
    {
        var id = Wait.ForEventAsync<string>(a => h.Agent.IdAssigned += a);
        h._run = h.Agent.RunAsync(h._cts.Token);
        await id;
        return h;
    }

    public Task<ViewerSession> ConnectAsync(string name = "Ali", IKnownHosts? knownHosts = null, RelayEndpoint? endpoint = null) =>
        ViewerConnector.ConnectAsync(endpoint ?? Relay.Endpoint, ViewerIdentity, HostId, name,
            knownHosts ?? KnownHosts, TestTimings.Fast, CancellationToken.None);

    /// <summary>Faz 7: kodek seçenekleriyle bağlanır.</summary>
    public Task<ViewerSession> ConnectAsync(ViewerOptions options, string name = "Ali") =>
        ViewerConnector.ConnectAsync(Relay.Endpoint, ViewerIdentity, HostId, name,
            KnownHosts, options, TestTimings.Fast, CancellationToken.None);

    /// <summary>S4-2: katılımsız erişim şifresiyle bağlanır.</summary>
    public Task<ViewerSession> ConnectUnattendedAsync(string password, string name = "Ali") =>
        ViewerConnector.ConnectAsync(Relay.Endpoint, ViewerIdentity, HostId, name, KnownHosts, ViewerOptions.Default with { UnattendedPassword = password },
            TestTimings.Fast, CancellationToken.None);

    /// <summary>S6-3: Windows (domain) hesabıyla katılımsız bağlanır.</summary>
    public Task<ViewerSession> ConnectDomainAsync(IDomainAuthClient client, string name = "Ali") =>
        ViewerConnector.ConnectAsync(Relay.Endpoint, ViewerIdentity, HostId, name, KnownHosts, ViewerOptions.Default with { DomainAuth = client },
            TestTimings.Fast, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        if (_run is not null)
        {
            try { await _run.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }
        }
        await Agent.DisposeAsync();
        await Relay.DisposeAsync();
        HostIdentity.Dispose();
        ViewerIdentity.Dispose();
        _cts.Dispose();
    }
}

/// <summary>Viewer olaylarını kaydeden yardımcı.</summary>
internal sealed class ViewerRecorder
{
    public ViewerRecorder(ViewerSession s)
    {
        Session = s;
        s.ConsentReceived += c => Consent.TrySetResult(c);
        s.Closed += r => Closed.TrySetResult(r);
        s.ScreenInfoReceived += (m, a) => ScreenInfos.Enqueue((m, a));
        s.TilesReceived += t => { Tiles.Enqueue(t); OnTiles?.Invoke(t); };
        s.CursorReceived += c => Cursors.Enqueue(c);
        s.ClipboardReceived += c => Clipboard.Enqueue(c);
    }

    public ViewerSession Session { get; }
    public TaskCompletionSource<ConsentResult> Consent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string> Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<(IReadOnlyList<MonitorInfo> Monitors, int Active)> ScreenInfos { get; } = new();
    public ConcurrentQueue<TileUpdate> Tiles { get; } = new();
    public ConcurrentQueue<CursorState> Cursors { get; } = new();
    public ConcurrentQueue<string> Clipboard { get; } = new();
    public Action<TileUpdate>? OnTiles { get; set; }
    public Task? Run { get; private set; }

    public ViewerRecorder Start()
    {
        Run = Session.RunAsync(CancellationToken.None);
        return this;
    }
}
