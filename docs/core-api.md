# FoxiDesk.Core genel API

`FoxiDesk.App` (arayüz) yalnızca bu API'yi kullanır. Sözleşme dosyaları:
- `app/FoxiDesk.Core/Platform/PlatformContracts.cs` — Windows katmanının uyguladığı arayüzler
- `app/FoxiDesk.Core/Identity/IDeviceIdentity.cs`
- `app/FoxiDesk.Core/Net/PublicApi.cs`

Core ajanının eklemesi gereken sınıflar (imzalar sabit):

```csharp
namespace FoxiDesk.Core.Net;

// Host tarafı: relay'e kayıt olur, gelen bağlantıları kabul eder, oturumu yürütür.
public sealed class HostAgent : IAsyncDisposable
{
    public HostAgent(RelayEndpoint relay, IDeviceIdentity identity, IHostPlatform platform, IAuditLog audit);
    public string? Id { get; }                         // kayıttan sonra dolar
    public HostAgentStatus Status { get; }
    public event Action<string>? IdAssigned;
    public event Action<HostAgentStatus>? StatusChanged;
    public event Action<SessionInfo>? SessionStarted;
    public event Action<SessionInfo, string>? SessionEnded;   // ikinci parametre: neden
    public Task RunAsync(CancellationToken ct);       // yeniden bağlanma döngüsü (1,2,4..30 sn)
    public void DisconnectActiveSession();
    public ValueTask DisposeAsync();
}

// Viewer tarafı
public static class ViewerConnector
{
    // HostKeyChangedException, RelayException fırlatabilir.
    public static Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, CancellationToken ct);
}

public sealed record TileUpdate(uint FrameNo, int ScreenWidth, int ScreenHeight,
                                IReadOnlyList<(PixelRect Rect, byte[] Jpeg)> Tiles);

public sealed class ViewerSession : IAsyncDisposable
{
    public string TargetId { get; }
    public string SecurityCode { get; }          // "482 913"
    public string PeerFingerprintHex { get; }
    public string PeerName { get; }               // HELLO'dan
    public Permissions? Permissions { get; }      // CONSENT gelince
    public event Action<ConsentResult>? ConsentReceived;
    public event Action<IReadOnlyList<MonitorInfo>, int>? ScreenInfoReceived;
    public event Action<TileUpdate>? TilesReceived;   // ACK'i session kendisi gönderir (olay işleyicisi döndükten sonra)
    public event Action<CursorState>? CursorReceived;
    public event Action<string>? ClipboardReceived;
    public event Action<string>? Closed;              // neden
    public Task RunAsync(CancellationToken ct);       // okuma döngüsü; bağlantı kapanınca biter
    public ValueTask SendKeyAsync(ushort scanCode, bool up, bool extended);
    public ValueTask SendTextAsync(string text);
    public ValueTask SendMouseAsync(MouseInput input);
    public ValueTask ReleaseAllAsync();
    public ValueTask SelectMonitorAsync(int index);
    public ValueTask RequestRefreshAsync();
    public ValueTask SendClipboardAsync(string text);
    public ValueTask DisposeAsync();                  // CLOSE gönderir ve kapatır
}

// Kalıcı dosya tabanlı uygulamalar
public sealed class FileKnownHosts : IKnownHosts { public FileKnownHosts(string path); }
public sealed class JsonLinesAuditLog : IAuditLog { public JsonLinesAuditLog(string path); }
```

```csharp
namespace FoxiDesk.Core.Identity;
// Yazılım anahtarlı kimlik (testler ve Windows dışı). Windows'ta CngDeviceIdentity kullanılır.
public sealed class SoftwareDeviceIdentity : IDeviceIdentity, IDisposable
{
    public static SoftwareDeviceIdentity CreateEphemeral();
    public static SoftwareDeviceIdentity LoadOrCreate(string pfxPath);
}
public static class SecurityCode { public static string Compute(byte[] spkiA, byte[] spkiB); }
public static class Hex { public static string Lower(ReadOnlySpan<byte> b); }
```

```csharp
namespace FoxiDesk.Core.Screen;
// Saf mantık: değişen 64x64 karoları bulur. Windows yakalayıcıdan bağımsız, Linux'ta test edilir.
public sealed class TileDiffer
{
    public TileDiffer(int tileSize = 64);
    // prev null ise veya boyut değiştiyse tüm ekranı döner. Dönen dikdörtgenler birleştirilmiştir
    // (yatayda bitişik değişen karolar tek dikdörtgen).
    public IReadOnlyList<PixelRect> FindChanged(CapturedFrame frame);
}
```
