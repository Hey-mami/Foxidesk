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

    private const string IdEcPublicKey = "1.2.840.10045.2.1";
    /// <summary>DER: OBJECT IDENTIFIER 1.2.840.10045.3.1.7 (secp256r1 / NIST P-256).</summary>
    private static ReadOnlySpan<byte> P256CurveParams => [0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07];

    /// <summary>
    /// SHA-256(SPKI DER) hesaplar; anahtar tam olarak ECDSA P-256 (secp256r1, sıkıştırılmamış nokta) değilse null döner.
    /// Yalnızca anahtar boyutuna (256 bit) bakmak yetmez: brainpoolP256r1 ve secp256k1 de 256 bittir.
    /// </summary>
    public static byte[]? Sha256IfP256(X509Certificate cert)
    {
        X509Certificate2? owned = null;
        try
        {
            var c2 = cert as X509Certificate2
                ?? (owned = X509CertificateLoader.LoadCertificate(cert.GetRawCertData()));
            if (!IsP256(c2.PublicKey))
                return null;
            using var ec = c2.GetECDsaPublicKey();
            if (ec is null || ec.KeySize != 256)
                return null;
            return Sha256(c2);
        }
        catch (CryptographicException)
        {
            return null; // ayrıştırılamayan anahtar = kabul edilmez
        }
        finally
        {
            owned?.Dispose();
        }
    }

    internal static bool IsP256(PublicKey key) =>
        key.Oid.Value == IdEcPublicKey
        && key.EncodedParameters?.RawData is { } curve && curve.AsSpan().SequenceEqual(P256CurveParams)
        && key.EncodedKeyValue?.RawData is { Length: 65 } point && point[0] == 0x04;
}
