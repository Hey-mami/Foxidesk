using System.Security.Authentication.ExtendedProtection;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Service;

/// <summary>S6-3: <see cref="DomainUnattendedAccess.Admit"/> sonucu.</summary>
/// <param name="Detail">Reddedildiyse denetim kodu (ör. "domain_disabled"); kabulde "ok".</param>
public sealed record DomainAuthAdmission(bool Admitted, string Detail, string? ServicePrincipalName, string Package);

/// <summary>
/// S6-3: domain (AD) grubuyla katılımsız erişim kararı (docs/adr/009-domain-kimlik.md). Kurallar:
/// <list type="bullet">
/// <item>Varsayılan KAPALI; yalnızca Grup İlkesi veya yönetici ayarı açar; izinli grup yoksa erişim yok.</item>
/// <item>Yalnızca Kerberos; NTLM'e düşüş ancak <c>DomainAuthAllowNtlm</c> Grup İlkesi açıksa (varsayılan kapalı).
///   Anonim/misafir/sistem hesabı reddedilir.</item>
/// <item>Üyelik grup SID'iyle denetlenir (iç içe gruplar dahil; ad taklit edilemez). Çok geniş gruplar (Domain Users,
///   Everyone …) ilkede yazılsa bile yok sayılır.</item>
/// <item>İsteğe bağlı: viewer cihazı ayrıca katılımsız izin listesinde olmalı.</item>
/// <item>Hız sınırı: cihaz (viewer SPKI) başına bellek içi bekleme (3 hatadan sonra 1, 2, 4 … sn; 10 hatada 1 saat) ve
///   tüm cihazlar için dakikada en fazla <see cref="MaxAttemptsPerMinute"/> deneme. Şifre yolunun kilidinden ayrıdır:
///   biri diğerini kilitleyemez. SSPI'ye ancak bu denetimlerden sonra gidilir.</item>
/// <item>Denetim kaydına kullanıcı adı + SID yazılır; belirteç asla.</item>
/// </list>
/// </summary>
public sealed class DomainUnattendedAccess
{
    public const int FreeAttempts = 3;
    public const int LockAfterFailures = 10;
    public static readonly TimeSpan LockDuration = TimeSpan.FromHours(1);
    public const int MaxAttemptsPerMinute = 30;
    public const int MaxTrackedDevices = 1024;

    private readonly IDomainAuthenticator _authenticator;
    private readonly Func<DomainAuthPolicy> _policy;
    private readonly Func<byte[], bool>? _isKnownDevice;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<DeviceState>> _devices = new(StringComparer.Ordinal);
    private readonly LinkedList<DeviceState> _lru = new();
    private readonly Queue<DateTimeOffset> _recent = new();

    /// <param name="policy">Her denemede okunur (ilke/ayar değişince servis yeniden başlatılmadan geçerli olur).</param>
    /// <param name="isKnownDevice">Viewer SPKI katılımsız izin listesinde mi (<see cref="DomainAuthPolicy.RequireKnownDevice"/> için).</param>
    public DomainUnattendedAccess(IDomainAuthenticator authenticator, Func<DomainAuthPolicy> policy,
        Func<byte[], bool>? isKnownDevice = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(authenticator);
        ArgumentNullException.ThrowIfNull(policy);
        _authenticator = authenticator;
        _policy = policy;
        _isKnownDevice = isKnownDevice;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Yalnızca testler: NTLM'i kabul et (Windows CI'da domain yok). Üretimde hiçbir yoldan açılmaz.</summary>
    internal bool AllowNtlmForTesting { get; init; }

    /// <summary>Katılımsız erişim izinleri (şifre yoluyla aynı: dosya aktarımı yok).</summary>
    public static Permissions GrantedPermissions => UnattendedAccess.GrantedPermissions;

    /// <summary>Etkin kural (ilke okunamazsa kapalı).</summary>
    public DomainAuthPolicy CurrentPolicy()
    {
        try { return _policy(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Diagnostics.CoreLog.Warn("domain auth policy unreadable", ex);
            return DomainAuthPolicy.Disabled;
        }
    }

    /// <summary>
    /// SSPI'ye gitmeden önceki denetimler: açık mı, grup var mı, bilgisayar domain üyesi mi (SPN), cihaz izinli mi
    /// (gerekiyorsa), bu cihaz beklemede/kilitli mi, genel hız sınırı. Kabul edilen her deneme hız penceresine sayılır.
    /// </summary>
    public DomainAuthAdmission Admit(byte[] viewerSpkiSha256) => Admit(viewerSpkiSha256, viewerAcceptsNtlm: true);

    /// <summary>
    /// Hata avı 2: <paramref name="viewerAcceptsNtlm"/> false ise (viewer HELLO'da <c>caps.domainNtlm</c> demedi) host'un
    /// NTLM ilkesi açık olsa da paket <c>Kerberos</c> kalır — NTLM'e izni olmayan viewer Negotiate'i reddedip Kerberos'u
    /// da kaybetmesin. NTLM yalnızca iki uç da açıkça izin verdiğinde.
    /// </summary>
    public DomainAuthAdmission Admit(byte[] viewerSpkiSha256, bool viewerAcceptsNtlm)
    {
        ArgumentNullException.ThrowIfNull(viewerSpkiSha256);
        var policy = CurrentPolicy();
        string package = _authenticator.Package;
        if (!policy.Enabled)
            return Deny("domain_disabled");
        string? spn;
        try { spn = _authenticator.ServicePrincipalName; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.CoreLog.Warn("domain auth: spn unavailable", ex);
            spn = null;
        }
        if (spn is null || !DomainAuthMessages.IsValidSpn(spn))
            return Deny("domain_not_joined");
        if (package != DomainAuthMessages.Kerberos && !(AllowNtlmForTesting && package == DomainAuthMessages.Ntlm))
            return Deny("domain_pkg");
        // NTLM'e düşüş yalnızca Grup İlkesi açıkça izin verdiyse (varsayılan: yalnızca Kerberos).
        if (policy.AllowNtlm && viewerAcceptsNtlm && package == DomainAuthMessages.Kerberos)
            package = DomainAuthMessages.Negotiate;
        if (policy.RequireKnownDevice && _isKnownDevice?.Invoke(viewerSpkiSha256) != true)
        {
            RecordFailure(viewerSpkiSha256);
            return Deny("domain_unknown_device");
        }
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (Find(viewerSpkiSha256) is { } d)
            {
                if (d.LockedUntil is { } until)
                {
                    if (now < until)
                        return Deny("domain_locked");
                    d.LockedUntil = null;
                    d.Failures = 0;
                    d.LastFailure = null;
                }
                if (RetryAfter(d, now) > TimeSpan.Zero)
                    return Deny("domain_backoff");
            }
            while (_recent.Count > 0 && now - _recent.Peek() >= TimeSpan.FromMinutes(1))
                _recent.Dequeue();
            if (_recent.Count >= MaxAttemptsPerMinute)
                return Deny("domain_rate");
            _recent.Enqueue(now);
        }
        return new DomainAuthAdmission(true, "ok", spn, package);

        DomainAuthAdmission Deny(string detail) => new(false, detail, null, package);
    }

    /// <summary>Alışverişi başlatır (bkz. <see cref="IDomainAuthenticator.Begin"/>); paket <see cref="Admit"/>'in verdiğidir.</summary>
    public IDomainAuthServerContext Begin(ChannelBinding? binding, string package) => _authenticator.Begin(binding, package);

    /// <summary>
    /// Tamamlanan alışverişten karar: paket Kerberos, hesap anonim/misafir değil, izinli gruplardan birinin üyesi.
    /// Başarısızlık cihaz sayacını artırır; başarı sıfırlar.
    /// </summary>
    public UnattendedDecision Complete(byte[] viewerSpkiSha256, IDomainAuthServerContext context)
    {
        ArgumentNullException.ThrowIfNull(viewerSpkiSha256);
        ArgumentNullException.ThrowIfNull(context);
        var principal = context.Principal;
        if (principal is null)
            return Fail("domain_incomplete", null);
        string user = TextSanitizer.DisplayName(principal.UserName, 256);
        string? sid = DomainSids.IsValid(principal.UserSid) ? principal.UserSid.ToUpperInvariant() : null;
        var policy = CurrentPolicy(); // alışveriş sırasında ilke kapatıldıysa yine reddedilir
        if (principal.Package != DomainAuthMessages.Kerberos
            && !((AllowNtlmForTesting || policy.AllowNtlm) && principal.Package == DomainAuthMessages.Ntlm))
            return Fail("domain_pkg", principal);
        if (principal.IsAnonymousOrGuest || sid is null)
            return Fail("domain_anonymous", principal);
        if (!policy.Enabled)
            return Fail("domain_disabled", principal);
        bool member = false;
        foreach (var g in policy.AllowedGroupSids)
        {
            try { member |= context.IsMember(g); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Diagnostics.CoreLog.Warn("domain auth: membership check failed", ex);
            }
        }
        if (!member)
            return Fail("domain_not_member", principal);
        Forget(viewerSpkiSha256);
        return new UnattendedDecision(UnattendedOutcome.Granted, GrantedPermissions, "domain")
        {
            User = user,
            UserSid = sid,
        };

        UnattendedDecision Fail(string detail, DomainPrincipal? p)
        {
            RecordFailure(viewerSpkiSha256);
            return new UnattendedDecision(UnattendedOutcome.Denied, Permissions.None, detail)
            {
                User = p is null ? null : TextSanitizer.DisplayName(p.UserName, 256),
                UserSid = p is not null && DomainSids.IsValid(p.UserSid) ? p.UserSid.ToUpperInvariant() : null,
            };
        }
    }

    /// <summary>Başarısız deneme (geçersiz belirteç, kanal bağı uyuşmazlığı, üye değil …): cihazın bekleme sayacı.</summary>
    public void RecordFailure(byte[] viewerSpkiSha256)
    {
        ArgumentNullException.ThrowIfNull(viewerSpkiSha256);
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            var d = Find(viewerSpkiSha256) ?? Add(viewerSpkiSha256);
            d.Failures = d.Failures == int.MaxValue ? int.MaxValue : d.Failures + 1;
            d.LastFailure = now;
            if (d.Failures >= LockAfterFailures)
                d.LockedUntil = now + LockDuration;
        }
    }

    /// <summary>Test/tanılama: cihazın başarısız deneme sayısı.</summary>
    internal int Failures(byte[] spki)
    {
        lock (_lock)
            return Find(spki)?.Failures ?? 0;
    }

    internal int TrackedDevices
    {
        get { lock (_lock) return _devices.Count; }
    }

    private static TimeSpan RetryAfter(DeviceState d, DateTimeOffset now)
    {
        if (d.Failures < FreeAttempts || d.LastFailure is not { } last)
            return TimeSpan.Zero;
        int exp = Math.Min(d.Failures - FreeAttempts, 20);
        var next = last + TimeSpan.FromSeconds(1 << exp);
        return next > now ? next - now : TimeSpan.Zero;
    }

    // _lock altında.
    private DeviceState? Find(byte[] spki)
    {
        if (!_devices.TryGetValue(Convert.ToHexString(spki), out var node))
            return null;
        _lru.Remove(node);
        _lru.AddFirst(node);
        return node.Value;
    }

    // _lock altında.
    private DeviceState Add(byte[] spki)
    {
        if (_devices.Count >= MaxTrackedDevices && _lru.Last is { } oldest)
        {
            _lru.RemoveLast();
            _devices.Remove(oldest.Value.Key);
        }
        var state = new DeviceState(Convert.ToHexString(spki));
        _devices[state.Key] = _lru.AddFirst(state);
        return state;
    }

    private void Forget(byte[] spki)
    {
        lock (_lock)
        {
            if (_devices.Remove(Convert.ToHexString(spki), out var node))
                _lru.Remove(node);
        }
    }

    private sealed class DeviceState(string key)
    {
        public string Key { get; } = key;
        public int Failures { get; set; }
        public DateTimeOffset? LastFailure { get; set; }
        public DateTimeOffset? LockedUntil { get; set; }
    }
}
