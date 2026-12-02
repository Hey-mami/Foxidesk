using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FoxiDesk.Core;
using FoxiDesk.Core.Identity;

namespace FoxiDesk.Windows.Identity;

/// <summary>
/// Windows CNG anahtar deposunda kalıcı, dışa aktarılamaz ECDSA P-256 cihaz kimliği (ADR-002).
/// Kendinden imzalı sertifika açık hâliyle (.cer) önbelleğe alınır; anahtar değişirse yeniden üretilir.
/// Kalıcı anahtar kullanmak SslStream'in "No credentials are available" hatasını önler.
/// </summary>
public sealed class CngDeviceIdentity : IDeviceIdentity, IDisposable
{
    private static readonly CngProvider Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;

    private readonly CngKey _key;
    private readonly ECDsaCng _ecdsa;
    private readonly object _signLock = new();

    public X509Certificate2 Certificate { get; }
    public byte[] SubjectPublicKeyInfo { get; }
    public byte[] SpkiSha256 { get; }

    /// <summary>Anahtar adı (CNG kullanıcı deposunda).</summary>
    public static string KeyName => $"{Brand.ProductName}-Device";

    /// <summary>
    /// S4-2: servis kimliğinin anahtar adı (CNG makine deposu). Kullanıcı anahtarından AYRI bir addır: servis ile
    /// kullanıcı uygulaması farklı cihaz kimliklerine (farklı ID) sahiptir; kullanıcı, servisin anahtarını kullanamaz.
    /// Makine deposundaki anahtar dosyasının ACL'i oluşturan sürece (LocalSystem) ve Administrators'a aittir.
    /// </summary>
    public static string MachineKeyName => $"{Brand.ProductName}-ServiceDevice";

    /// <param name="certCachePath">Açık sertifikanın önbellek dosyası (ör. %AppData%\Ürün\device.cer).</param>
    /// <param name="machineKey">true: makine deposu, <see cref="MachineKeyName"/> (servis modu, SYSTEM/yönetici gerekir). Varsayılan: kullanıcı deposu.</param>
    public CngDeviceIdentity(string certCachePath, bool machineKey = false)
        : this(certCachePath, machineKey ? MachineKeyName : KeyName, machineKey)
    {
    }

    /// <summary>Servis kimliğinin makine anahtarını siler (kaldırmada "--purge"). Yoksa false.</summary>
    public static bool DeleteMachineKey() => DeleteKey(MachineKeyName, machineKey: true);

    internal static bool DeleteKey(string keyName, bool machineKey)
    {
        var opts = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
        if (!CngKey.Exists(keyName, Provider, opts))
            return false;
        using var key = CngKey.Open(keyName, Provider, opts);
        key.Delete();
        return true;
    }

    /// <summary>Testler için: gerçek cihaz anahtarına dokunmamak üzere farklı bir CNG anahtar adı.</summary>
    internal CngDeviceIdentity(string certCachePath, string keyName, bool machineKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(certCachePath);
        ArgumentException.ThrowIfNullOrEmpty(keyName);
        _key = OpenOrCreateKey(keyName, machineKey);
        if (_key.Algorithm != CngAlgorithm.ECDsaP256)
        {
            var alg = _key.Algorithm.Algorithm;
            _key.Dispose();
            throw new CryptographicException($"'{keyName}' anahtarı beklenmeyen algoritmada: {alg}.");
        }
        _ecdsa = new ECDsaCng(_key);

        var spki = _ecdsa.ExportSubjectPublicKeyInfo(); // açık anahtar dışa aktarımı politika ile engellenmez
        Certificate = LoadOrCreateCertificate(certCachePath, spki);
        SubjectPublicKeyInfo = Certificate.PublicKey.ExportSubjectPublicKeyInfo();
        SpkiSha256 = SHA256.HashData(SubjectPublicKeyInfo);
    }

    public byte[] Sign(ReadOnlySpan<byte> data)
    {
        lock (_signLock)
        {
            return _ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
    }

    private static CngKey OpenOrCreateKey(string keyName, bool machineKey)
    {
        var openOptions = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
        if (CngKey.Exists(keyName, Provider, openOptions))
            return CngKey.Open(keyName, Provider, openOptions);

        var p = new CngKeyCreationParameters
        {
            Provider = Provider,
            ExportPolicy = CngExportPolicies.None, // özel anahtar dışarı çıkarılamaz
            KeyCreationOptions = machineKey ? CngKeyCreationOptions.MachineKey : CngKeyCreationOptions.None,
            KeyUsage = CngKeyUsages.Signing,
        };
        return CngKey.Create(CngAlgorithm.ECDsaP256, keyName, p);
    }

    private X509Certificate2 LoadOrCreateCertificate(string path, byte[] spki)
    {
        try
        {
            if (File.Exists(path))
            {
                using var pub = X509CertificateLoader.LoadCertificateFromFile(path);
                var now = DateTime.Now;
                if (pub.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(spki)
                    && pub.NotAfter > now.AddDays(30) && pub.NotBefore <= now)
                {
                    return pub.CopyWithPrivateKey(_ecdsa);
                }
            }
        }
        catch (CryptographicException)
        {
            // Bozuk önbellek: yeniden üret.
        }

        var req = new CertificateRequest($"CN={Brand.ProductName} Device", _ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, created.Export(X509ContentType.Cert)); // yalnızca açık sertifika
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Önbellek yazılamazsa kimlik yine çalışır (sertifika her açılışta yeniden üretilir).
        }
        return created;
    }

    public void Dispose()
    {
        Certificate.Dispose();
        _ecdsa.Dispose();
        _key.Dispose();
    }
}
