using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FoxiDesk.Core.Identity;

namespace FoxiDesk.Core.Net;

/// <summary>Kurulmuş iç TLS kanalı ve karşı tarafın kimliği.</summary>
internal sealed record SecureChannelResult(SslStream Stream, byte[] PeerSpkiSha256, string SecurityCode)
{
    public string PeerFingerprintHex => Hex.Lower(PeerSpkiSha256);
}

/// <summary>
/// Uçtan uca iç TLS (docs/protocol.md §3, ADR-001). Viewer = TLS istemcisi, host = TLS sunucusu.
/// İki taraf da cihaz sertifikası sunar; doğrulama zincirle değil SPKI SHA-256 ile yapılır.
/// EnabledSslProtocols bilerek verilmez: sürümü işletim sistemi seçer (en az TLS 1.2).
/// </summary>
internal static class SecureChannel
{
    public const string TargetHost = "foxidesk-peer";

    /// <summary>
    /// Viewer tarafı. Bilinen SPKI ile uyuşmazsa <see cref="HostKeyChangedException"/>; ilk kullanımda
    /// (TOFU) host anahtarı ancak TLS el sıkışması başarıyla bittikten sonra kaydedilir.
    /// </summary>
    public static Task<SecureChannelResult> AuthenticateAsViewerAsync(
        Stream relayStream, IDeviceIdentity identity, string targetId, IKnownHosts knownHosts, CancellationToken ct) =>
        AuthenticateAsViewerAsync(relayStream, identity, _ => (targetId, null), knownHosts, ct);

    /// <summary>
    /// <paramref name="resolve"/>: karşı tarafın SHA-256(SPKI) değerinden TOFU anahtarını bulur veya bağlantıyı
    /// reddeder (yerel ağ modu: türetilmiş ID ≠ aranan ID → <see cref="LanIdMismatchException"/>).
    /// </summary>
    public static async Task<SecureChannelResult> AuthenticateAsViewerAsync(
        Stream relayStream, IDeviceIdentity identity, Func<byte[], (string KnownHostsKey, Exception? Reject)> resolve,
        IKnownHosts knownHosts, CancellationToken ct)
    {
        var ssl = new SslStream(relayStream, leaveInnerStreamOpen: false);
        byte[]? peer = null;
        Exception? changed = null;
        string? knownKey = null;
        bool firstUse = false;
        var localCert = identity.Certificate;
        var opts = new SslClientAuthenticationOptions
        {
            TargetHost = TargetHost,
            ClientCertificates = new X509CertificateCollection { localCert },
            // Bazı platformlarda (SChannel) istemci sertifikası, sunucunun CA listesiyle eşleşmediği için
            // gönderilmeyebilir: seçimi açıkça yapıyoruz.
            LocalCertificateSelectionCallback = (_, _, _, _, _) => localCert,
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null)
                    return false;
                var hash = Spki.Sha256IfP256(cert);
                if (hash is null)
                    return false;
                var (targetId, reject) = resolve(hash);
                if (reject is not null)
                {
                    changed = reject;
                    return false;
                }
                knownKey = targetId;
                switch (knownHosts.Check(targetId, hash, out var expected))
                {
                    case KnownHostResult.Match:
                        break;
                    case KnownHostResult.Unknown:
                        firstUse = true;
                        break;
                    default:
                        changed = new HostKeyChangedException(
                            targetId, expected is null ? "" : Hex.Lower(expected), Hex.Lower(hash));
                        return false;
                }
                peer = hash;
                return true;
            },
        };
        TlsPolicy.Harden(opts);
        try
        {
            await ssl.AuthenticateAsClientAsync(opts, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            if (changed is not null)
                throw changed;
            throw new RelayException("tls", "Uçtan uca TLS kurulamadı.");
        }
        catch
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (peer is null || !MatchesRemoteCertificate(ssl, peer))
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw new RelayException("tls", "Karşı tarafın sertifikası alınamadı.");
        }
        // TOFU kaydı yalnızca el sıkışması başarıyla bittikten ve kullanılan sertifika doğrulandıktan sonra.
        if (firstUse && knownKey is not null)
            knownHosts.Trust(knownKey, peer);
        return new SecureChannelResult(ssl, peer, Identity.SecurityCode.Compute(identity.SpkiSha256, peer));
    }

    /// <summary>
    /// Host tarafı. Viewer sertifikası zorunludur (ECDSA P-256); kimliği kullanıcı onay penceresinde görür.
    /// </summary>
    public static async Task<SecureChannelResult> AuthenticateAsHostAsync(
        Stream relayStream, IDeviceIdentity identity, SslStreamCertificateContext serverContext, CancellationToken ct)
    {
        var ssl = new SslStream(relayStream, leaveInnerStreamOpen: false);
        byte[]? peer = null;
        var opts = new SslServerAuthenticationOptions
        {
            ServerCertificateContext = serverContext,
            ClientCertificateRequired = true,
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null)
                    return false;
                peer = Spki.Sha256IfP256(cert);
                return peer is not null;
            },
        };
        TlsPolicy.Harden(opts);
        try
        {
            await ssl.AuthenticateAsServerAsync(opts, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw new RelayException("tls", "Uçtan uca TLS kurulamadı.");
        }
        catch
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        if (peer is null || !MatchesRemoteCertificate(ssl, peer))
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw new RelayException("tls", "Viewer sertifikası alınamadı.");
        }
        return new SecureChannelResult(ssl, peer, Identity.SecurityCode.Compute(identity.SpkiSha256, peer));
    }

    /// <summary>
    /// Derinlemesine savunma: geri çağırmada görülen anahtar, el sıkışması bittikten sonra
    /// <see cref="SslStream.RemoteCertificate"/>'teki (gerçekten kullanılan) sertifikanınkiyle aynı olmalı.
    /// Güvenlik kodu ve TOFU yalnızca bu değerden hesaplanır.
    /// </summary>
    internal static bool MatchesRemoteCertificate(SslStream ssl, byte[] seen)
    {
        if (ssl.RemoteCertificate is not { } remote)
            return false;
        var actual = Spki.Sha256IfP256(remote);
        return actual is not null && CryptographicOperations.FixedTimeEquals(actual, seen);
    }

    public static SslStreamCertificateContext CreateServerContext(IDeviceIdentity identity) =>
        SslStreamCertificateContext.Create(identity.Certificate, null, offline: true);
}
