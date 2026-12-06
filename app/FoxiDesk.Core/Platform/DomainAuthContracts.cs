// S6-3: domain (Active Directory) kimliğiyle katılımsız erişim — platform sözleşmeleri. Bkz. docs/adr/009-domain-kimlik.md,
// docs/protocol.md §4.1.2. Gerçek uygulamalar Windows SSPI'dir (NegotiateAuthentication); Linux CI sahtelerle test eder.
using System.Security.Authentication.ExtendedProtection;

namespace FoxiDesk.Core.Platform;

public enum DomainAuthStatus
{
    /// <summary>Karşı tarafa <see cref="DomainAuthStep.Output"/> gönderilip yanıt beklenmeli.</summary>
    Continue,
    /// <summary>Kimlik doğrulama bitti (varsa son belirteç yine gönderilmeli).</summary>
    Completed,
    /// <summary>Başarısız: belirteç geçersiz, kanal bağı uymuyor, kimlik bilgisi yok … (ayrıntı <see cref="DomainAuthStep.Error"/>).</summary>
    Failed,
}

/// <param name="Output">Karşı tarafa gönderilecek belirteç (yoksa null).</param>
/// <param name="Error">Başarısızlıkta kısa, içeriksiz kod (ör. "bad_binding", "unknown_credentials"); loglanabilir.</param>
public sealed record DomainAuthStep(DomainAuthStatus Status, byte[]? Output, string? Error = null);

/// <summary>
/// S6-3: doğrulanmış domain kullanıcısı. Belirteç/şifre İÇERMEZ (loglanabilir alanlar).
/// </summary>
/// <param name="UserName">ALAN\kullanıcı.</param>
/// <param name="UserSid">Kullanıcının SID'i (S-1-5-21-…).</param>
/// <param name="Package">Fiilen kullanılan güvenlik paketi ("Kerberos"; yalnızca testlerde "NTLM").</param>
/// <param name="IsAnonymousOrGuest">Anonim, misafir veya sistem hesabı: her zaman reddedilir.</param>
public sealed record DomainPrincipal(string UserName, string UserSid, string Package, bool IsAnonymousOrGuest);

/// <summary>Bir kimlik doğrulama alışverişinin bir ucu. İş parçacığı güvenli değildir; tek görevden kullanılır.</summary>
public interface IDomainAuthContext : IDisposable
{
    /// <summary>
    /// Karşı taraftan gelen belirteci işler (istemcinin ilk çağrısında boş) ve gönderilecek belirteci döner.
    /// Ağ/etki alanı denetleyicisine gidebilir (engelleyici); okuma döngüsünden değil ayrı görevden çağrılır.
    /// </summary>
    DomainAuthStep Step(ReadOnlySpan<byte> incoming);
}

/// <summary>Host (sunucu) tarafı alışverişi: tamamlanınca kimlik ve grup üyeliği sorgulanabilir.</summary>
public interface IDomainAuthServerContext : IDomainAuthContext
{
    /// <summary>Tamamlandıysa doğrulanan kullanıcı; aksi hâlde null.</summary>
    DomainPrincipal? Principal { get; }

    /// <summary>
    /// Doğrulanan kullanıcının belirteci bu grubu (SID) içeriyor mu. İç içe gruplar (PAC'te genişletilmiş) dahil; yalnızca
    /// reddetme amaçlı (deny-only) SID'ler üye sayılmaz (Windows: CheckTokenMembership). Tamamlanmadıysa false.
    /// </summary>
    bool IsMember(string groupSid);
}

/// <summary>
/// S6-3: host tarafı domain doğrulayıcı (Windows: SYSTEM = bilgisayar hesabı, Kerberos SPN <c>HOST/&lt;fqdn&gt;</c>).
/// </summary>
public interface IDomainAuthenticator
{
    /// <summary>Viewer'ın bilet isteyeceği hizmet adı (<c>HOST/pc03.sirket.local</c>). Bilgisayar domain üyesi değilse null.</summary>
    string? ServicePrincipalName { get; }

    /// <summary>Varsayılan paket: üretimde "Kerberos" (ilke NTLM'e izin verirse çağıran "Negotiate" ister).</summary>
    string Package { get; }

    /// <summary>
    /// Yeni alışveriş başlatır. <paramref name="binding"/>: iç TLS'in <c>tls-server-end-point</c> kanal bağı — viewer'ın
    /// belirtecindeki bağ bununla eşleşmezse (arada başka bir TLS ucu varsa) doğrulama başarısız olur.
    /// </summary>
    /// <param name="package">"Kerberos" (varsayılan) veya ilke izin verdiyse "Negotiate".</param>
    IDomainAuthServerContext Begin(ChannelBinding? binding, string package);
}

/// <summary>
/// S6-3: viewer tarafı — oturum açmış kullanıcının Windows (domain) kimlik bilgisiyle Kerberos belirteci üretir; şifre
/// yazılmaz ve saklanmaz. Karşılıklı doğrulama zorunlu, host'a yalnızca "tanımlama" düzeyi (taklit/aktarma yok) verilir.
/// </summary>
public interface IDomainAuthClient
{
    /// <summary>
    /// Alışveriş başlatır. Paket "Kerberos" değilse (veya yerel ilke NTLM'e izin vermiyorken "Negotiate" ise) ya da SPN
    /// geçersizse <see cref="ArgumentException"/>.
    /// </summary>
    IDomainAuthContext Begin(string servicePrincipalName, string package, ChannelBinding? binding);

    /// <summary>
    /// Hata avı 2: bu istemci host'un <c>Negotiate</c> (NTLM'e düşebilen) isteğini kabul eder mi (teknisyen bilgisayarının
    /// <c>DomainAuthAllowNtlm</c> ilkesi). HELLO'da <c>caps.domainNtlm</c> olarak bildirilir; false ise host Kerberos ister.
    /// </summary>
    bool AcceptsNtlm => false;
}
