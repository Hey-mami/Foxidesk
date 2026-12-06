using System.Net;
using System.Net.Security;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Principal;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

/// <summary>
/// S6-3: "Windows hesabımla bağlan" istemcisi — .NET'in yerleşik <see cref="NegotiateAuthentication"/>'ı (Windows'ta SSPI)
/// ile oturum açmış kullanıcının domain kimliğinden Kerberos belirteci üretir. Kendi kriptomuz yok (ADR-001/009).
/// <list type="bullet">
/// <item>Yalnızca Kerberos: NTLM'e düşülmez (NTLM yanıtı kötü niyetli bir host'ta çevrimdışı kırılabilir/aktarılabilir).</item>
/// <item>Kanal bağı zorunlu (iç TLS <c>tls-server-end-point</c>): belirteç başka bir TLS bağlantısında kullanılamaz.</item>
/// <item>Karşılıklı doğrulama zorunlu: host'un gerçekten SPN'deki bilgisayar hesabı olduğu kanıtlanır.</item>
/// <item>Taklit düzeyi "Identification": host belirteçle teknisyen adına başka bir hizmete erişemez (yetki devri yok).</item>
/// </list>
/// Şifre istenmez ve hiçbir şey saklanmaz.
/// </summary>
public sealed class NegotiateDomainClient : IDomainAuthClient
{
    /// <summary>
    /// S6-3: teknisyen bilgisayarında <c>DomainAuthAllowNtlm</c> Grup İlkesi açıksa true verilir: host "Negotiate"
    /// isterse Kerberos alınamadığında NTLM'e düşülebilir. Varsayılan false: yalnızca Kerberos.
    /// </summary>
    public bool AllowNtlm { get; init; }

    /// <summary>Hata avı 2: HELLO <c>caps.domainNtlm</c> (bkz. <see cref="IDomainAuthClient.AcceptsNtlm"/>).</summary>
    public bool AcceptsNtlm => AllowNtlm || AllowNtlmForTesting;

    /// <summary>Yalnızca Windows CI testleri: NTLM'e izin ver (domain olmayan koşucu). Üretimde açılmaz.</summary>
    internal bool AllowNtlmForTesting { get; init; }

    /// <summary>Yalnızca testler: varsayılan (oturumdaki kullanıcının) kimlik bilgisi yerine.</summary>
    internal NetworkCredential? CredentialForTesting { get; init; }

    public IDomainAuthContext Begin(string servicePrincipalName, string package, ChannelBinding? binding)
    {
        if (!DomainAuthMessages.IsValidSpn(servicePrincipalName))
            throw new ArgumentException("Geçersiz SPN.", nameof(servicePrincipalName));
        bool ok = package == DomainAuthMessages.Kerberos
                  || (AllowNtlm && package == DomainAuthMessages.Negotiate)
                  || (AllowNtlmForTesting && package is DomainAuthMessages.Ntlm or DomainAuthMessages.Negotiate);
        if (!ok)
            throw new ArgumentException("Yalnızca Kerberos kabul edilir (NTLM ilkeyle kapalı).", nameof(package));
        ArgumentNullException.ThrowIfNull(binding);
        var auth = new NegotiateAuthentication(new NegotiateAuthenticationClientOptions
        {
            Package = package,
            TargetName = servicePrincipalName,
            Binding = binding,
            Credential = CredentialForTesting ?? CredentialCache.DefaultNetworkCredentials,
            RequireMutualAuthentication = true,
            RequiredProtectionLevel = ProtectionLevel.None,
            AllowedImpersonationLevel = TokenImpersonationLevel.Identification,
        });
        return new Context(auth, package);
    }

    private sealed class Context(NegotiateAuthentication auth, string package) : IDomainAuthContext
    {
        public DomainAuthStep Step(ReadOnlySpan<byte> incoming)
        {
            byte[]? output = auth.GetOutgoingBlob(incoming, out var status);
            switch (status)
            {
                case NegotiateAuthenticationStatusCode.ContinueNeeded:
                    return new DomainAuthStep(DomainAuthStatus.Continue, output);
                case NegotiateAuthenticationStatusCode.Completed:
                    // Kerberos'ta karşılıklı doğrulama şart (host'un AP-REP'i); paket değişmiş olamaz.
                    string used = auth.Package;
                    if (package != DomainAuthMessages.Negotiate ? used != package
                        : used is not (DomainAuthMessages.Kerberos or DomainAuthMessages.Ntlm))
                        return new DomainAuthStep(DomainAuthStatus.Failed, null, "package");
                    if (used == DomainAuthMessages.Kerberos && !auth.IsMutuallyAuthenticated)
                        return new DomainAuthStep(DomainAuthStatus.Failed, null, "no_mutual");
                    return new DomainAuthStep(DomainAuthStatus.Completed, output);
                default:
                    return new DomainAuthStep(DomainAuthStatus.Failed, null, status.ToString());
            }
        }

        public void Dispose() => auth.Dispose();
    }
}
