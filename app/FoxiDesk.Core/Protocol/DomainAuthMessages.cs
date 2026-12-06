using System.Text.Json;

namespace FoxiDesk.Core.Protocol;

/// <summary>S6-3: DOMAIN_AUTH_INFO (0x52) içeriği. <paramref name="Spn"/> <c>HOST/&lt;dns adı&gt;</c> biçimindedir.</summary>
internal sealed record DomainAuthInfo(string Spn, string Package);

/// <summary>
/// S6-3: domain kimliğiyle katılımsız erişim mesajları (docs/protocol.md §4.1.2). Belirteçlerin içeriği SSPI/GSSAPI'nin
/// işidir (kendi kriptomuz yok, ADR-009); burada yalnızca boyut ve biçim denetlenir. Ağdan gelen her yük düşmandır.
/// </summary>
internal static class DomainAuthMessages
{
    /// <summary>Protokolde izin verilen güvenlik paketi. v1: yalnızca Kerberos (NTLM bilinçli olarak yok, ADR-009).</summary>
    public const string Kerberos = "Kerberos";

    /// <summary>
    /// Kerberos alınamazsa NTLM'e düşülebilen SPNEGO. Yalnızca host'ta <c>DomainAuthAllowNtlm</c> ilkesi açıksa gönderilir;
    /// viewer de kendi ilkesi açık değilse reddeder.
    /// </summary>
    public const string Negotiate = "Negotiate";

    /// <summary>Test paketi: yalnızca Windows CI'da yerel hesapla döngü testi (üretim istemcisi asla kabul etmez).</summary>
    public const string Ntlm = "NTLM";

    public const string SpnPrefix = "HOST/";

    public static byte[] EncodeInfo(DomainAuthInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (!IsValidSpn(info.Spn))
            throw new ArgumentException("Geçersiz SPN.", nameof(info));
        if (info.Package is not (Kerberos or Negotiate or Ntlm))
            throw new ArgumentException("Geçersiz paket.", nameof(info));
        return JsonSerializer.SerializeToUtf8Bytes(new DomainAuthInfoDto { Spn = info.Spn, Pkg = info.Package },
            CoreJsonContext.Default.DomainAuthInfoDto);
    }

    public static DomainAuthInfo DecodeInfo(ReadOnlySpan<byte> p)
    {
        if (p.Length > 1024)
            throw new ProtocolException("DOMAIN_AUTH_INFO çok büyük.");
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.DomainAuthInfoDto);
        if (d.Spn is not { } spn || !IsValidSpn(spn))
            throw new ProtocolException("DOMAIN_AUTH_INFO.spn geçersiz.");
        if (d.Pkg is not (Kerberos or Negotiate or Ntlm))
            throw new ProtocolException("DOMAIN_AUTH_INFO.pkg geçersiz.");
        return new DomainAuthInfo(spn, d.Pkg);
    }

    /// <summary>Belirteç ham baytlardır (1..64 KiB). Boş veya büyük → protokol ihlali.</summary>
    public static byte[] DecodeToken(ReadOnlySpan<byte> p)
    {
        if (p.Length is 0 or > ProtocolLimits.MaxDomainAuthTokenBytes)
            throw new ProtocolException("DOMAIN_AUTH_TOKEN boyutu geçersiz.");
        return p.ToArray();
    }

    public static byte[] EncodeToken(ReadOnlySpan<byte> token)
    {
        if (token.Length is 0 or > ProtocolLimits.MaxDomainAuthTokenBytes)
            throw new ArgumentOutOfRangeException(nameof(token), "Belirteç boyutu geçersiz.");
        return token.ToArray();
    }

    /// <summary><c>HOST/</c> + geçerli DNS adı (<see cref="HostNames.IsValidDnsName"/>).</summary>
    public static bool IsValidSpn(string? spn) =>
        spn is not null && spn.Length <= ProtocolLimits.MaxSpnChars
        && spn.StartsWith(SpnPrefix, StringComparison.Ordinal)
        && HostNames.IsValidDnsName(spn.AsSpan(SpnPrefix.Length));
}

/// <summary>S6-3: güvenlik paketi adları ve SPN biçimi (platform katmanı için genel).</summary>
public static class DomainAuthPackages
{
    public const string Kerberos = DomainAuthMessages.Kerberos;
    public const string Negotiate = DomainAuthMessages.Negotiate;
    public const string Ntlm = DomainAuthMessages.Ntlm;
    public const string SpnPrefix = DomainAuthMessages.SpnPrefix;

    public static bool IsValidSpn(string? spn) => DomainAuthMessages.IsValidSpn(spn);
}

/// <summary>
/// S6-3/S6-4: bilgisayar adı doğrulaması (ağdan gelen ad düşmandır). Yalnızca ASCII harf, rakam, tire; etiket 1–63,
/// tireyle başlamaz/bitmez; ad en fazla 253 karakter, sonda nokta yok. Tamamı rakam ve noktadan oluşan ad (IP veya ID gibi
/// görünür, karıştırılır) reddedilir.
/// </summary>
public static class HostNames
{
    public const int MaxLabelChars = 63;
    public const int MaxDnsChars = 253;

    /// <summary>Tek etiketli bilgisayar adı (NetBIOS/DNS kısa adı; ör. <c>MUHASEBE-PC03</c>).</summary>
    public static bool IsValidComputerName(ReadOnlySpan<char> name) =>
        IsValidDnsName(name) && !name.Contains('.');

    /// <summary>Tek veya çok etiketli DNS adı (ör. <c>muhasebe-pc03.sirket.local</c>).</summary>
    public static bool IsValidDnsName(ReadOnlySpan<char> name)
    {
        if (name.Length is 0 or > MaxDnsChars)
            return false;
        bool allNumeric = true;
        int labelLen = 0;
        char prev = '.';
        foreach (char c in name)
        {
            if (c == '.')
            {
                if (labelLen == 0 || prev == '-')
                    return false;
                labelLen = 0;
            }
            else if (char.IsAsciiLetterOrDigit(c) || c == '-')
            {
                if (c == '-' && labelLen == 0)
                    return false;
                if (++labelLen > MaxLabelChars)
                    return false;
                if (!char.IsAsciiDigit(c))
                    allNumeric = false;
            }
            else
            {
                return false;
            }
            prev = c;
        }
        return labelLen > 0 && prev != '-' && !allNumeric;
    }
}
