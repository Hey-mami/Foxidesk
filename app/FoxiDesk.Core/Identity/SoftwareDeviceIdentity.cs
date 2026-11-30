using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FoxiDesk.Core.Identity;

/// <summary>
/// Yazılım anahtarlı cihaz kimliği (testler ve Windows dışı). ECDSA P-256, 10 yıllık kendinden imzalı sertifika.
/// Windows'ta kalıcı, dışa aktarılamaz CNG anahtarlı kimlik kullanılır (FoxiDesk.Windows).
/// </summary>
public sealed class SoftwareDeviceIdentity : IDeviceIdentity, IDisposable
{
    private readonly X509Certificate2 _cert;
    private readonly ECDsa _key;
    private readonly byte[] _spki;
    private readonly byte[] _spkiSha256;
    private readonly Lock _signLock = new();

    private SoftwareDeviceIdentity(X509Certificate2 cert)
    {
        var key = cert.GetECDsaPrivateKey();
        if (key is null || key.KeySize != 256)
        {
            key?.Dispose();
            cert.Dispose();
            throw new CryptographicException("Cihaz anahtarı ECDSA P-256 olmalı.");
        }
        _cert = cert;
        _key = key;
        _spki = Spki.Der(cert);
        _spkiSha256 = SHA256.HashData(_spki);
    }

    /// <summary>Bellekte yeni bir kimlik oluşturur (diske yazılmaz).</summary>
    public static SoftwareDeviceIdentity CreateEphemeral()
    {
        byte[] pfx = CreatePkcs12();
        try { return new SoftwareDeviceIdentity(LoadUsable(pfx)); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    /// <summary>
    /// <paramref name="pfxPath"/> varsa yükler, yoksa oluşturup PKCS#12 olarak kaydeder (Unix'te 0600).
    /// Bozuk/uyumsuz dosyanın üzerine sessizce yazılmaz: <see cref="CryptographicException"/> fırlatılır
    /// (kimlik değişirse karşı taraflarda TOFU uyarısı çıkar; bu kullanıcının bilgisi dışında olmamalı).
    /// </summary>
    public static SoftwareDeviceIdentity LoadOrCreate(string pfxPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(pfxPath);
        if (!File.Exists(pfxPath))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(pfxPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            byte[] pfx = CreatePkcs12();
            string tmp = pfxPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                WriteOwnerOnly(tmp, pfx);
                // overwrite:false → eşzamanlı başka bir oluşturucu kazandıysa onunkini kullanırız.
                try { File.Move(tmp, pfxPath, overwrite: false); }
                catch (IOException) when (File.Exists(pfxPath)) { }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        byte[] data = File.ReadAllBytes(pfxPath);
        try { return new SoftwareDeviceIdentity(LoadUsable(data)); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public X509Certificate2 Certificate => _cert;
    public byte[] SubjectPublicKeyInfo => (byte[])_spki.Clone();
    public byte[] SpkiSha256 => (byte[])_spkiSha256.Clone();

    public byte[] Sign(ReadOnlySpan<byte> data)
    {
        lock (_signLock)
            return _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    public void Dispose()
    {
        _key.Dispose();
        _cert.Dispose();
    }

    private static byte[] CreatePkcs12()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            new X500DistinguishedName("CN=" + Brand.ProductName + " Device"), ec, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return cert.Export(X509ContentType.Pkcs12);
    }

    /// <summary>
    /// PKCS#12'den yükler. Bellekteki geçici (ephemeral) anahtar yerine normal anahtar kümesi kullanılır:
    /// Windows SChannel geçici anahtarlarla "No credentials are available in the security package" hatası verir.
    /// </summary>
    private static X509Certificate2 LoadUsable(byte[] pfx)
    {
        var cert = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.DefaultKeySet);
        if (!cert.HasPrivateKey)
        {
            cert.Dispose();
            throw new CryptographicException("Kimlik dosyasında özel anahtar yok.");
        }
        return cert;
    }

    private static void WriteOwnerOnly(string path, byte[] data)
    {
        var opts = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
            opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        // Windows'ta dosya, kullanıcı profilindeki klasörün (ör. %AppData%) ACL'lerini devralır.
        using var fs = new FileStream(path, opts);
        fs.Write(data);
        fs.Flush(flushToDisk: true);
    }
}
