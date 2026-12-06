using System.Globalization;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S6-3/S6-4: Grup İlkesi ile kilitlenen ayarlar (Windows: <c>HKLM\Software\Policies\&lt;Ürün&gt;</c>; anahtar adları
/// docs/kurumsal-dagitim.md). Her alan null = "ilke yapılandırılmamış" (yerel ayar / güvenli varsayılan geçerli).
/// S6-2'nin ADMX okuyucusu birleştirilirken bu kayıt genişletilir; değer adları aynı kalmalıdır.
/// </summary>
public sealed record ManagedPolicy
{
    public static readonly ManagedPolicy None = new();

    /// <summary><c>DomainAuthEnabled</c> (DWORD): 1 = domain grubuyla katılımsız erişim açık, 0 = kapalı (yerel ayarı ezer).</summary>
    public bool? DomainAuthEnabled { get; init; }

    /// <summary><c>DomainAuthGroups</c> (REG_MULTI_SZ): izinli grupların SID'leri (adlar okuyucuda SID'e çevrilir).</summary>
    public IReadOnlyList<string>? DomainAuthGroups { get; init; }

    /// <summary><c>DomainAuthRequireKnownDevice</c> (DWORD): 1 = viewer cihazı ayrıca izin listesinde olmalı.</summary>
    public bool? DomainAuthRequireKnownDevice { get; init; }

    /// <summary>
    /// <c>DomainAuthAllowNtlm</c> (DWORD): 1 = Kerberos alınamazsa NTLM'e düşülebilir (Negotiate). Varsayılan KAPALI: yalnızca
    /// Kerberos (ADR-009). Host'ta ve teknisyen bilgisayarında ayrı ayrı açılmalıdır.
    /// </summary>
    public bool? DomainAuthAllowNtlm { get; init; }

    /// <summary><c>LanAnnounceComputerName</c> (DWORD): 1 = yerel ağ duyurusunda bilgisayar adı yayınlanır (varsayılan kapalı, W-6).</summary>
    public bool? LanAnnounceComputerName { get; init; }

    /// <summary><c>EventLogEnabled</c> (DWORD): 0 = Windows Olay Günlüğü'ne denetim kaydı yazılmaz (varsayılan açık).</summary>
    public bool? EventLogEnabled { get; init; }

    /// <summary>Yerel ağ duyurusunda ad yayını etkin mi (yalnızca ilke açabilir).</summary>
    public bool AnnounceComputerName => LanAnnounceComputerName == true;

    /// <summary>Olay Günlüğü'ne yazılsın mı (ilke kapatmadıkça evet).</summary>
    public bool WriteEventLog => EventLogEnabled != false;
}

/// <summary>S6-3/S6-4: ilke kaynağı (Windows: kayıt defteri; testler: sahte). Hata durumunda <see cref="ManagedPolicy.None"/> dönmeli.</summary>
public interface IManagedPolicySource
{
    ManagedPolicy Read();
}

/// <summary>S6-3: etkin domain erişim kuralı (ilke + yerel ayar birleşimi).</summary>
/// <param name="AllowedGroupSids">Büyük harfli, geçerli ve "çok geniş" olmayan grup SID'leri.</param>
/// <param name="AllowNtlm">Yalnızca Grup İlkesi açabilir (yerel ayarda yok); varsayılan false = yalnızca Kerberos.</param>
public sealed record DomainAuthPolicy(bool Enabled, IReadOnlyList<string> AllowedGroupSids, bool RequireKnownDevice, bool ByPolicy,
    bool AllowNtlm = false)
{
    public static readonly DomainAuthPolicy Disabled = new(false, [], false, false);

    /// <summary>
    /// İlke yapılandırıldıysa ilke kazanır (0 = kapalı; yerel ayar açamaz). Grup listesi: ilkede varsa ilkeninki, yoksa
    /// yerel ayarınki. Geçersiz veya <see cref="DomainSids.IsTooBroad"/> SID'ler atılır; liste boşsa erişim yoktur.
    /// </summary>
    public static DomainAuthPolicy Effective(ServiceConfig config, ManagedPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(policy);
        var local = config.DomainAuth ?? new DomainAuthSettings();
        bool byPolicy = policy.DomainAuthEnabled is not null || policy.DomainAuthGroups is not null;
        bool enabled = policy.DomainAuthEnabled ?? local.Enabled;
        IEnumerable<string> groups = policy.DomainAuthGroups ?? (IEnumerable<string>)local.AllowedGroups.Select(g => g.Sid);
        var sids = groups.Where(DomainSids.IsValid).Select(s => s.ToUpperInvariant())
            .Where(s => !DomainSids.IsTooBroad(s)).Distinct(StringComparer.Ordinal).Take(DomainSids.MaxAllowedGroups).ToList();
        bool knownDevice = policy.DomainAuthRequireKnownDevice ?? local.RequireKnownDevice;
        return new DomainAuthPolicy(enabled && sids.Count > 0, sids, knownDevice, byPolicy, policy.DomainAuthAllowNtlm == true);
    }
}

/// <summary>S6-3: SID metni doğrulaması (kendi ayrıştırıcımız: Core platformdan bağımsız; Windows tarafı ayrıca SecurityIdentifier kullanır).</summary>
public static class DomainSids
{
    public const int MaxAllowedGroups = 32;
    private const int MaxSubAuthorities = 15;

    /// <summary><c>S-1-&lt;yetki&gt;-&lt;alt yetki&gt;…</c>; 1–15 alt yetki, her biri 32 bit; en fazla 184 karakter.</summary>
    public static bool IsValid(string? sid)
    {
        if (sid is null || sid.Length is < 5 or > 184)
            return false;
        if (!sid.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
            return false;
        var parts = sid[4..].Split('-');
        if (parts.Length < 2 || parts.Length > MaxSubAuthorities + 1)
            return false;
        if (!ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ulong auth) || auth > 0xFFFF_FFFF_FFFF)
            return false;
        for (int i = 1; i < parts.Length; i++)
        {
            if (parts[i].Length is 0 or > 10 || !uint.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return false;
        }
        return parts.All(p => p.Length > 0 && (p.Length == 1 || p[0] != '0'));
    }

    /// <summary>
    /// İzinli grup olarak kabul edilmeyen SID'ler: domain grubu olmayan her şey (yalnızca <c>S-1-5-21-a-b-c-RID</c> kabul
    /// edilir; Everyone, Authenticated Users, yerel BUILTIN grupları vb. dışarıda kalır) ve herkesi kapsayan domain grupları
    /// (Domain Users 513, Domain Guests 514, Domain Computers 515, Domain Controllers 516, RODC 521/522, Enterprise RODC 498).
    /// </summary>
    public static bool IsTooBroad(string sid)
    {
        if (!IsValid(sid))
            return true;
        var parts = sid.ToUpperInvariant().Split('-');
        // S, 1, 5, 21, a, b, c, RID
        if (parts.Length != 8 || parts[2] != "5" || parts[3] != "21")
            return true;
        uint rid = uint.Parse(parts[7], CultureInfo.InvariantCulture);
        return rid is 498 or 513 or 514 or 515 or 516 or 521 or 522;
    }
}
