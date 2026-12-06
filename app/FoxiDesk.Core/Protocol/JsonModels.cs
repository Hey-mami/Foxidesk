using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoxiDesk.Core.Protocol;

// JSON veri aktarım nesneleri. Alanlar bilinçli olarak nullable: eksik/yanlış alanlar
// Messages içinde doğrulanır ve ProtocolException'a çevrilir. Bilinmeyen alanlar yok sayılır.

internal sealed class HelloDto
{
    public int? V { get; set; }
    public string? Name { get; set; }
    public string? Role { get; set; }
    public CapsDto? Caps { get; set; }
}

internal sealed class CapsDto
{
    public List<string>? Codecs { get; set; }
    public List<string>? Keyboard { get; set; }
    /// <summary>S4-2 (host): uzaktan Ctrl+Alt+Del gönderilebilir. Eski sürümler göndermez (= false).</summary>
    public bool? Sas { get; set; }
    /// <summary>S4-2 (viewer): HELLO'dan sonra UNATTENDED_AUTH gönderilecek; host onay penceresi açmaz.</summary>
    public bool? Unattended { get; set; }
    /// <summary>S5-1: CHAT (0x60) alınabilir/gönderilebilir. Eski sürümler göndermez (= false).</summary>
    public bool? Chat { get; set; }
    /// <summary>S5-1 — host: ekranda çizim kaplaması var; viewer: ANNOTATE_STATE'i anlıyor, ANNOTATE gönderebilir.</summary>
    public bool? Annotate { get; set; }
    /// <summary>S7 (viewer): VIDEO_STATS (0x19) ölçümlerini gösterebilir. Eski sürümler göndermez (= false).</summary>
    public bool? Stats { get; set; }

    /// <summary>S6-3 (viewer): katılımsız erişimi şifre yerine domain (Kerberos) kimliğiyle isteyecek (§4.1.2).</summary>
    public bool? DomainAuth { get; set; }
    /// <summary>Hata avı 2 (viewer): kendi ilkesi NTLM'e düşmeye izin veriyor; yoksa host <c>Negotiate</c> istemez, Kerberos ister.</summary>
    public bool? DomainNtlm { get; set; }
}

/// <summary>S6-3: DOMAIN_AUTH_INFO (0x52) yükü.</summary>
internal sealed class DomainAuthInfoDto
{
    public string? Spn { get; set; }
    public string? Pkg { get; set; }
}

/// <summary>S5-1: ANNOTATE_STATE (0x61) yükü.</summary>
internal sealed class AnnotateStateDto
{
    public bool? Enabled { get; set; }
}

/// <summary>S4-2: UNATTENDED_AUTH yükü. Şifre hiçbir yerde loglanmaz.</summary>
internal sealed class UnattendedAuthDto
{
    public string? Password { get; set; }
}

internal sealed class ConsentDto
{
    public bool? Accepted { get; set; }
    public PermsDto? Perms { get; set; }
    public string? Reason { get; set; }
}

internal sealed class PermsDto
{
    public bool View { get; set; }
    public bool Control { get; set; }
    public bool Clipboard { get; set; }
    /// <summary>S3-2: dosya aktarımı izni (<c>perms.file</c>). Eski host göndermezse false.</summary>
    public bool File { get; set; }
    /// <summary>S5-2: "Dosya alabilir" (<c>perms.fileRead</c>): viewer host dosyalarına göz atıp indirebilir. Eksikse false.</summary>
    public bool FileRead { get; set; }
}

internal sealed class FileOfferDto
{
    public uint? Id { get; set; }
    public string? Name { get; set; }
    public ulong? Size { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>S5-2: isteğe bağlı alt klasör (klasör gönderimi), "a/b" biçiminde; eksik = hedef klasörün kendisi.</summary>
    public string? Dir { get; set; }
}

/// <summary>S5-2: FS_LIST_REQ (0x47).</summary>
internal sealed class FsListRequestDto
{
    public uint? Req { get; set; }
    public string? Path { get; set; }
}

/// <summary>S5-2: FS_LIST (0x48).</summary>
internal sealed class FsListDto
{
    public uint? Req { get; set; }
    public bool? Ok { get; set; }
    public string? Path { get; set; }
    public List<FsEntryDto>? Entries { get; set; }
    public bool? More { get; set; }
    public string? Reason { get; set; }
}

internal sealed class FsEntryDto
{
    public string? Name { get; set; }
    public bool? Dir { get; set; }
    public ulong? Size { get; set; }
    /// <summary>Son değişiklik, Unix saniye.</summary>
    public long? Mtime { get; set; }
    /// <summary>Bağlantı (symlink/junction): açılamaz/indirilemez.</summary>
    public bool? Link { get; set; }
    /// <summary>Yalnızca kök listesinde: gösterim adı.</summary>
    public string? Label { get; set; }
}

/// <summary>S5-2: FS_GET (0x49).</summary>
internal sealed class FsGetDto
{
    public uint? Id { get; set; }
    public string? Path { get; set; }
}

/// <summary>S5-2: FS_FILE (0x4A).</summary>
internal sealed class FsFileDto
{
    public uint? Id { get; set; }
    public string? Name { get; set; }
    public ulong? Size { get; set; }
}

/// <summary>S5-2: FS_END (0x4D).</summary>
internal sealed class FsEndDto
{
    public uint? Id { get; set; }
    public bool? Ok { get; set; }
    public string? Sha256 { get; set; }
    public string? Reason { get; set; }
}

/// <summary>S5-2: FS_PERMS (0x4F).</summary>
internal sealed class FsPermsDto
{
    public bool? FileRead { get; set; }
}

/// <summary>FILE_ACCEPT ve FILE_ACK: <c>{"id","offset"}</c>.</summary>
internal sealed class FileOffsetDto
{
    public uint? Id { get; set; }
    public ulong? Offset { get; set; }
}

internal sealed class FileResultDto
{
    public uint? Id { get; set; }
    public bool? Ok { get; set; }
    public string? Reason { get; set; }
}

internal sealed class ScreenInfoDto
{
    public List<MonitorDto>? Monitors { get; set; }
    public int? Active { get; set; }
}

internal sealed class MonitorDto
{
    public int? Index { get; set; }
    public string? Name { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? W { get; set; }
    public int? H { get; set; }
    public bool Primary { get; set; }
}

internal sealed class SelectMonitorDto
{
    public int? Index { get; set; }
}

/// <summary>Faz 7: VIDEO_CONFIG (0x16).</summary>
internal sealed class VideoConfigDto
{
    public string? Codec { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? Profile { get; set; }
    public int? Bitrate { get; set; }
    /// <summary>İsteğe bağlı: host donanım kodlayıcı kullanıyor (yalnızca gösterim).</summary>
    public bool? Hw { get; set; }
}

internal sealed class CloseDto
{
    public string? Reason { get; set; }
}

/// <summary>Relay handshake satırı (§2). Tüm türler için tek şema.</summary>
internal sealed class RelayLine
{
    public string? T { get; set; }
    public int? V { get; set; }
    public string? Pub { get; set; }
    public string? N { get; set; }
    public string? Sig { get; set; }
    public string? Id { get; set; }
    public string? Sid { get; set; }
    public string? Code { get; set; }
}

internal sealed class KnownHostsFileDto
{
    public int Version { get; set; } = 1;
    public Dictionary<string, string>? Hosts { get; set; }
    /// <summary>Hata avı 2: hedef anahtarı → sabitlenmiş domain SPN'i (<see cref="Net.IDomainSpnPins"/>). Eski dosyada yok.</summary>
    public Dictionary<string, string>? Spns { get; set; }
}

internal sealed class AuditLineDto
{
    public required string Time { get; set; }
    public required string Event { get; set; }
    public string? PeerName { get; set; }
    public string? PeerFingerprint { get; set; }
    public PermsDto? Permissions { get; set; }
    public long? DurationMs { get; set; }
    public string? Detail { get; set; }
    /// <summary>S5-4: oturum kimliği (eşzamanlı oturumların olayları ayrılsın).</summary>
    public string? Session { get; set; }
    /// <summary>S6-3: domain kullanıcısı (ALAN\ad) ve SID'i.</summary>
    public string? User { get; set; }
    public string? UserSid { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    MaxDepth = 8,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(HelloDto))]
[JsonSerializable(typeof(ConsentDto))]
[JsonSerializable(typeof(ScreenInfoDto))]
[JsonSerializable(typeof(SelectMonitorDto))]
[JsonSerializable(typeof(CloseDto))]
[JsonSerializable(typeof(VideoConfigDto))]
[JsonSerializable(typeof(UnattendedAuthDto))]
[JsonSerializable(typeof(DomainAuthInfoDto))]
[JsonSerializable(typeof(AnnotateStateDto))]
[JsonSerializable(typeof(FileOfferDto))]
[JsonSerializable(typeof(FileOffsetDto))]
[JsonSerializable(typeof(FileResultDto))]
[JsonSerializable(typeof(FsListRequestDto))]
[JsonSerializable(typeof(FsListDto))]
[JsonSerializable(typeof(FsGetDto))]
[JsonSerializable(typeof(FsFileDto))]
[JsonSerializable(typeof(FsEndDto))]
[JsonSerializable(typeof(FsPermsDto))]
[JsonSerializable(typeof(RelayLine))]
[JsonSerializable(typeof(KnownHostsFileDto))]
[JsonSerializable(typeof(AuditLineDto))]
internal sealed partial class CoreJsonContext : JsonSerializerContext
{
    /// <summary>Ağdan gelen JSON'u ayrıştırır; her hata ProtocolException olur.</summary>
    public static T Parse<T>(ReadOnlySpan<byte> utf8, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class => Parse(utf8, info, ProtocolLimits.MaxJsonBytes);

    /// <summary>Üst sınırı farklı JSON yükü (S5-2 FS_LIST: <see cref="ProtocolLimits.MaxFsListBytes"/>).</summary>
    public static T Parse<T>(ReadOnlySpan<byte> utf8, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, int maxBytes)
        where T : class
    {
        if (utf8.Length > maxBytes)
            throw new ProtocolException("JSON yükü çok büyük.");
        try
        {
            return JsonSerializer.Deserialize(utf8, info) ?? throw new ProtocolException("JSON null.");
        }
        catch (JsonException)
        {
            throw new ProtocolException("Geçersiz JSON.");
        }
    }
}
