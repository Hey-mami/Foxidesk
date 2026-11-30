using System.Security.Cryptography;
using FoxiDesk.Core;
using FoxiDesk.Core.Identity;

namespace FoxiDesk.Tests;

public sealed class IdentityTests
{
    [Fact]
    public void Hex_is_lowercase()
    {
        Assert.Equal("00ab10ff", Hex.Lower([0x00, 0xAB, 0x10, 0xFF]));
        Assert.Equal("", Hex.Lower([]));
    }

    [Fact]
    public void SecurityCode_matches_known_vectors()
    {
        var zeros = new byte[32];
        var ones = Enumerable.Repeat((byte)0xFF, 32).ToArray();
        Assert.Equal("422 312", SecurityCode.Compute(zeros, ones));
        var a = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var b = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        Assert.Equal("518 458", SecurityCode.Compute(a, b));
    }

    [Fact]
    public void SecurityCode_is_symmetric_and_formatted()
    {
        for (int i = 0; i < 50; i++)
        {
            var a = RandomNumberGenerator.GetBytes(32);
            var b = RandomNumberGenerator.GetBytes(32);
            string code = SecurityCode.Compute(a, b);
            Assert.Equal(code, SecurityCode.Compute(b, a));
            Assert.Matches("^[0-9]{3} [0-9]{3}$", code);
        }
    }

    [Fact]
    public void SecurityCode_rejects_wrong_length() =>
        Assert.Throws<ArgumentException>(() => SecurityCode.Compute(new byte[31], new byte[32]));

    [Fact]
    public void Ephemeral_identity_signs_verifiable_der_signatures()
    {
        using var id = SoftwareDeviceIdentity.CreateEphemeral();
        Assert.True(id.Certificate.HasPrivateKey);
        Assert.Contains(Brand.ProductName + " Device", id.Certificate.Subject, StringComparison.Ordinal);
        Assert.True(id.Certificate.NotAfter > DateTime.UtcNow.AddYears(9));
        Assert.Equal(SHA256.HashData(id.SubjectPublicKeyInfo), id.SpkiSha256);

        byte[] data = "foxidesk-register-v1"u8.ToArray();
        byte[] sig = id.Sign(data);
        Assert.Equal(0x30, sig[0]); // ASN.1 SEQUENCE
        using var pub = ECDsa.Create();
        pub.ImportSubjectPublicKeyInfo(id.SubjectPublicKeyInfo, out _);
        Assert.Equal(256, pub.KeySize);
        Assert.True(pub.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        data[0] ^= 1;
        Assert.False(pub.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public void LoadOrCreate_persists_the_same_key()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fd-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "sub", "device.pfx");
        try
        {
            byte[] first;
            using (var a = SoftwareDeviceIdentity.LoadOrCreate(path))
                first = a.SpkiSha256;
            Assert.True(File.Exists(path));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            using (var b = SoftwareDeviceIdentity.LoadOrCreate(path))
                Assert.Equal(first, b.SpkiSha256);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!)); // geçici dosya kalmadı
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void LoadOrCreate_does_not_overwrite_corrupt_file()
    {
        string path = Path.Combine(Path.GetTempPath(), "fd-test-" + Guid.NewGuid().ToString("N") + ".pfx");
        File.WriteAllBytes(path, [1, 2, 3]);
        try
        {
            Assert.ThrowsAny<CryptographicException>(() => SoftwareDeviceIdentity.LoadOrCreate(path));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
