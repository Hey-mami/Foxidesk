// GEÇİCİ GÖVDELER: imzalar docs/core-api.md ile birebir aynıdır. Core ajanı gövdeleri dolduracak
// (dosyayı bölebilir/taşıyabilir), genel imzaları değiştirmeyecek.
#pragma warning disable CS0067, CA1822, IDE0060
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Net;

public sealed class HostAgent : IAsyncDisposable
{
    public HostAgent(RelayEndpoint relay, IDeviceIdentity identity, IHostPlatform platform, IAuditLog audit)
        => throw new NotImplementedException();
    public string? Id => throw new NotImplementedException();
    public HostAgentStatus Status => throw new NotImplementedException();
    public event Action<string>? IdAssigned;
    public event Action<HostAgentStatus>? StatusChanged;
    public event Action<SessionInfo>? SessionStarted;
    public event Action<SessionInfo, string>? SessionEnded;
    public Task RunAsync(CancellationToken ct) => throw new NotImplementedException();
    public void DisconnectActiveSession() => throw new NotImplementedException();
    public ValueTask DisposeAsync() => throw new NotImplementedException();
}

public static class ViewerConnector
{
    public static Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, CancellationToken ct) => throw new NotImplementedException();
}

public sealed record TileUpdate(uint FrameNo, int ScreenWidth, int ScreenHeight,
                                IReadOnlyList<(PixelRect Rect, byte[] Jpeg)> Tiles);

public sealed class ViewerSession : IAsyncDisposable
{
    private ViewerSession() { }
    public string TargetId => throw new NotImplementedException();
    public string SecurityCode => throw new NotImplementedException();
    public string PeerFingerprintHex => throw new NotImplementedException();
    public string PeerName => throw new NotImplementedException();
    public Permissions? Permissions => throw new NotImplementedException();
    public event Action<ConsentResult>? ConsentReceived;
    public event Action<IReadOnlyList<MonitorInfo>, int>? ScreenInfoReceived;
    public event Action<TileUpdate>? TilesReceived;
    public event Action<CursorState>? CursorReceived;
    public event Action<string>? ClipboardReceived;
    public event Action<string>? Closed;
    public Task RunAsync(CancellationToken ct) => throw new NotImplementedException();
    public ValueTask SendKeyAsync(ushort scanCode, bool up, bool extended) => throw new NotImplementedException();
    public ValueTask SendTextAsync(string text) => throw new NotImplementedException();
    public ValueTask SendMouseAsync(MouseInput input) => throw new NotImplementedException();
    public ValueTask ReleaseAllAsync() => throw new NotImplementedException();
    public ValueTask SelectMonitorAsync(int index) => throw new NotImplementedException();
    public ValueTask RequestRefreshAsync() => throw new NotImplementedException();
    public ValueTask SendClipboardAsync(string text) => throw new NotImplementedException();
    public ValueTask DisposeAsync() => throw new NotImplementedException();
}

public sealed class FileKnownHosts : IKnownHosts
{
    public FileKnownHosts(string path) => throw new NotImplementedException();
    public KnownHostResult Check(string targetId, byte[] spkiSha256, out byte[]? expected) => throw new NotImplementedException();
    public void Trust(string targetId, byte[] spkiSha256) => throw new NotImplementedException();
}

public sealed class JsonLinesAuditLog : IAuditLog
{
    public JsonLinesAuditLog(string path) => throw new NotImplementedException();
    public void Write(AuditEvent e) => throw new NotImplementedException();
}
