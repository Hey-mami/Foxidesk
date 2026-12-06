using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FoxiDesk.Core.Net;

/// <summary>
/// S6-3: iç TLS'in <c>tls-server-end-point</c> kanal bağı (RFC 5929 §4) — Kerberos/NTLM belirtecine gömülür.
/// Windows'ta (üretim) <see cref="SslStream"/>'in Schannel'dan aldığı değer kullanılır. .NET'in Unix uygulaması sunucu
/// tarafında yanlış sertifikayı (istemcininkini) özetlediği için Windows dışında sunucu tarafı değer burada, aynı
/// SEC_CHANNEL_BINDINGS düzeninde hesaplanır (yalnızca bir özet; kendi kriptomuz değil).
/// </summary>
internal static class EndpointBinding
{
    private const string Prefix = "tls-server-end-point:";
    private const int HeaderBytes = 32; // SEC_CHANNEL_BINDINGS: 8 × u32

    /// <summary>Viewer (TLS istemcisi) tarafı: karşı sunucunun sertifikasının bağı.</summary>
    public static ChannelBinding? ForClient(SslStream tls)
    {
        ArgumentNullException.ThrowIfNull(tls);
        return Query(tls);
    }

    /// <summary>Host (TLS sunucusu) tarafı: kendi sertifikasının bağı.</summary>
    public static ChannelBinding? ForServer(SslStream tls)
    {
        ArgumentNullException.ThrowIfNull(tls);
        if (OperatingSystem.IsWindows())
            return Query(tls);
        return tls.LocalCertificate is { } cert ? Create(cert) : null;
    }

    private static ChannelBinding? Query(SslStream tls)
    {
        try
        {
            return tls.TransportContext?.GetChannelBinding(ChannelBindingKind.Endpoint);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or PlatformNotSupportedException)
        {
            Diagnostics.CoreLog.Warn("channel binding unavailable", ex);
            return null;
        }
    }

    /// <summary>RFC 5929: sertifikanın imza özet algoritmasıyla (MD5/SHA-1 → SHA-256) DER özeti.</summary>
    internal static ChannelBinding Create(X509Certificate certificate)
    {
        using var cert = new X509Certificate2(certificate);
        byte[] der = cert.RawData;
        byte[] hash = cert.SignatureAlgorithm.Value switch
        {
            "1.2.840.10045.4.3.3" or "1.2.840.113549.1.1.12" => SHA384.HashData(der),
            "1.2.840.10045.4.3.4" or "1.2.840.113549.1.1.13" => SHA512.HashData(der),
            _ => SHA256.HashData(der),
        };
        byte[] app = [.. Encoding.ASCII.GetBytes(Prefix), .. hash];
        byte[] all = new byte[HeaderBytes + app.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(all.AsSpan(24), app.Length);  // cbApplicationDataLength
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(all.AsSpan(28), HeaderBytes); // dwApplicationDataOffset
        app.CopyTo(all, HeaderBytes);
        return new Buffer(all);
    }

    private sealed class Buffer : ChannelBinding
    {
        private readonly int _size;

        public Buffer(byte[] data) : base(true)
        {
            _size = data.Length;
            SetHandle(Marshal.AllocHGlobal(data.Length));
            Marshal.Copy(data, 0, handle, data.Length);
        }

        public override int Size => _size;

        protected override bool ReleaseHandle()
        {
            Marshal.FreeHGlobal(handle);
            return true;
        }
    }
}
