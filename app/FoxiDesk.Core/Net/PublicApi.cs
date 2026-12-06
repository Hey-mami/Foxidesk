// ─────────────────────────────────────────────────────────────────────────────
// SÖZLEŞME (genel API). Arayüz (FoxiDesk.Desktop) bu tiplere göre yazılır.
// Gövdeler "Core" ajanı tarafından doldurulacak; imzalar değiştirilmeden önce
// App tarafı da güncellenmeli. Bkz. docs/core-api.md
// ─────────────────────────────────────────────────────────────────────────────
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Net;

/// <param name="PinSpkiSha256Hex">Relay SPKI SHA-256, küçük harf hex (64 karakter).</param>
public sealed record RelayEndpoint(string Host, int Port, string PinSpkiSha256Hex);

public enum HostAgentStatus { Connecting, Online, Reconnecting, InSession, Stopped }

public sealed record SessionInfo(
    string SessionId,
    string PeerName,
    string PeerFingerprintHex,
    string SecurityCode,
    Permissions Permissions,
    DateTimeOffset StartedAt)
{
    /// <summary>S4-2: oturum katılımsız erişimle (onay penceresi olmadan) başladı. Bant yine gösterilir.</summary>
    public bool Unattended { get; init; }

    /// <summary>
    /// S6-3: katılımsız oturum domain kimliğiyle (Kerberos) açıldıysa doğrulanmış kullanıcı (<c>ALAN\kullanıcı</c>).
    /// Karşı tarafın beyanı değildir; bant bunu ad yerine gösterir. Diğer oturumlarda null.
    /// </summary>
    public string? DomainUser { get; init; }

    /// <summary>
    /// S5-4: izleyici cihazın 9 haneli ID'si — TLS'te doğrulanan anahtarından türetilir (<see cref="LanId.FromSpkiSha256"/>),
    /// karşı tarafın beyanı değildir (ad aksine taklit edilemez). Parmak izi geçersizse boş.
    /// </summary>
    public string PeerId
    {
        get
        {
            try { return LanId.FromSpkiSha256(Convert.FromHexString(PeerFingerprintHex)); }
            catch (Exception ex) when (ex is FormatException or ArgumentException) { return ""; }
        }
    }
}

public sealed class HostKeyChangedException(string targetId, string expectedHex, string actualHex)
    : Exception($"{targetId} kimliği değişti. Beklenen {expectedHex}, gelen {actualHex}.")
{
    public string TargetId { get; } = targetId;
    public string ExpectedHex { get; } = expectedHex;
    public string ActualHex { get; } = actualHex;
}

public sealed class RelayException(string code, string message) : Exception(message)
{
    /// <summary>
    /// docs/protocol.md'deki hata kodu (offline, rate_limited, timeout, version, ...) veya istemci kodları
    /// "pin", "unreachable", "io" (bkz. <see cref="RelayErrorCodes"/>).
    /// </summary>
    public string Code { get; } = code;
}

/// <summary>Core'un kendisinin ürettiği relay hata kodları (relay'in gönderdiği kodlar docs/protocol.md'de).</summary>
public static class RelayErrorCodes
{
    /// <summary>Relay sertifikası ayarlardaki SPKI pini ile eşleşmiyor.</summary>
    public const string Pin = "pin";
    /// <summary>Relay'e TCP bağlantısı kurulamadı: bağlantı reddedildi, sunucu/ağ erişilemez, DNS çözülemedi
    /// veya zaman aşımı TCP kurulmadan doldu.</summary>
    public const string Unreachable = "unreachable";
    /// <summary>TCP kuruldu ama relay zamanında yanıt vermedi.</summary>
    public const string Timeout = "timeout";
    /// <summary>Bağlantı kuruldu ama koptu, TLS kurulamadı veya relay beklenmeyen yanıt verdi.</summary>
    public const string Io = "io";
    /// <summary>Beklenmeyen (RelayException olmayan) hata; yalnızca <see cref="RelayError"/>'da görünür.</summary>
    public const string Error = "error";
}

/// <summary>
/// Host'un son başarısız relay kayıt denemesi (<see cref="HostAgent.LastError"/>, <see cref="HostAgent.ConnectionError"/>).
/// <paramref name="Message"/> Core'un sabit (içeriksiz) teknik mesajıdır; kullanıcıya <paramref name="Code"/>'a göre
/// yerelleştirilmiş metin gösterilmelidir.
/// </summary>
public sealed record RelayError(string Code, string Message, DateTimeOffset At);

public enum KnownHostResult { Unknown, Match, Mismatch }

/// <summary>TOFU: hedef ID → SPKI SHA-256 eşlemesi.</summary>
public interface IKnownHosts
{
    KnownHostResult Check(string targetId, byte[] spkiSha256, out byte[]? expected);
    void Trust(string targetId, byte[] spkiSha256);
}

/// <summary>
/// Hata avı 2: "Windows hesabımla bağlan" için host'un bildirdiği Kerberos hizmet adının (SPN, <c>HOST/pc03.corp…</c>)
/// TOFU sabitlemesi. ID/IP ile bağlanıldığında viewer SPN'i adla karşılaştıramaz; ilk başarılı karşılıklı doğrulamada
/// SPN bu depoya yazılır, sonraki bağlantılarda farklı SPN isteyen host'a bilet ÜRETİLMEZ (KrbRelay sınıfı saldırı).
/// <see cref="FileKnownHosts"/> bunu uygular; <see cref="IKnownHosts"/> bu arabirimi uygulamıyorsa ID ile domain
/// doğrulaması reddedilir (güvenli taraf).
/// </summary>
public interface IDomainSpnPins
{
    /// <summary>Anahtar (<see cref="IKnownHosts"/> ile aynı: relay'de ID, yerel ağda <c>lan:&lt;ID&gt;</c>) için sabit SPN; yoksa null.</summary>
    string? GetDomainSpn(string targetKey);

    /// <summary>SPN'i sabitler (yalnızca karşılıklı doğrulama tamamlandıktan sonra çağrılır).</summary>
    void PinDomainSpn(string targetKey, string spn);
}

public sealed record AuditEvent(
    DateTimeOffset Time,
    string Event,          // request | accept | reject | start | end | error
    string? PeerName,
    string? PeerFingerprintHex,
    Permissions? Permissions,
    TimeSpan? Duration,
    string? Detail)
{
    /// <summary>S5-4: olayın ait olduğu oturum (aynı anda birden fazla oturum olabilir); oturum dışı olaylarda null.</summary>
    public string? SessionId { get; init; }

    /// <summary>S6-3: domain kimliğiyle doğrulanan kullanıcı (<c>ALAN\kullanıcı</c>). Belirteç/şifre asla yazılmaz.</summary>
    public string? User { get; init; }

    /// <summary>S6-3: doğrulanan kullanıcının SID'i.</summary>
    public string? UserSid { get; init; }
}

public interface IAuditLog
{
    void Write(AuditEvent e);
}
