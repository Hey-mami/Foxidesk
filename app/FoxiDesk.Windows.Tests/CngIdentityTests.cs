using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FoxiDesk.Windows.Identity;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// CNG cihaz kimliği (ADR-002): kalıcı, dışa aktarılamaz ECDSA P-256 anahtar. Gerçek cihaz anahtarına
/// dokunmamak için her test benzersiz bir anahtar adı kullanır ve sonunda anahtarı siler.
/// </summary>
public sealed class CngIdentityTests
{
    [WindowsFact]
    public void Cng_identity_is_persistent_signs_and_is_not_exportable()
    {
        using var scope = new TestCngKey();
        string certPath = Path.Combine(scope.Dir, "device.cer");

        byte[] firstHash;
        byte[] signature;
        byte[] data = "foxidesk-test-imza"u8.ToArray();
        using (var id = scope.Create(certPath))
        {
            Assert.True(id.Certificate.HasPrivateKey, "CNG kimlik sertifikası özel anahtarla eşleşmiş olmalı (iç TLS için gerekli).");
            Assert.Equal(32, id.SpkiSha256.Length);
            Assert.True(SHA256.HashData(id.SubjectPublicKeyInfo).AsSpan().SequenceEqual(id.SpkiSha256),
                "SpkiSha256, SubjectPublicKeyInfo'nun SHA-256 özeti olmalı.");
            Assert.True(id.Certificate.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(id.SubjectPublicKeyInfo),
                "Sertifikadaki açık anahtar, kimliğin SPKI'si ile aynı olmalı.");
            firstHash = id.SpkiSha256;

            signature = id.Sign(data);
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(id.SubjectPublicKeyInfo, out _);
            Assert.True(verifier.KeySize == 256, "Anahtar P-256 olmalı, boyut: " + verifier.KeySize);
            Assert.True(verifier.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence),
                "CNG imzası, SPKI açık anahtarıyla DER (Rfc3279) biçiminde doğrulanmalı.");
            byte[] tampered = [.. data, 0x01];
            Assert.False(verifier.VerifyData(tampered, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence),
                "Değiştirilmiş veri için imza doğrulanmamalı.");

            // Özel anahtar dışarı çıkarılamamalı (ExportPolicy = None).
            using var certKey = id.Certificate.GetECDsaPrivateKey();
            Assert.NotNull(certKey);
            Assert.ThrowsAny<CryptographicException>(() => certKey.ExportParameters(includePrivateParameters: true));
            Assert.ThrowsAny<CryptographicException>(() => certKey.ExportPkcs8PrivateKey());
        }

        using (var key = scope.Open())
        {
            Assert.True((key.ExportPolicy & (CngExportPolicies.AllowExport | CngExportPolicies.AllowPlaintextExport)) == 0,
                "CNG anahtarının dışa aktarma politikası kapalı olmalı, şu an: " + key.ExportPolicy);
            Assert.ThrowsAny<CryptographicException>(() => key.Export(CngKeyBlobFormat.EccPrivateBlob));
            Assert.Equal(CngAlgorithm.ECDsaP256, key.Algorithm);
        }

        // Önbellek dosyası yalnızca açık sertifika içermeli.
        Assert.True(File.Exists(certPath), "Açık sertifika önbelleğe yazılmalı: " + certPath);
        using (var cached = X509CertificateLoader.LoadCertificateFromFile(certPath))
            Assert.False(cached.HasPrivateKey, "Sertifika önbellek dosyasında özel anahtar olmamalı.");

        // Yeniden açınca (aynı önbellek) aynı kimlik.
        using (var again = scope.Create(certPath))
        {
            Assert.True(again.SpkiSha256.AsSpan().SequenceEqual(firstHash),
                "Aynı CNG anahtarı yeniden açılınca SPKI özeti değişmemeli (TOFU uyarısı çıkardı).");
            Assert.True(again.Certificate.HasPrivateKey, "Önbellekten yüklenen sertifika özel anahtara bağlanmalı.");
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(again.SubjectPublicKeyInfo, out _);
            Assert.True(verifier.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence),
                "İlk açılışta atılan imza, yeniden açılan kimliğin açık anahtarıyla doğrulanmalı.");
        }

        // Önbellek kaybolsa da (yeni sertifika üretilir) anahtar, dolayısıyla SPKI aynı kalmalı.
        using (var fresh = scope.Create(Path.Combine(scope.Dir, "other", "device.cer")))
        {
            Assert.True(fresh.SpkiSha256.AsSpan().SequenceEqual(firstHash),
                "Sertifika önbelleği olmadan da SPKI özeti aynı kalmalı (kimlik anahtardır, sertifika değil).");
        }
    }

    [WindowsFact]
    public void Two_cng_identities_with_different_key_names_are_distinct()
    {
        using var a = new TestCngKey();
        using var b = new TestCngKey();
        using var ia = a.Create(Path.Combine(a.Dir, "device.cer"));
        using var ib = b.Create(Path.Combine(b.Dir, "device.cer"));
        Assert.False(ia.SpkiSha256.AsSpan().SequenceEqual(ib.SpkiSha256),
            "Farklı anahtar adları farklı kimlikler üretmeli.");
    }
}

/// <summary>Benzersiz adlı test CNG anahtarı + geçici klasör; Dispose'da ikisini de siler.</summary>
internal sealed class TestCngKey : IDisposable
{
    public TestCngKey()
    {
        Name = "FoxiDeskTest-" + Guid.NewGuid().ToString("N");
        Dir = Directory.CreateTempSubdirectory("foxicng").FullName;
    }

    public string Name { get; }
    public string Dir { get; }

    public CngDeviceIdentity Create(string certPath) => new(certPath, Name, machineKey: false);

    public CngKey Open() => CngKey.Open(Name, CngProvider.MicrosoftSoftwareKeyStorageProvider);

    public void Dispose()
    {
        try
        {
            if (CngKey.Exists(Name, CngProvider.MicrosoftSoftwareKeyStorageProvider))
            {
                using var k = Open();
                k.Delete();
            }
        }
        catch (CryptographicException)
        {
            // Temizlik en iyi çabadır; test sonucunu değiştirmemeli.
        }
        try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
