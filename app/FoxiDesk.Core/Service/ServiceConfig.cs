using System.Text.Json;
using System.Text.Json.Serialization;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Core.Service;

// S4-2: servis modunun ayar dosyası (%ProgramData%\<Ürün>\Service\service.json). Dizin ACL'i yalnızca SYSTEM +
// Administrators (Windows tarafı uygular). Kullanıcı uygulamasının ayarlarıyla aynı anlam: "lan" veya "relay" modu.
// Katılımsız erişim VARSAYILAN KAPALIDIR (PLAN.md §5 kural 2) ve yalnızca yönetici (dosyaya yazabilen) açabilir.

/// <summary>Servisin kalıcı ayarları. Bilinmeyen alanlar yok sayılır; eksik alanlar güvenli varsayılan alır.</summary>
public sealed class ServiceConfig
{
    public const string ModeLan = "lan";
    public const string ModeRelay = "relay";

    public int Version { get; set; } = 1;
    /// <summary>"lan" (varsayılan, sunucusuz) veya "relay".</summary>
    public string Mode { get; set; } = ModeLan;
    public string? RelayHost { get; set; }
    public int RelayPort { get; set; }
    /// <summary>Relay SPKI SHA-256, 64 küçük harf hex.</summary>
    public string? RelayPin { get; set; }
    /// <summary>HELLO'da gönderilen ad (boş = paylaşılmaz).</summary>
    public string DisplayName { get; set; } = "";
    public UnattendedSettings Unattended { get; set; } = new();
    /// <summary>
    /// S6-3: domain grubuyla katılımsız erişim (varsayılan KAPALI). Grup İlkesi (HKLM\Software\Policies\&lt;Ürün&gt;)
    /// ayarlıysa ilke geçerlidir (<see cref="DomainAuthPolicy.Effective"/>).
    /// </summary>
    public DomainAuthSettings DomainAuth { get; set; } = new();

    [JsonIgnore]
    public bool IsLanMode => Mode != ModeRelay;

    [JsonIgnore]
    public bool IsRelayConfigured =>
        !string.IsNullOrWhiteSpace(RelayHost) && RelayPort is > 0 and <= 65535 && RelayPin is { Length: 64 } pin
        && pin.All(Uri.IsHexDigit);

    public RelayEndpoint ToEndpoint() => IsRelayConfigured
        ? new RelayEndpoint(RelayHost!.Trim(), RelayPort, RelayPin!.ToLowerInvariant())
        : throw new InvalidOperationException("Relay ayarlanmamış.");
}

public sealed class UnattendedSettings
{
    /// <summary>Varsayılan false. true olsa bile şifre ayarlanmamışsa erişim verilmez.</summary>
    public bool Enabled { get; set; }
    public PasswordHashRecord? Password { get; set; }
    public List<AllowedDevice> AllowedDevices { get; set; } = [];
    public LockoutState Lockout { get; set; } = new();
    /// <summary>
    /// S5-3: katılımsız (onay penceresiz) oturumda teknisyen Windows'u uzaktan yeniden başlatabilir. Varsayılan KAPALI;
    /// yalnızca yönetici penceresinden açılır. Onaylı oturumda her istek kullanıcıya ayrıca sorulur (bu ayar kullanılmaz).
    /// </summary>
    public bool AllowRestart { get; set; }
}

/// <summary>S6-3: domain grubuyla katılımsız erişim ayarları (service.json; yalnızca yönetici yazabilir).</summary>
public sealed class DomainAuthSettings
{
    /// <summary>Varsayılan false. true olsa bile izinli grup yoksa erişim verilmez.</summary>
    public bool Enabled { get; set; }
    /// <summary>İzinli AD grupları (SID ile; ad yalnızca gösterim içindir).</summary>
    public List<DomainGroup> AllowedGroups { get; set; } = [];
    /// <summary>true: viewer cihazı ayrıca katılımsız izin listesinde olmalı (iki etken: hesap + cihaz). Varsayılan false.</summary>
    public bool RequireKnownDevice { get; set; }
}

/// <summary>S6-3: izinli grup. <see cref="Sid"/> belirleyicidir (ad değişse/taklit edilse bile).</summary>
public sealed class DomainGroup
{
    public string Sid { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>PBKDF2-SHA256 özeti (şifrenin kendisi asla saklanmaz).</summary>
public sealed class PasswordHashRecord
{
    public string Algorithm { get; set; } = "pbkdf2-sha256";
    public int Iterations { get; set; }
    /// <summary>Base64, 16 bayt.</summary>
    public string Salt { get; set; } = "";
    /// <summary>Base64, 32 bayt.</summary>
    public string Hash { get; set; } = "";
}

/// <summary>Katılımsız erişim izin listesindeki cihaz (viewer SPKI SHA-256).</summary>
public sealed class AllowedDevice
{
    /// <summary>64 küçük harf hex.</summary>
    public string Spki { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset Added { get; set; }
}

/// <summary>Kalıcı kilitleme durumu (yeniden başlatma sayacı sıfırlamaz).</summary>
public sealed class LockoutState
{
    /// <summary>Son başarılı denemeden (veya son kilitten) beri art arda yanlış deneme sayısı.</summary>
    public int Failures { get; set; }
    public DateTimeOffset? LastFailure { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
}

/// <summary>
/// Servisin herkesin okuyabildiği durum dosyası (%ProgramData%\&lt;Ürün&gt;\ServiceStatus\status.json). Kullanıcı
/// uygulaması bunu "Bu bilgisayar" kartında ve Ayarlar › Güvenlik'te gösterir. Sır içermez (şifre özeti YOK).
/// </summary>
public sealed class ServiceStatus
{
    public int Version { get; set; } = 1;
    public DateTimeOffset Updated { get; set; }
    public string? Id { get; set; }
    public string Mode { get; set; } = ServiceConfig.ModeLan;
    /// <summary>"starting", "online", "reconnecting", "in_session", "needs_setup", "error".</summary>
    public string State { get; set; } = "starting";
    public bool UnattendedEnabled { get; set; }
    public bool PasswordSet { get; set; }
    public List<AllowedDeviceStatus> AllowedDevices { get; set; } = [];
    public DateTimeOffset? LockedUntil { get; set; }
    public bool SasAvailable { get; set; }
    /// <summary>S6-3: domain grubuyla katılımsız erişim etkin (ilke veya ayar; en az bir izinli grup var).</summary>
    public bool DomainAuthEnabled { get; set; }
    /// <summary>S6-3: domain erişimi Grup İlkesi ile yönetiliyor (yerel ayar ezilir).</summary>
    public bool DomainAuthByPolicy { get; set; }

    /// <summary>Durum dosyası bu süreden eskiyse servis çalışmıyor sayılır.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(20);

    public bool IsFresh(DateTimeOffset now) => now - Updated < StaleAfter && Updated - now < StaleAfter;
}

public sealed class AllowedDeviceStatus
{
    public string Spki { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset Added { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true,
    MaxDepth = 16,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(ServiceConfig))]
[JsonSerializable(typeof(ServiceStatus))]
internal sealed partial class ServiceJsonContext : JsonSerializerContext;

/// <summary>JSON (de)serileştirme + doğrulama. Bozuk dosya <see cref="InvalidDataException"/> fırlatır.</summary>
public static class ServiceConfigJson
{
    public const int MaxFileBytes = 256 * 1024;
    public const int MaxAllowedDevices = 100;

    public static byte[] Serialize(ServiceConfig c) => JsonSerializer.SerializeToUtf8Bytes(c, ServiceJsonContext.Default.ServiceConfig);

    public static ServiceConfig Deserialize(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxFileBytes)
            throw new InvalidDataException("service.json çok büyük.");
        ServiceConfig? c;
        try
        {
            c = JsonSerializer.Deserialize(utf8, ServiceJsonContext.Default.ServiceConfig);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("service.json geçersiz.", ex);
        }
        if (c is null)
            throw new InvalidDataException("service.json boş.");
        Normalize(c);
        return c;
    }

    public static byte[] SerializeStatus(ServiceStatus s) => JsonSerializer.SerializeToUtf8Bytes(s, ServiceJsonContext.Default.ServiceStatus);

    /// <summary>Durum dosyasını okur; bozuk/eksikse null (yalnızca gösterim amaçlı).</summary>
    public static ServiceStatus? DeserializeStatus(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxFileBytes)
            return null;
        try
        {
            var s = JsonSerializer.Deserialize(utf8, ServiceJsonContext.Default.ServiceStatus);
            if (s is null)
                return null;
            s.AllowedDevices = [.. (s.AllowedDevices ?? []).Where(d => d is not null && IsSpkiHex(d.Spki)).Take(MaxAllowedDevices)
                .Select(d => new AllowedDeviceStatus { Spki = d.Spki, Name = Protocol.TextSanitizer.DisplayName(d.Name), Added = d.Added })];
            if (s.Id is not null && (s.Id.Length != 9 || !s.Id.All(char.IsAsciiDigit)))
                s.Id = null;
            return s;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Ağdan gelmese de dosya düşman kabul edilir (yönetici dışı biri yazamaz ama elle bozulabilir).</summary>
    private static void Normalize(ServiceConfig c)
    {
        if (c.Mode is not (ServiceConfig.ModeLan or ServiceConfig.ModeRelay))
            throw new InvalidDataException("Geçersiz mod.");
        string name = Protocol.TextSanitizer.DisplayName(c.DisplayName ?? "");
        c.DisplayName = name == "?" ? "" : name;
        var u = c.Unattended ??= new UnattendedSettings();
        u.AllowedDevices ??= [];
        u.Lockout ??= new LockoutState();
        if (u.AllowedDevices.Count > MaxAllowedDevices)
            throw new InvalidDataException("İzin listesi çok uzun.");
        foreach (var d in u.AllowedDevices)
        {
            if (d is null || !IsSpkiHex(d.Spki))
                throw new InvalidDataException("İzin listesinde geçersiz cihaz.");
            d.Spki = d.Spki.ToLowerInvariant();
            d.Name = Protocol.TextSanitizer.DisplayName(d.Name ?? "");
        }
        if (u.Lockout.Failures < 0)
            u.Lockout.Failures = 0;
        if (u.Password is { } p && !UnattendedAccess.IsWellFormed(p))
            throw new InvalidDataException("Şifre özeti geçersiz.");
        var da = c.DomainAuth ??= new DomainAuthSettings();
        da.AllowedGroups ??= [];
        if (da.AllowedGroups.Count > DomainSids.MaxAllowedGroups)
            throw new InvalidDataException("İzinli grup listesi çok uzun.");
        foreach (var g in da.AllowedGroups)
        {
            if (g is null || !DomainSids.IsValid(g.Sid))
                throw new InvalidDataException("İzinli grup SID'i geçersiz.");
            g.Sid = g.Sid.ToUpperInvariant();
            g.Name = Protocol.TextSanitizer.DisplayName(g.Name ?? "");
        }
    }

    public static bool IsSpkiHex(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);
}
