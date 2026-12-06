using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Principal;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Windows.Identity;

/// <summary>
/// S6-3: host (servis, SYSTEM = bilgisayar hesabı) tarafı domain doğrulayıcı. .NET'in yerleşik
/// <see cref="NegotiateAuthentication"/>'ı (SSPI) kullanır; kendi kriptomuz yok (ADR-009).
/// <list type="bullet">
/// <item>SPN: <c>HOST/&lt;bilgisayar&gt;.&lt;dns soneki&gt;</c> — bilgisayar hesabının kendiliğinden kayıtlı adı.</item>
/// <item>Kanal bağı (iç TLS <c>tls-server-end-point</c>) verilir; viewer'ınki uymazsa SSPI reddeder (SEC_E_BAD_BINDINGS).</item>
/// <item>İstenen taklit düzeyi yalnızca "Identification": belirteçle teknisyen adına hiçbir şey yapılmaz, yalnızca
///   grupları okunur.</item>
/// <item>Üyelik <see cref="WindowsPrincipal.IsInRole(SecurityIdentifier)"/> (CheckTokenMembership): iç içe gruplar dahil,
///   yalnızca-reddetme SID'leri hariç.</item>
/// </list>
/// </summary>
public sealed class NegotiateDomainAuthenticator : IDomainAuthenticator
{
    /// <summary>Yalnızca testler: SPN (domain dışı CI koşucusunda DNS soneki yok).</summary>
    internal string? SpnOverride { get; init; }

    /// <summary>Yalnızca testler: NTLM ile döngü testi ("NTLM").</summary>
    internal string PackageOverride { get; init; } = DomainAuthPackages.Kerberos;

    public string Package => PackageOverride;

    public string? ServicePrincipalName => SpnOverride ?? ComputeSpn();

    /// <summary>Bilgisayarın DNS tam adından SPN; DNS soneki yoksa (domain üyesi değil) null.</summary>
    public static string? ComputeSpn()
    {
        var props = IPGlobalProperties.GetIPGlobalProperties();
        string host = props.HostName ?? "";
        string domain = (props.DomainName ?? "").TrimEnd('.');
        if (host.Length == 0 || domain.Length == 0)
            return null;
        string spn = DomainAuthPackages.SpnPrefix + (host + "." + domain).ToLowerInvariant();
        return DomainAuthPackages.IsValidSpn(spn) ? spn : null;
    }

    public IDomainAuthServerContext Begin(ChannelBinding? binding, string package)
    {
        ArgumentNullException.ThrowIfNull(binding); // kanal bağı olmadan asla
        if (package is not (DomainAuthPackages.Kerberos or DomainAuthPackages.Negotiate or DomainAuthPackages.Ntlm))
            throw new ArgumentException("Geçersiz paket.", nameof(package));
        string? spn = ServicePrincipalName;
        var options = new NegotiateAuthenticationServerOptions
        {
            Package = package,
            Credential = CredentialCache.DefaultNetworkCredentials,
            Binding = binding,
            RequiredProtectionLevel = ProtectionLevel.None,
            RequiredImpersonationLevel = TokenImpersonationLevel.Identification,
        };
        if (spn is not null)
        {
            // NTLM'de istemcinin hedeflediği ad da denetlensin (Kerberos'ta bilet zaten bu SPN'e şifreli).
            options.Policy = new ExtendedProtectionPolicy(PolicyEnforcement.Always, ProtectionScenario.TransportSelected,
                new ServiceNameCollection(new[] { spn }));
        }
        return new Context(new NegotiateAuthentication(options));
    }

    private sealed class Context(NegotiateAuthentication auth) : IDomainAuthServerContext
    {
        private WindowsIdentity? _identity;

        public DomainPrincipal? Principal { get; private set; }

        public DomainAuthStep Step(ReadOnlySpan<byte> incoming)
        {
            byte[]? output = auth.GetOutgoingBlob(incoming, out var status);
            switch (status)
            {
                case NegotiateAuthenticationStatusCode.ContinueNeeded:
                    return new DomainAuthStep(DomainAuthStatus.Continue, output);
                case NegotiateAuthenticationStatusCode.Completed:
                    if (auth.RemoteIdentity is not WindowsIdentity id)
                        return new DomainAuthStep(DomainAuthStatus.Failed, null, "no_identity");
                    _identity = id;
                    Principal = new DomainPrincipal(id.Name, id.User?.Value ?? "", auth.Package,
                        id.IsAnonymous || id.IsGuest || id.IsSystem);
                    return new DomainAuthStep(DomainAuthStatus.Completed, output);
                default:
                    return new DomainAuthStep(DomainAuthStatus.Failed, null, status.ToString());
            }
        }

        public bool IsMember(string groupSid)
        {
            if (_identity is null)
                return false;
            return new WindowsPrincipal(_identity).IsInRole(new SecurityIdentifier(groupSid));
        }

        public void Dispose()
        {
            _identity?.Dispose();
            auth.Dispose();
        }
    }
}
