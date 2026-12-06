namespace FoxiDesk.Core.Protocol;

/// <summary>Uygulama mesaj tipleri (docs/protocol.md §4).</summary>
internal enum MessageType : byte
{
    Hello = 0x01,
    Consent = 0x02,
    ScreenInfo = 0x10,
    Tiles = 0x11,
    Cursor = 0x12,
    Ack = 0x13,
    SelectMonitor = 0x14,
    Refresh = 0x15,
    /// <summary>Faz 7: H→V JSON — video akışı başlıyor/yeniden başlıyor (kodek, boyut, profil, bit hızı).</summary>
    VideoConfig = 0x16,
    /// <summary>Faz 7: H→V ikili — u32 frameNo, u8 flags (bit0 anahtar kare), u32 len, Annex-B NAL baytları.</summary>
    VideoFrame = 0x17,
    /// <summary>Faz 7: V→H boş — çözücü hatası/yenileme: host bir sonraki kareyi anahtar kare kodlar.</summary>
    KeyframeReq = 0x18,
    /// <summary>S7: H→V ikili — saniyede bir kodlama/gönderim ölçümleri (yalnızca sayılar; docs/protocol.md §4.3).</summary>
    VideoStats = 0x19,
    InputKey = 0x20,
    InputMouse = 0x21,
    InputText = 0x22,
    ReleaseAll = 0x23,
    Clipboard = 0x30,
    FileOffer = 0x40,
    FileAccept = 0x41,
    FileChunk = 0x42,
    FileDone = 0x43,
    FileResult = 0x44,
    FileCancel = 0x45,
    FileAck = 0x46,
    // ── S5-2: host → viewer dosya göz atma / indirme (docs/protocol.md §4.2.1) ──
    /// <summary>V→H JSON <c>{"req","path"}</c>: klasör listesi iste ("" = kökler).</summary>
    FsListRequest = 0x47,
    /// <summary>H→V JSON <c>{"req","ok","path","entries","more","reason"}</c>.</summary>
    FsList = 0x48,
    /// <summary>V→H JSON <c>{"id","path"}</c>: dosyayı indir.</summary>
    FsGet = 0x49,
    /// <summary>H→V JSON <c>{"id","name","size"}</c>: dosya açıldı, parçalar geliyor.</summary>
    FsFile = 0x4A,
    /// <summary>H→V ikili: FILE_CHUNK ile aynı düzen (<c>u32 id, u64 offset, 1..64 KiB</c>).</summary>
    FsChunk = 0x4B,
    /// <summary>V→H JSON <c>{"id","offset"}</c>: viewer'ın o ana kadar yazdığı bayt (akış denetimi).</summary>
    FsAck = 0x4C,
    /// <summary>H→V JSON <c>{"id","ok","sha256"|"reason"}</c>: indirme bitti / reddedildi / iptal edildi.</summary>
    FsEnd = 0x4D,
    /// <summary>V→H <c>u32 id</c>: indirmeyi iptal et.</summary>
    FsCancel = 0x4E,
    /// <summary>H→V JSON <c>{"fileRead":bool}</c>: host "Dosya alabilir" iznini oturum sırasında değiştirdi.</summary>
    FsPerms = 0x4F,
    /// <summary>S4-2: Ctrl+Alt+Del isteği (V→H, boş). Yalnızca kontrol izniyle ve host HELLO'da <c>caps.sas=true</c> dediyse.</summary>
    SasRequest = 0x50,
    /// <summary>S4-2: katılımsız erişim şifresi (V→H, JSON). Yalnızca viewer HELLO'da <c>caps.unattended=true</c> dediyse, bir kez.</summary>
    UnattendedAuth = 0x51,
    /// <summary>
    /// S6-3: H→V JSON <c>{"spn":"HOST/pc.corp.example","pkg":"Kerberos"}</c> — host domain kimliğiyle katılımsız erişimi
    /// kabul ediyor; viewer ilk Kerberos belirtecini göndermeli (docs/protocol.md §4.1.2).
    /// </summary>
    DomainAuthInfo = 0x52,
    /// <summary>S6-3: ↔ ikili Kerberos/SPNEGO belirteci (1..64 KiB). Yalnızca DOMAIN_AUTH_INFO'dan sonra, CONSENT'ten önce.</summary>
    DomainAuthToken = 0x53,
    /// <summary>S5-1: sohbet mesajı (↔, UTF-8 düz metin). Yalnızca onaydan sonra; karşı taraf <c>caps.chat</c> dediyse gönderilir.</summary>
    Chat = 0x60,
    /// <summary>S5-1: H→V JSON <c>{"enabled":bool}</c> — host ekranda çizime izin veriyor mu (onaydan sonra ve her değişimde).</summary>
    AnnotateState = 0x61,
    /// <summary>S5-1: V→H ikili çizim komutu (BEGIN/POINTS/END/CLEAR/UNDO); koordinatlar seçili monitöre göre 0..65535.</summary>
    Annotate = 0x62,
    // S5-3: oturum araçları (0x70–0x7C, docs/protocol.md §4.5; mantık: Session/HostSession.Tools.cs, Net/ViewerSession.Tools.cs)
    ToolsInfo = 0x70,
    SysInfoRequest = 0x71,
    SysInfo = 0x72,
    QualityPref = 0x73,
    QualityState = 0x74,
    RestartRequest = 0x75,
    RestartResult = 0x76,
    LockRequest = 0x77,
    Pong = 0x7D,
    Ping = 0x7E,
    Close = 0x7F,
}

/// <summary>Ayrıştırma veya protokol ihlali. Yakalayan taraf bağlantıyı kapatır.</summary>
internal sealed class ProtocolException(string message) : Exception(message);

internal static class ProtocolLimits
{
    public const int Version = 1;
    /// <summary>En büyük çerçeve uzunluğu (tip baytı dahil).</summary>
    public const int MaxFrameLength = 8 * 1024 * 1024;
    public const int MaxPayload = MaxFrameLength - 1;
    public const int MaxInputTextBytes = 4 * 1024;
    public const int MaxClipboardBytes = 1024 * 1024;
    /// <summary>JSON yüklerinin üst sınırı (HELLO, CONSENT, SCREEN_INFO, CLOSE, SELECT_MONITOR).</summary>
    public const int MaxJsonBytes = 64 * 1024;
    public const int MaxNameChars = 64;
    public const int MaxMonitors = 16;
    public const int MaxCapsEntries = 16;
    public const int MaxCursorSize = 256;
    public const int TileHeaderBytes = 12;
    public const int TilesHeaderBytes = 10;
    /// <summary>S3-2: en büyük dosya (4 GiB).</summary>
    public const long MaxFileSize = 4L * 1024 * 1024 * 1024;
    /// <summary>FILE_CHUNK veri kısmının üst sınırı.</summary>
    public const int MaxFileChunkData = 64 * 1024;
    /// <summary>FILE_CHUNK başlığı: u32 id + u64 offset.</summary>
    public const int FileChunkHeaderBytes = 12;
    /// <summary>Viewer'ın onaylanmamış (FILE_ACK almamış) en fazla veri miktarı.</summary>
    public const int FileWindowBytes = 1024 * 1024;
    /// <summary>Host en geç bu kadar veride bir FILE_ACK gönderir (sözleşme: ≤ <see cref="FileWindowBytes"/>).</summary>
    public const int FileAckEveryBytes = 256 * 1024;
    /// <summary>Dosya adı üst sınırı (UTF-16 karakter).</summary>
    public const int MaxFileNameChars = 200;
    /// <summary>S5-2: FS_LIST yükünün üst sınırı (genel JSON sınırından büyük: binlerce öğe).</summary>
    public const int MaxFsListBytes = 1024 * 1024;
    /// <summary>S5-2: bir FS_LIST'teki en fazla öğe (fazlası <c>more=true</c> ile kesilir).</summary>
    public const int MaxFsListEntries = 5000;
    /// <summary>S5-2: uzak yol üst sınırı (UTF-16 karakter) ve en fazla parça sayısı (kök dahil).</summary>
    public const int MaxRemotePathChars = 4096;
    public const int MaxRemotePathSegments = 64;
    /// <summary>S5-2: FS_LIST kök etiketinin üst sınırı.</summary>
    public const int MaxRootLabelChars = 64;
    /// <summary>S4-2: katılımsız erişim şifresinin üst sınırı (UTF-16 karakter).</summary>
    public const int MaxUnattendedPasswordChars = 256;
    /// <summary>S6-3: DOMAIN_AUTH_TOKEN üst sınırı (çok gruplu PAC'li Kerberos biletleri 48 KB'a ulaşabilir).</summary>
    public const int MaxDomainAuthTokenBytes = 64 * 1024;
    /// <summary>S6-3: viewer'dan en fazla bu kadar DOMAIN_AUTH_TOKEN (Kerberos 1–2, SPNEGO en fazla 3 tur).</summary>
    public const int MaxDomainAuthRounds = 6;
    /// <summary>S6-3: SPN üst sınırı (<c>HOST/</c> + 253 karakter DNS adı).</summary>
    public const int MaxSpnChars = 5 + 253;
    public const string CodecJpegTiles = "jpeg-tiles";
    public const string CodecH264 = "h264";
    /// <summary>VIDEO_CONFIG genişlik/yükseklik üst sınırı.</summary>
    public const int MaxVideoDimension = 16384;
    /// <summary>VIDEO_FRAME başlığı: u32 frameNo + u8 flags + u32 len.</summary>
    public const int VideoFrameHeaderBytes = 9;
    /// <summary>S7: VIDEO_STATS (sürüm 1) en küçük yük uzunluğu; fazlası (ileri sürüm alanları) yok sayılır.</summary>
    public const int VideoStatsBytes = 34;
    /// <summary>VIDEO_FRAME NAL verisinin üst sınırı (8 MiB çerçeve sınırı içinde).</summary>
    public const int MaxVideoFrameBytes = MaxPayload - VideoFrameHeaderBytes;
    /// <summary>VIDEO_CONFIG bit hızı üst sınırı (bilgi amaçlı alan; saçma değerler reddedilir).</summary>
    public const int MaxVideoBitrate = 1_000_000_000;
    /// <summary>S5-1: sohbet mesajının üst sınırı (UTF-16 kod birimi).</summary>
    public const int MaxChatChars = 4000;
    /// <summary>S5-1: CHAT yükünün bayt sınırı (4000 karakter × en fazla 3 bayt).</summary>
    public const int MaxChatBytes = 12_000;
    /// <summary>S5-1: ANNOTATE POINTS komutunda en fazla nokta.</summary>
    public const int MaxAnnotationPointsPerMessage = 128;
    public const string RoleViewer = "viewer";
    public const string RoleHost = "host";
}

/// <summary>Okunan bir çerçeve.</summary>
internal readonly record struct Frame(MessageType Type, byte[] Payload);
