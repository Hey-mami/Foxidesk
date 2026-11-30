using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace FoxiDesk.Core.Net;

/// <summary>
/// Dış (relay) ve iç (uçtan uca) TLS için ortak sertlik ayarları.
/// Doğrulama zincirle değil SPKI SHA-256 ile yapılır; ama SslStream geri çağırmadan ÖNCE yine de zincir kurar.
/// Varsayılan zincir politikası, karşı tarafın sertifikasındaki AIA (caIssuers) adresinden "eksik CA"yı
/// indirmeye çalışır: herhangi bir viewer, onay penceresi açılmadan host'a kendi seçtiği bir adrese HTTP
/// isteği yaptırabilir (host'un gerçek IP'si sızar, iç ağa istek atılır). Bu yüzden:
/// <list type="bullet">
/// <item>Sertifika indirme kapalı, iptal denetimi kapalı (ağ erişimi yok).</item>
/// <item>Sistem güven deposu kullanılmaz (boş özel kök deposu): zincir sonucu zaten yok sayılıyor.</item>
/// <item>TLS yeniden anlaşma (renegotiation) ve oturum devamı (resumption) kapalı: her bağlantı karşı tarafın
/// sertifikasını yeniden sunar ve geri çağırma her seferinde gerçek sertifikayı görür.</item>
/// </list>
/// </summary>
internal static class TlsPolicy
{
    /// <summary>Ağ erişimi olmayan, sistem deposuna bakmayan zincir politikası (her çağrıda yeni nesne).</summary>
    public static X509ChainPolicy OfflineChainPolicy() => new()
    {
        DisableCertificateDownloads = true,
        RevocationMode = X509RevocationMode.NoCheck,
        TrustMode = X509ChainTrustMode.CustomRootTrust,
        VerificationFlags = X509VerificationFlags.AllFlags,
    };

    public static void Harden(SslClientAuthenticationOptions o)
    {
        o.CertificateChainPolicy = OfflineChainPolicy();
        o.CertificateRevocationCheckMode = X509RevocationMode.NoCheck;
        o.AllowRenegotiation = false;
        o.AllowTlsResume = false;
    }

    public static void Harden(SslServerAuthenticationOptions o)
    {
        o.CertificateChainPolicy = OfflineChainPolicy();
        o.CertificateRevocationCheckMode = X509RevocationMode.NoCheck;
        o.AllowRenegotiation = false;
        o.AllowTlsResume = false;
    }
}
