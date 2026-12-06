# FoxiDesk.Core genel API

`FoxiDesk.Desktop` (arayüz) yalnızca bu API'yi kullanır. Sözleşme dosyaları:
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
    // S1-8: son başarısız relay kayıt denemesi; başarılı kayıtta null. Ajan arka planda denemeyi sürdürür.
    public RelayError? LastError { get; }
    // Kayıt denemesi başarısız oldu. Seyreltilir: kod değişince veya aynı kod ≥60 sn sonra tekrar edince;
    // başarılı kayıttan sonraki ilk hata her zaman. Kayıtlı bağlantının kopması tetiklemez (StatusChanged → Reconnecting).
    public event Action<RelayError>? ConnectionError;
    public Task RunAsync(CancellationToken ct);       // yeniden bağlanma döngüsü (1,2,4..30 sn)
    public void DisconnectActiveSession();            // S5-4: TÜM oturumları keser ("Hepsini kes")
    public ValueTask DisposeAsync();
    // S5-4: çoklu bağlantı. Her viewer kendi onayı/izinleriyle ayrı oturumdur; SessionStarted/Ended her oturum için ayrı tetiklenir.
    public const int DefaultMaxSessions = 2;
    public const int MaxSessionsLimit = 4;
    public int MaxSessions { get; set; }               // 1..4 (kırpılır); onay bekleyenler de sayılır; çalışırken değiştirilebilir
    public IReadOnlyList<SessionInfo> ActiveSessions { get; }
    public bool DisconnectSession(string sessionId);   // yalnızca o oturum; bulunamazsa false
}

// S5-4 eklemeleri (PublicApi.cs)
public sealed record SessionInfo(string SessionId, ...)   // mevcut alanlar değişmedi
{
    public string PeerId { get; }   // viewer'ın doğrulanmış TLS anahtarından (SPKI) türetilen ID; ad gibi taklit edilemez. Hatalıysa "".
}
public sealed record AuditEvent(...) { public string? SessionId { get; init; } }   // JSON satırında "session"

// İç (internal, InternalsVisibleTo testler): S5-1/2/3 oturum başı özellikleri buraya bağlar.
//   HostAgent.Sessions : IReadOnlyList<HostSession>  — onaylanmış + bekleyen oturumlar
//   HostAgent.FindSession(string sessionId) : HostSession?
//   HostSession.SessionId, HostSession.Info (onaydan sonra)
//   ScreenFeeds: monitör başına tek yakalama iş parçacığı; oturumlar abone olur (değişen karolar her aboneye dağıtılır).

// Viewer tarafı
public static class ViewerConnector
{
    // HostKeyChangedException, RelayException fırlatabilir.
    public static Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, CancellationToken ct);
    // Faz 7: kodek listesiyle (ör. new ViewerOptions { Codecs = ["h264","jpeg-tiles"] }); ConnectLanAsync için de aynı aşırı yükleme.
    public static Task<ViewerSession> ConnectAsync(..., IKnownHosts knownHosts, ViewerOptions options, CancellationToken ct);
}

// Faz 7 (S4-1)
public sealed record ViewerOptions { public IReadOnlyList<string> Codecs { get; init; } = ["jpeg-tiles"]; }
public sealed record VideoStreamConfig(string Codec, int Width, int Height, string Profile, int BitrateBps, bool Hardware);
public sealed record VideoFrameUpdate(uint FrameNo, bool Keyframe, byte[] Data);   // Data: Annex-B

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
    // Faz 7: video. VideoFrameReceived işleyicisi okuma iş parçacığında çözer; ACK işleyici dönünce gider.
    public IReadOnlyList<string> LocalCodecs { get; }  // HELLO'da ilan edilen
    public IReadOnlyList<string> PeerCodecs { get; }   // host'un ilan ettiği
    public VideoStreamConfig? VideoConfig { get; }
    public string Codec { get; }                       // "h264" | "jpeg-tiles"
    public TimeSpan? RoundTripTime { get; }            // PING/PONG, yumuşatılmış
    public event Action<TimeSpan>? RoundTripMeasured;
    public event Action<VideoStreamConfig>? VideoConfigReceived;
    public event Action<VideoFrameUpdate>? VideoFrameReceived;
    public ValueTask RequestKeyframeAsync();           // KEYFRAME_REQ (video yoksa etkisiz)
    public Task RunAsync(CancellationToken ct);       // okuma döngüsü; bağlantı kapanınca biter
    public ValueTask SendKeyAsync(ushort scanCode, bool up, bool extended);
    public ValueTask SendTextAsync(string text);
    public ValueTask SendMouseAsync(MouseInput input);
    public ValueTask ReleaseAllAsync();
    public ValueTask SelectMonitorAsync(int index);
    public ValueTask RequestRefreshAsync();
    public ValueTask SendClipboardAsync(string text);
    // S3-2: dosya gönderimi (docs/protocol.md §4.2). İstisna fırlatmaz; sonuç Ok veya FileTransferReasons kodu.
    // İzin yoksa / meşgulse / ad güvensizse / >4 GiB ise / okunamazsa ağa hiçbir şey gitmez. ct iptali = FILE_CANCEL.
    public Task<FileTransferResult> SendFileAsync(string path, IProgress<FileTransferProgress>? progress, CancellationToken ct);
    public void CancelFile();                          // süren gönderimi iptal et
    public bool IsSendingFile { get; }
    public event Action<FileTransferResult>? FileTransferFinished; // gönderimi başlatan iş parçacığından
    public ValueTask DisposeAsync();                  // CLOSE gönderir ve kapatır
}

// S3-2
public sealed record FileTransferProgress(string Name, long Sent, long Acknowledged, long Total);
public sealed record FileTransferResult(string Name, long Size, bool Ok, string? Reason);
public static class FileTransferReasons
{   // host'un FILE_RESULT nedenleri + viewer'ın yerel kodu connection_lost
    Rejected="rejected", HashMismatch="hash_mismatch", TooLarge="too_large", Io="io", Cancelled="cancelled",
    NoPermission="no_permission", BadName="bad_name", Busy="busy", ConnectionLost="connection_lost"
}

// S1-8: host kayıt hatası. Message Core'un sabit teknik metnidir (içerik yok); kullanıcıya Code'a göre metin gösterilir.
public sealed record RelayError(string Code, string Message, DateTimeOffset At);

// RelayException.Code değerleri: relay'in gönderdikleri (docs/protocol.md: offline, rate_limited, timeout, busy,
// bad_request, version) ve Core'un kendi kodları:
public static class RelayErrorCodes
{
    public const string Pin = "pin";                 // relay sertifikası pinle eşleşmiyor
    public const string Unreachable = "unreachable"; // TCP kurulamadı: reddedildi, ağ/sunucu erişilemez, DNS, ya da zaman aşımı TCP kurulmadan doldu
    public const string Timeout = "timeout";         // TCP kuruldu ama relay (veya viewer için host) zamanında yanıt vermedi
    public const string Io = "io";                   // bağlantı koptu, relay TLS'i kurulamadı veya beklenmeyen yanıt
    public const string Error = "error";             // yalnızca RelayError'da: beklenmeyen (RelayException olmayan) hata
}

// S3-2 platform sözleşmesi (PlatformContracts.cs):
//   Permissions(bool View, bool Control, bool Clipboard, bool FileTransfer = false)  — CONSENT perms.file
//   IHostPlatform.Files : IFileReceiver?   (null = dosya kabul edilmez → "rejected")
//   IFileReceiver.Begin(safeName, size, sha256Hex) : IFileSink   (ad Core'da doğrulanmış)
//   IFileSink { Stream Data; string Commit(); void Abort(); }    (Data.Length > 0 = devam ofseti)
// Denetim logu olayları: "file_received" (Detail "size=N;name=AD"), "file_rejected" (Detail "reason=KOD;size=N;name=AD"
// — güvenli olmayan ad yazılmaz, yerine "#" + SHA-256 ilk 16 hex). Dosya içeriği asla.

// Faz 7 platform sözleşmesi (Platform/VideoContracts.cs):
//   VideoCodecs.H264 = "h264", VideoCodecs.JpegTiles = "jpeg-tiles"
//   IHostPlatform.Video : IVideoEncoderFactory?   (varsayılan arayüz üyesi → null = yalnızca JPEG)
//   IVideoEncoderFactory { Codecs; IVideoEncoder Create(codec, VideoEncoderSettings) }   — VideoCodecException
//   IVideoEncoder { Codec, IsHardware, Profile, Width, Height, BitrateBps; SetBitrate(int); EncodedVideo? Encode(bgra, stride, forceKeyframe);
//                   S7 P7: void Stage(bgra, stride, IReadOnlyList<PixelRect>? dirty) [ekran kilidi altında]; EncodedVideo? EncodeStaged(forceKeyframe) [kilit dışında] }
//   VideoEncoderSettings(Width, Height, BitrateBps, Fps, GopSeconds = 600)   — S7 P4: GOP ≈ sonsuz
//   IVideoDecoderFactory { Codecs; IVideoDecoder Create(codec, width, height) }
//   IVideoDecoder { IsHardware; DecodedVideo? Decode(annexB, keyframe) }   — hata: VideoCodecException
//   Nv12Converter (Core.Screen): BGRA <-> NV12, BT.709 sınırlı aralık (iki uç aynı sınıfı kullanır); S7: FromBgraRegion (artımlı)
//   Nv12Frame (Core.Screen, S7 P7): kalıcı NV12 tamponu, Stage(bgra, stride, dirty) — tam dönüşümle bayt bayt aynı
// Windows uygulamaları: FoxiDesk.Windows.Encode.MfVideoEncoderFactory, FoxiDesk.Windows.Decode.MfVideoDecoderFactory
// (FOXIDESK_VIDEO=jpeg → H.264 kapalı, =software → yalnızca yazılım kodlayıcı).

// Kalıcı dosya tabanlı uygulamalar
public sealed class FileKnownHosts : IKnownHosts, IDomainSpnPins { public FileKnownHosts(string path); }
// Hata avı 2: domain SPN TOFU sabitlemesi (anahtar IKnownHosts ile aynı: ID veya "lan:<ID>"; dosyada "spns" alanı).
public interface IDomainSpnPins { string? GetDomainSpn(string targetKey); void PinDomainSpn(string targetKey, string spn); }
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

```csharp
namespace FoxiDesk.Core.Diagnostics;
// S1-8: Core'un iç uyarılarının (CoreLog) herkese açık kancası; uygulama bunları app.log'a yazar.
// Yalnızca meta veri: olay adı, hata kodu, istisna türü + mesajı. Ekran, tuş, pano içeriği, anahtar veya ad asla.
// Herhangi bir arka plan iş parçacığından tetiklenir; işleyici hızlı olmalı (istisnası yutulur).
public static class CoreDiagnostics { public static event Action<string>? Warning; }
```

```csharp
namespace FoxiDesk.Core.Update;
// S3-3: imzalı güncelleme manifest'i (biçim ve yayın süreci: docs/release.md). Yalnızca bildirir; kurulum yok.
public sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>   // SemVer 2.0; TryParse/Parse, <, >, ==
public static class UpdateKeys { public static IReadOnlyList<string> Trusted { get; } }   // SPKI base64 listesi
public static class UpdateChannels { public const string Stable = "stable", Beta = "beta"; }
public interface IUpdateStateStore { string? GetHighestSeen(string channel); void SetHighestSeen(string channel, string version); }
public sealed class FileUpdateStateStore : IUpdateStateStore { public FileUpdateStateStore(string path); }
public sealed class UpdateCheckerOptions { required Uri BaseUri; string Channel; required SemVer CurrentVersion; string ProductName; }
public sealed class UpdateChecker
{
    public UpdateChecker(HttpClient http, UpdateCheckerOptions options, IUpdateStateStore state); // http adres → UpdateException(insecure)
    public static string KeyId(ReadOnlySpan<byte> spki);
    // {BaseUri}/{Channel}/manifest.json + .sig; UpdateException(Code: UpdateErrorCodes.*) fırlatır.
    public Task<UpdateCheckResult> CheckAsync(CancellationToken ct);
    // Boyut manifest'tekiyle sınırlı; SHA-256 tutmazsa dosya silinir (sonraki fazda kurulum için).
    public Task DownloadAsync(UpdateFile file, string destPath, CancellationToken ct);
}
public enum UpdateCheckStatus { UpToDate, UpdateAvailable, ReplayIgnored }
public sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateManifest Manifest, bool Mandatory);
public sealed record UpdateManifest(string Product, string Channel, SemVer Version, SemVer? MinVersion,
    DateTimeOffset Released, string Notes, IReadOnlyList<UpdateFile> Files);
public sealed record UpdateFile(string Name, Uri Url, long Size, string Sha256);
public sealed class UpdateException : Exception { public string Code { get; } }
```

```csharp
namespace FoxiDesk.Core.Identity;
// Yerel ağ modu ID'si (docs/protocol.md §5.1): BE_u64(SHA-256(SPKI)[0..8]) % 9e8 + 1e8.
public static class LanId
{
    public static string FromSpkiSha256(ReadOnlySpan<byte> spkiSha256);   // 32 bayt
    public static string For(IDeviceIdentity identity);
    public static bool IsValid(string? id);                                // 9 hane, ilk hane 1–9
}
```

```csharp
namespace FoxiDesk.Core.Net;
// Yerel ağ modu (sunucusuz, docs/protocol.md §5). Relay API'si değişmedi.
public sealed record LanHostOptions(int Port = 45000, int PortAttempts = 10, IPAddress? BindAddress = null);
public sealed partial class HostAgent
{
    // LAN modu: TCP dinler (45000–45009), Id = LanId.For(identity), IdAssigned RunAsync başında hemen tetiklenir,
    // dinlemeye başlayınca Status = Online. Port alınamazsa ConnectionError(Code = LanErrorCodes.PortInUse), geri çekilip yeniden dener.
    // Oturum yolu (MaxSessions, busy, onay, SessionStarted/Ended) relay moduyla aynı.
    public HostAgent(LanHostOptions lan, IDeviceIdentity identity, IHostPlatform platform, IAuditLog audit);
    public int? LanPort { get; }      // dinlenen port (dinlemiyorsa null)
    public bool IsLanMode { get; }
}
public static class ViewerConnector
{
    // Doğrudan TCP + iç TLS + HELLO. expectedId verildiyse host sertifikasından türetilen ID ona eşit olmalı.
    // Dönen oturumun TargetId'si türetilen ID; TOFU anahtarı "lan:<id>".
    // LanIdMismatchException | HostKeyChangedException | RelayException("unreachable","timeout","io","tls","protocol","bad_request")
    public static Task<ViewerSession> ConnectLanAsync(IPEndPoint endpoint, string? expectedId, IDeviceIdentity identity,
        string localName, IKnownHosts knownHosts, CancellationToken ct);
}
public sealed class LanIdMismatchException : Exception { public string ExpectedId { get; } public string ActualId { get; } }
public static class LanErrorCodes { PortInUse = "lan_port_in_use", Listen = "lan_listen",
    DiscoveryPortInUse = "lan_discovery_port_in_use", DiscoveryBlocked = "lan_discovery_blocked"; }
public sealed record LanDevice(string Id, IPEndPoint Endpoint, DateTimeOffset LastSeen);
// UDP 45100 keşfi: hem duyurur (SetAnnounce(port)) hem dinler. Olaylar arka plan iş parçacığından.
public sealed class LanDiscovery : IAsyncDisposable
{
    public const int DefaultPort = 45100;
    public LanDiscovery(string ownId);
    public event Action<IReadOnlyList<LanDevice>>? DevicesChanged;   // ekleme/silme/adres değişimi
    public event Action<string>? Error;                              // LanErrorCodes.Discovery*
    public IReadOnlyList<LanDevice> Devices { get; }
    public bool ReceivesBroadcast { get; }
    public void Start();
    public void SetAnnounce(int? tcpPort);   // null = duyurma
    public void Refresh();                    // sorgu yayınla
}
```

## Sohbet ve ekranda çizim (S5-1, protokol §4.4)

Durum **oturum başınadır** (çoklu viewer'a hazır): host tarafında her çağrı `SessionInfo.SessionId` ile bir oturuma gider.
Core sohbet içeriğini saklamaz, loglamaz, denetim kaydına yazmaz. Olaylar arka plan iş parçacığından gelir.

```csharp
public sealed record ChatMessage(string Text, DateTimeOffset At)   // Text temizlenmiş düz metin
{
    public string? Sender { get; init; }   // host'ta: oturumun PeerName'i; viewer'da: host'un isteğe bağlı gönderdiği ad. Kimlik kanıtı değil
}
public enum ChatSendStatus { Sent, Empty, TooLong, RateLimited, Unavailable }
public static class ChatText
{
    public const int MaxChars = 4000;
    public static string Sanitize(string? text);                       // bkz. protokol §4.4 "Düz metin"
    public static ChatSendStatus Check(string? text, out string clean); // Sent | Empty | TooLong
    public static string? SenderName(string? name);                    // tek satır, ≤64 karakter; boşsa null
}
public enum AnnotationTool : byte { Pen, Arrow, Rectangle, Ellipse, Laser }
public enum AnnotationOp : byte { Begin = 1, Points, End, Clear, Undo }
public readonly record struct AnnotationPoint(ushort X, ushort Y);    // 0..65535 normalize (yakalanan monitör)
public static class AnnotationLimits { MaxColor = 7; MinWidth = 1; MaxWidth = 12; MaxWireWidth = 32; MaxPointsPerMessage = 128;
    MaxPointsPerStroke = 4096; MaxStrokes = 200; LaserFadeMs = 1500; LaserTrailPoints = 32;
    MaxOverlayOpacity = 0.5; }   // S6-0: gönderim ≤12, alımda 13..32 → 12'ye kırpılır; tüm çizimler tek grup saydamlığı ≤0,5
public sealed record AnnotationCommand   // Op, StrokeId, Tool, Color, Width, Points
{
    public static AnnotationCommand Begin(uint strokeId, AnnotationTool tool, byte color, byte width, AnnotationPoint start);
    public static AnnotationCommand AddPoints(uint strokeId, IReadOnlyList<AnnotationPoint> points);
    public static AnnotationCommand End(uint strokeId);
    public static readonly AnnotationCommand Clear, Undo;
}
public sealed record AnnotationEvent(AnnotationCommand Command, MonitorInfo? Monitor);  // Monitor: o an yakalanan
// Çizim tahtası (host kaplaması, UI iş parçacığı): komutları uygular, sınırları uygular, lazer solmasını hesaplar.
public sealed class AnnotationBoard
{
    public IReadOnlyList<AnnotationStroke> Strokes { get; }   // AnnotationStroke: Id, Tool, Color, Width, Ended, LastActivityMs, Points
    public bool IsEmpty { get; }
    public bool HasLaser { get; }
    public bool Apply(AnnotationCommand c, long nowMs);       // görünüm değiştiyse true
    public bool Clear();
    public bool RemoveExpired(long nowMs);                    // sönmüş lazer izlerini siler
    public static double Opacity(AnnotationStroke s, long nowMs);
    public static bool IsShape(AnnotationTool tool);
}

public sealed partial class HostAgent
{
    public bool ChatEnabled { get; init; }            // HELLO caps.chat (varsayılan false; servis modu açmaz)
    public bool AnnotationSupported { get; init; }    // HELLO caps.annotate (kaplama gösterebilen host)
    public event Action<SessionInfo, ChatMessage>? ChatReceived;
    public event Action<SessionInfo, AnnotationEvent>? AnnotationReceived;   // yalnızca onaylı oturum + izin varken
    public ValueTask<ChatSendStatus> SendChatAsync(string text, string? senderName = null);            // süren oturum(lar)
    public ValueTask<ChatSendStatus> SendChatAsync(string sessionId, string text, string? senderName); // tek oturum
    public bool SetAnnotationAllowed(string sessionId, bool allowed);   // oturum başına; değişince ANNOTATE_STATE. Oturum yoksa false
    public bool IsAnnotationAllowed(string sessionId);                  // her oturum izinli başlar
    public bool IsChatAvailable(string sessionId);                      // hata avı 2: ChatEnabled + ilke + viewer caps.chat (oturum başına)
    public bool IsAnnotationAvailable(string sessionId);                // hata avı 2: AnnotationSupported + ilke + viewer caps.annotate
}
public sealed partial class ViewerSession
{
    public bool PeerSupportsChat { get; }
    public bool PeerSupportsAnnotation { get; }
    public bool AnnotationAllowed { get; }            // son ANNOTATE_STATE
    public event Action<ChatMessage>? ChatReceived;
    public event Action<bool>? AnnotationAllowedChanged;
    public ValueTask<ChatSendStatus> SendChatAsync(string text);       // istisna fırlatmaz
    public uint NextStrokeId();                                        // BEGIN için artan kimlik
    public ValueTask<bool> SendAnnotationAsync(AnnotationCommand command);  // izin yok/geçersiz/hız sınırı → false
}
```

**S5-2 — dosya göz atma / indirme (host → viewer) ve klasör gönderimi** (protokol §4.2.1):

```csharp
// Platform / izinler
public sealed record Permissions(bool View, bool Control, bool Clipboard, bool FileTransfer = false, bool FileRead = false);
public sealed record ConsentRequest(..., bool OfferUnattendedAllowlist = false, bool OfferFileRead = false);
public interface IHostPlatform { IFileRoots? FileRoots => null; /* null = göz atma yok (servis modu) */ }
public interface IFileReceiver { FileReceiveTarget Begin(string safeName, IReadOnlyList<string> safeFolder, long size, string sha256Hex); }
public sealed record FileRoot(string Id, string Label, string FullPath);
public interface IFileRoots { IReadOnlyList<FileRoot> GetRoots(); IReadOnlyList<string> ExcludedPaths { get; } }
public enum FileDirection { ToViewer, FromViewer }
public enum FileActivityState { Started, Progress, Finished }
public sealed record FileActivity(FileDirection Direction, FileActivityState State, string Name, long Size, long Done, string? Reason);

// Host (oturum başına; S5-4 çoklu viewer için durum HostSession'da tutulur)
public sealed partial class HostAgent
{
    public event Action<FileActivity>? FileActivity;            // bant göstergesi (yalnızca ad/boyut; herhangi bir oturum)
    public event Action<Permissions>? SessionPermissionsChanged; // "Dosya alabilir" değişti (herhangi bir oturum)
    public event Action<string, FileActivity>? SessionFileActivity;          // S5-4: + oturum kimliği
    public event Action<string, Permissions>? SessionPermissionsChangedFor;  // S5-4: + oturum kimliği
    public bool SupportsFileRead { get; }
    public bool SetFileReadAllowed(string sessionId, bool on);  // FS_PERMS gönderir, kapatınca indirmeyi durdurur
    public bool SetFileReadAllowed(bool on);                     // tüm oturumlar
    public void CancelFileTransfers(string? sessionId = null);   // banttaki "Durdur" (null: hepsi)
}

// Viewer
public sealed partial class ViewerSession
{
    public event Action<Permissions>? PermissionsChanged;        // FS_PERMS
    public bool CanBrowseRemote { get; }
    public bool IsDownloading { get; }
    public Task<RemoteListing> ListRemoteAsync(string path, CancellationToken ct);           // RemoteFileException(reason)
    public Task<FileTransferResult> DownloadFileAsync(string remotePath, string localFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken ct);                       // SavedPath başarıda
    public Task<FileTransferResult> SendFileAsync(string path, string? remoteFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken ct);                       // remoteFolder "Proje/alt"
}
public sealed record RemoteEntry(string Name, bool IsDirectory, long Size, DateTimeOffset? Modified, bool IsLink, string? Label);
public sealed record RemoteListing(string Path, IReadOnlyList<RemoteEntry> Entries, bool Truncated);
public sealed class RemoteFileException : Exception { public string Reason { get; } }
public static class RemoteFileReasons { NoPermission, NotFound, BadPath, Link, WrongType, TooLarge, Io, Busy, Cancelled,
    Unsupported, HashMismatch, ConnectionLost, Timeout }
public static class RemotePathRules { TrySplit, IsValid, Combine, Parent, LastSegment }   // "kök/klasör/ad"
public static class LocalDownloads { ZoneIdentifier, IsSafeName, CreateUniqueFolder, EnsureSubfolder, Numbered }


## S5-3: oturum araçları (protocol.md §4.5)

```csharp
// FoxiDesk.Core.Platform — host platformu uygular (Windows: FoxiDesk.Windows.Tools.WindowsSessionTools)
public sealed record RemoteSystemInfo(string Os, string MachineName, string? UserName, string Cpu, int Cores,
    long RamTotalBytes, long RamFreeBytes, IReadOnlyList<RemoteDisk> Disks, IReadOnlyList<RemoteDisplay> Displays,
    TimeSpan Uptime, IReadOnlyList<string> IpAddresses);           // seri no / kullanıcı listesi YOK
public sealed record RemoteDisk(string Name, long TotalBytes, long FreeBytes);
public sealed record RemoteDisplay(string Name, int Width, int Height, bool Primary);
public enum QualityPreset { Balanced = 0, BestQuality = 1, Fastest = 2 }
public enum RestartConfirmation { No = 0, Yes = 1, Busy = 2, Unavailable = 3 } // hata avı 2: meşgul/arayüz yok ≠ "Hayır"
public interface IHostSessionTools
{
    RemoteSystemInfo GetSystemInfo(IReadOnlyList<MonitorInfo> displays);
    string? GetMacAddress();
    bool CanRestart { get; }
    bool UnattendedRestartAllowed { get; }                          // katılımsız oturumda (sahip ayarı)
    Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct); // host kullanıcısına ayrı onay; varsayılan No → "rejected", Busy → "busy", Unavailable → "unavailable"
    void Restart();
    bool CanLock { get; }
    void LockWorkstation();
}
public interface IHostToolsUi                                        // arayüz (uygulama veya servis arayüz ajanı)
{
    Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct); // servis↔ajan RestartAnswer yükü = enum baytı
    void LockWorkstation();
}
public static class SystemInfoBasics { /* Collect, Uptime, TotalMemoryBytes, FixedDisks, Displays, LanIpv4Addresses, PrimaryMacAddress */ }

// FoxiDesk.Core.Net
public sealed class HostAgent { public IHostSessionTools? Tools { get; set; } /* RunAsync'ten önce */ }
public sealed record HostToolsInfo(bool CanRestart, bool CanLock, bool SystemInfo, string? MacAddress);
public sealed record QualityState(QualityPreset Preset, int Fps, int BitrateBps, int JpegQuality);
public sealed record RestartResult(bool Ok, string? Reason);       // Reason: RestartReasons.*
public static class RestartReasons { Rejected, Timeout, NoPermission, Unavailable, Busy, Error, ConnectionLost }
public static class SessionToolReasons { Restart = "restart" }    // host CLOSE nedeni
public sealed partial class ViewerSession
{
    public HostToolsInfo? HostTools { get; }                        // TOOLS_INFO gelmediyse null
    public QualityState? HostQuality { get; }
    public long BytesReceived { get; }                              // gelen çerçeve baytları (veri hızı göstergesi)
    public bool RestartAccepted { get; }                            // RESTART_RESULT ok alındı
    public event Action<HostToolsInfo>? HostToolsReceived;          // okuma iş parçacığından
    public event Action<QualityState>? QualityStateReceived;
    public Task<RemoteSystemInfo?> RequestSystemInfoAsync(TimeSpan timeout, CancellationToken ct); // null: yanıt yok
    public ValueTask SetQualityAsync(QualityPreset preset);         // görüntü izni
    public ValueTask LockAsync();                                   // kontrol izni
    public Task<RestartResult> RequestRestartAsync(TimeSpan timeout, CancellationToken ct); // kontrol izni
}
public static class MacAddress { bool TryNormalize(string?, out string); bool TryParse(string?, out byte[]); string Format(ReadOnlySpan<byte>); }
public static class WakeOnLan { byte[] BuildPacket(string mac); IReadOnlyList<IPAddress> BroadcastTargets(); Task<int> SendAsync(string mac, CancellationToken ct = default); }

// FoxiDesk.Core.Service
public sealed class UiAgentServices { public IHostToolsUi? Tools { get; init; } }
public sealed class AgentToolsUi : IHostToolsUi { public static AgentToolsUi? For(AgentHub hub); } // arayüz ajanı yoksa null
public sealed class UnattendedSettings { public bool AllowRestart { get; set; } }                 // varsayılan false

// FoxiDesk.Core.Diagnostics — yerel oturum geçmişi (JSON Lines; yalnızca meta veri)
public enum SessionDirection { Incoming, Outgoing }
public sealed record SessionRecord(DateTimeOffset Start, DateTimeOffset End, SessionDirection Direction, string PeerId,
    string PeerName, IReadOnlyList<string> Features, string EndReason) { public TimeSpan Duration { get; } }
public static class SessionFeatures { /* view, control, clipboard, file, unattended, shortcuts, screenshot, sysinfo, quality, lock, restart, sas; Label, Normalize */ }
public sealed class SessionHistoryStore
{
    public SessionHistoryStore(string path);
    public static string DefaultPath { get; }                       // %LOCALAPPDATA%\<Ürün>\session-history.jsonl
    public void Append(SessionRecord record);                       // > 1 MiB: en eski kayıtlar atılır
    public IReadOnlyList<SessionRecord> ReadAll();                  // en yenisi başta; bozuk satır atlanır
    public void Clear();
    public static string ToCsv(IEnumerable<SessionRecord> records); // ';' ayraç, formül enjeksiyonu korumalı
}
public sealed class SessionHistoryRecorder { Use(string feature); SessionRecord? Finish(DateTimeOffset end, string reason); } // bir kez yazar
```

## S6-2: merkezi ilke (Grup İlkesi)

```csharp
// FoxiDesk.Core.Policy
public interface IPolicySource { int? GetInt(string name); string? GetString(string name); } // null = yapılandırılmamış
public static class PolicyNames { DisableIncoming, AllowUnattended, AllowFileTransfer, AllowFileRead, MaxViewers, AllowChat,
    AllowAnnotation, AllowSessionTools, AllowRemoteRestart, AllowLanNameBroadcast,
    DomainAuthEnabled, DomainAuthGroups, DomainAuthRequireKnownDevice, DomainAuthAllowNtlm, EventLogEnabled /* S6-3/S6-4 */; string RegistrySubKey /* Software\Policies\<Ürün> */ }
public sealed record HostPolicy {
    static HostPolicy None; static HostPolicy Read(IPolicySource?);      // okuma hatası → o değer yok sayılır
    bool? DisableIncoming, AllowUnattended, AllowFileTransfer, AllowFileRead, AllowChat, AllowAnnotation,
          AllowSessionTools, AllowRemoteRestart, AllowLanNameBroadcast; int? MaxViewers /* 1–4 */;
    bool IsManaged, IncomingAllowed, UnattendedAllowed, FileTransferAllowed, FileReadAllowed, ChatAllowed, AnnotationAllowed,
         SessionToolsAllowed, RemoteRestartAllowed /* araçlar kapalıysa false */, LanNameBroadcastAllowed /* varsayılan false */;
    int EffectiveMaxViewers(int userChoice);  // arayüz: ilke > kullanıcı
    int CapSessions(int agentMax);            // ajan: ilke tavandır
    Permissions Restrict(Permissions p);      // yalnızca kısıtlar
    IReadOnlyList<string> Describe();         // Türkçe satırlar (Ayarlar › Kurum ilkeleri)
}
public sealed class MemoryPolicySource : IPolicySource;   // testler / ekran görüntüsü

// HostAgent
public Func<HostPolicy> Policy { get; set; }   // her gelen bağlantıda çağrılır; varsayılan HostPolicy.None
// Yaptırım: DisableIncoming → onay sorulmadan "rejected" (denetim: reject/policy); MaxViewers tavan; ilke yasaklıyorsa
// Unattended/Chat/Annotation/Tools oturuma verilmez; dosya izinleri Restrict ile kısılır, SetFileReadAllowed(true) reddedilir;
// yeniden başlatma "no_permission" (kullanıcıya sorulmaz).

// ConsentRequest (sözleşme eki, varsayılanlı)
bool OfferFileTransfer = true   // false: onay panelinde "Dosya gönderebilir" gizli

// FoxiDesk.Windows.Policy
public sealed class RegistryPolicySource : IPolicySource   // HKLM (64 bit) + PolicyNames.RegistrySubKey; REG_DWORD / REG_SZ
public static class HostPolicyReader { static HostPolicy Current(); }
```

## S6-3: domain kimliğiyle katılımsız erişim (protocol.md §4.1.2, ADR-009)

```csharp
// FoxiDesk.Core.Platform — SSPI soyutlaması (Windows: FoxiDesk.Windows.Identity.NegotiateDomainAuthenticator)
public enum DomainAuthStatus { Continue, Completed, Failed }
public sealed record DomainAuthStep(DomainAuthStatus Status, byte[]? Output, string? Error = null);
public sealed record DomainPrincipal(string UserName, string UserSid, string Package, bool IsAnonymousOrGuest);
public interface IDomainAuthContext : IDisposable { DomainAuthStep Step(ReadOnlySpan<byte> incoming); }
public interface IDomainAuthServerContext : IDomainAuthContext { DomainPrincipal? Principal { get; } bool IsMember(string groupSid); }
public interface IDomainAuthenticator { string? ServicePrincipalName { get; } string Package { get; }
    IDomainAuthServerContext Begin(ChannelBinding? binding, string package); }        // binding null → asla
public interface IDomainAuthClient { IDomainAuthContext Begin(string spn, string package, ChannelBinding? binding);
    bool AcceptsNtlm => false; }   // hata avı 2: HELLO caps.domainNtlm; NegotiateDomainClient: AllowNtlm

// FoxiDesk.Core.Net — viewer
public sealed class NegotiateDomainClient : IDomainAuthClient { bool AllowNtlm { init; } } // yalnızca Kerberos; AllowNtlm = teknisyen GPO'su
ViewerOptions.DomainAuth   // IDomainAuthClient?; UnattendedPassword ile birlikte verilemez
ViewerSession.DomainAuthRequested / DomainAuthTarget       // hedef bilgisayar (SPN'in host kısmı)
ViewerSession.DomainAuthStarted   // event Action<string>: SPN denetimi geçti, Kerberos başlıyor (arayüz "Windows hesabıyla doğrulanıyor: …")
// Hata avı 2 — SPN denetimi (bilet istenmeden önce): adla bağlanıldıysa SPN'in host kısmı o ad olmalı (kısa ad ↔ FQDN'in
// ilk etiketi, harf duyarsız); ID/IP ile bağlanıldıysa IKnownHosts'un IDomainSpnPins'indeki sabit SPN'e eşit olmalı (ilk
// başarılı karşılıklı doğrulamada yazılır). Uymazsa Closed("domain_spn_mismatch"); IKnownHosts IDomainSpnPins değilse ID
// ile domain doğrulaması Closed("domain_auth_failed").

// FoxiDesk.Core.Service — host
public sealed record ManagedPolicy { bool? DomainAuthEnabled; IReadOnlyList<string>? DomainAuthGroups; bool? DomainAuthRequireKnownDevice;
    bool? DomainAuthAllowNtlm; bool? LanAnnounceComputerName /* değer adı AllowLanNameBroadcast */; bool? EventLogEnabled; bool AnnounceComputerName; bool WriteEventLog; }
public interface IManagedPolicySource { ManagedPolicy Read(); }        // Windows: FoxiDesk.Windows.Policy.ManagedPolicyRegistrySource
public sealed record DomainAuthPolicy(bool Enabled, IReadOnlyList<string> AllowedGroupSids, bool RequireKnownDevice, bool ByPolicy, bool AllowNtlm = false)
{ static DomainAuthPolicy Effective(ServiceConfig config, ManagedPolicy policy); }  // ilke ezer; yerel ayar NTLM açamaz
public sealed class DomainUnattendedAccess(IDomainAuthenticator, Func<DomainAuthPolicy>, Func<byte[], bool>? isKnownDevice, TimeProvider?);
DomainUnattendedAccess.Admit(byte[] viewerSpki, bool viewerAcceptsNtlm)  // hata avı 2: Negotiate yalnızca iki uç da NTLM'e izin verirse
HostAgent.DomainAuth       // DomainUnattendedAccess? (init); S6-2 AllowUnattended=0 ise oturuma verilmez
SessionInfo.DomainUser     // doğrulanan ALAN\kullanıcı (bant gösterir)
AuditEvent.User / UserSid  // denetim kaydında; belirteç asla
```

## S6-4: Olay Günlüğü ve adla bağlanma

```csharp
// FoxiDesk.Core.Diagnostics
public enum AuditLevel { Information, Warning }
public static class AuditEventIds { const int ServiceStarted = 1000, ServiceStopped = 1001, Other = 1199;
    static (int Id, AuditLevel Level) For(string eventName); static string Format(AuditEvent e); } // kimlikler: kurumsal-dagitim.md
public sealed class CompositeAuditLog(params IAuditLog[] targets) : IAuditLog;   // hedef hatası diğerini durdurmaz
// FoxiDesk.Windows.Audit.EventLogAuditLog(Func<bool>? enabled) : IAuditLog   — Application, kaynak = Brand.ProductName

// FoxiDesk.Core.Net / Protocol
LanDevice.Name                                   // duyurulan ad (doğrulanmamış), yoksa null
LanDiscovery.SetAnnounceName(string? name)       // yalnızca ilke açtıysa
public enum LanNameMatch { None, One, Ambiguous }
public static class LanNames { static LanNameMatch Find(IEnumerable<LanDevice>, string name, out LanDevice?); static bool IsDuplicated(...); }
public static class HostNames { static bool IsValidComputerName(string); static bool IsValidDnsName(string); }
ViewerConnector.ConnectLanByNameAsync(string hostName, string? expectedId, IDeviceIdentity, string localName,
    IKnownHosts, ViewerOptions, CancellationToken)   // DNS (IPv4) + 45000–45009; hatalar bad_request / lan_name_not_found / unreachable
```
