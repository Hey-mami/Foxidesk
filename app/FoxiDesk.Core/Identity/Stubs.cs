// GEÇİCİ GÖVDELER — bkz. docs/core-api.md
#pragma warning disable CA1822, IDE0060
using System.Security.Cryptography.X509Certificates;

namespace FoxiDesk.Core.Identity;

public sealed class SoftwareDeviceIdentity : IDeviceIdentity, IDisposable
{
    private SoftwareDeviceIdentity() { }
    public static SoftwareDeviceIdentity CreateEphemeral() => throw new NotImplementedException();
    public static SoftwareDeviceIdentity LoadOrCreate(string pfxPath) => throw new NotImplementedException();
    public X509Certificate2 Certificate => throw new NotImplementedException();
    public byte[] SubjectPublicKeyInfo => throw new NotImplementedException();
    public byte[] SpkiSha256 => throw new NotImplementedException();
    public byte[] Sign(ReadOnlySpan<byte> data) => throw new NotImplementedException();
    public void Dispose() { }
}

public static class SecurityCode
{
    public static string Compute(byte[] spkiA, byte[] spkiB) => throw new NotImplementedException();
}

public static class Hex
{
    public static string Lower(ReadOnlySpan<byte> b) => throw new NotImplementedException();
}
