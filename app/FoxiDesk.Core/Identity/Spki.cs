using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FoxiDesk.Core.Identity;

/// <summary>SubjectPublicKeyInfo yardımcıları.</summary>
internal static class Spki
{
    public static byte[] Der(X509Certificate2 cert) => cert.PublicKey.ExportSubjectPublicKeyInfo();

    public static byte[] Sha256(X509Certificate2 cert) => SHA256.HashData(Der(cert));

    /// <summary>SHA-256(SPKI DER) hesaplar.</summary>
    public static byte[] Sha256(X509Certificate cert)
    {
        if (cert is X509Certificate2 c2)
            return Sha256(c2);
        using var copy = X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
        return Sha256(copy);
    }

    /// <summary>SHA-256(SPKI DER) hesaplar; anahtar ECDSA P-256 değilse null döner.</summary>
    public static byte[]? Sha256IfP256(X509Certificate cert)
    {
        X509Certificate2? owned = null;
        try
        {
            var c2 = cert as X509Certificate2
                ?? (owned = X509CertificateLoader.LoadCertificate(cert.GetRawCertData()));
            using var ec = c2.GetECDsaPublicKey();
            if (ec is null || ec.KeySize != 256)
                return null;
            return Sha256(c2);
        }
        finally
        {
            owned?.Dispose();
        }
    }
}
