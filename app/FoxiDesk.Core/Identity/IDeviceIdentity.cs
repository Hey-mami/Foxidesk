using System.Security.Cryptography.X509Certificates;

namespace FoxiDesk.Core.Identity;

/// <summary>
/// Kalıcı cihaz kimliği (ECDSA P-256). Windows'ta CNG ile (dışa aktarılamaz anahtar),
/// testlerde/Linux'ta yazılım anahtarıyla uygulanır.
/// </summary>
public interface IDeviceIdentity
{
    /// <summary>Özel anahtarı içeren, kendinden imzalı sertifika (iç TLS için).</summary>
    X509Certificate2 Certificate { get; }
    /// <summary>SubjectPublicKeyInfo DER.</summary>
    byte[] SubjectPublicKeyInfo { get; }
    /// <summary>SHA-256(SPKI DER), 32 bayt.</summary>
    byte[] SpkiSha256 { get; }
    /// <summary>ECDSA P-256 + SHA-256, ASN.1 DER imza.</summary>
    byte[] Sign(ReadOnlySpan<byte> data);
}
