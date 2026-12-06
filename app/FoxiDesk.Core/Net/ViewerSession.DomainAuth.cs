using System.Net.Security;
using System.Security.Authentication.ExtendedProtection;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

/// <summary>S6-3: Windows hesabıyla (Kerberos) doğrulanamadı — bilet alınamadı, host'un kimliği doğrulanamadı vb.</summary>
internal class DomainAuthException(string message) : Exception(message);

/// <summary>
/// Hata avı 2: host'un istediği Kerberos hizmet adı (SPN) bağlanılan adla eşleşmiyor veya bu cihaz için daha önce
/// sabitlenen SPN'den farklı. Bilet ÜRETİLMEDEN oturum "domain_spn_mismatch" ile kapanır.
/// </summary>
internal sealed class DomainSpnMismatchException(string message) : DomainAuthException(message);

/// <summary>Viewer'ın SPN denetimi için bağlantıdan bildiği: bağlanılan ad (ID/IP ise null) ve TOFU anahtarı.</summary>
internal sealed record DomainSpnExpectation(string? ConnectedName, string PinKey, IDomainSpnPins? Pins);

/// <summary>Hata avı 2: SPN'in ana bilgisayar kısmı ↔ kullanıcının bağlandığı ad karşılaştırması.</summary>
internal static class DomainSpnRules
{
    /// <summary>
    /// Eşit (büyük/küçük harf duyarsız, sondaki nokta yok sayılır) ya da biri kısa ad (nokta yok) ve diğerinin (FQDN)
    /// ilk etiketine eşit. İki farklı FQDN asla eşleşmez.
    /// </summary>
    public static bool HostMatches(string connectedName, string spnHost)
    {
        string a = connectedName.Trim().TrimEnd('.');
        string b = spnHost.TrimEnd('.');
        if (a.Length == 0 || b.Length == 0)
            return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        bool aShort = !a.Contains('.', StringComparison.Ordinal), bShort = !b.Contains('.', StringComparison.Ordinal);
        if (aShort == bShort)
            return false;
        string fqdn = aShort ? b : a, shortName = aShort ? a : b;
        return string.Equals(fqdn[..fqdn.IndexOf('.', StringComparison.Ordinal)], shortName, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// S6-3: "Windows hesabımla bağlan" — viewer tarafı (docs/protocol.md §4.1.2). Host DOMAIN_AUTH_INFO ile SPN'i bildirir;
/// viewer, iç TLS'in kanal bağıyla Kerberos belirteci üretir. CONSENT accepted=true ancak karşılıklı doğrulama
/// tamamlandıysa kabul edilir (aksi hâlde oturum "domain_auth_failed" ile kapanır).
/// </summary>
public sealed partial class ViewerSession
{
    private readonly SslStream _tls;
    private IDomainAuthContext? _domainCtx;
    private ChannelBinding? _domainBinding;
    private bool _domainStarted, _domainCompleted;
    private string? _spnToPin;
    private int _domainTokensSent;

    /// <summary>S6-3: bu oturum Windows (domain) hesabıyla istendi.</summary>
    public bool DomainAuthRequested => DomainAuthClient is not null;

    /// <summary>
    /// S6-3: host'un bildirdiği hizmet adındaki bilgisayar adı (ör. <c>pc03.sirket.local</c>); Kerberos karşılıklı
    /// doğrulaması bittiğinde bu adın gerçekten o bilgisayar hesabına ait olduğu kanıtlanmış olur. Yoksa null.
    /// </summary>
    public string? DomainAuthTarget { get; private set; }

    internal IDomainAuthClient? DomainAuthClient { get; init; }

    /// <summary>Hata avı 2: SPN denetimi için bağlantı bilgisi; yoksa (ör. doğrudan kurulmuş oturum) domain doğrulaması reddedilir.</summary>
    internal DomainSpnExpectation? DomainSpn { get; init; }

    /// <summary>
    /// Hata avı 2: host'un hizmet adı denetimden geçti ve Kerberos alışverişi başlıyor; parametre <see cref="DomainAuthTarget"/>
    /// (ör. <c>pc03.corp.example</c>). Arayüz bağlanırken "Windows hesabıyla doğrulanıyor: …" gösterir. Okuma iş parçacığından.
    /// </summary>
    public event Action<string>? DomainAuthStarted;

    private async Task HandleDomainAuthInfoAsync(byte[] payload)
    {
        if (DomainAuthClient is not { } client || _domainStarted || _consentReceived)
            throw new ProtocolException("Beklenmeyen DOMAIN_AUTH_INFO.");
        _domainStarted = true;
        var info = DomainAuthMessages.DecodeInfo(payload);
        string target = info.Spn[DomainAuthMessages.SpnPrefix.Length..];
        CheckSpn(info.Spn, target); // bilet istenmeden ÖNCE (KrbRelay: başka hizmetin SPN'i)
        ChannelBinding? binding = EndpointBinding.ForClient(_tls);
        if (binding is null)
            throw new DomainAuthException("Kanal bağı alınamadı.");
        _domainBinding = binding;
        try
        {
            _domainCtx = client.Begin(info.Spn, info.Package, binding);
        }
        catch (ArgumentException)
        {
            throw new DomainAuthException("Host'un istediği doğrulama türü kabul edilmiyor.");
        }
        DomainAuthTarget = target;
        Diagnostics.CoreLog.Raise(DomainAuthStarted, target, nameof(DomainAuthStarted));
        await StepDomainAsync([]).ConfigureAwait(false);
    }

    /// <summary>
    /// SPN yalnızca <c>HOST/</c> sınıfı (DecodeInfo). Adla bağlanıldıysa ana bilgisayar kısmı o adla eşleşmeli; ID/IP ile
    /// bağlanıldıysa bu cihaz için sabitlenmiş SPN'e eşit olmalı (ilk kullanımda karşılıklı doğrulamadan sonra sabitlenir).
    /// </summary>
    private void CheckSpn(string spn, string target)
    {
        if (DomainSpn is not { } expect)
            throw new DomainAuthException("Hizmet adı denetlenemiyor.");
        if (expect.ConnectedName is { } name)
        {
            if (!DomainSpnRules.HostMatches(name, target))
            {
                Diagnostics.CoreLog.Warn("domain auth: SPN does not match the connected name");
                throw new DomainSpnMismatchException("Host, bağlanılan addan farklı bir bilgisayar adına bilet istedi.");
            }
            return;
        }
        if (expect.Pins is not { } pins)
            throw new DomainAuthException("Hizmet adı sabitlenemiyor.");
        string? pinned = pins.GetDomainSpn(expect.PinKey);
        if (pinned is null)
        {
            _spnToPin = spn; // TOFU: yalnızca karşılıklı doğrulama tamamlanınca yazılır
            return;
        }
        if (!string.Equals(pinned, spn, StringComparison.OrdinalIgnoreCase))
        {
            Diagnostics.CoreLog.Warn("domain auth: SPN differs from the pinned one for this device");
            throw new DomainSpnMismatchException("Host'un bilgisayar adı (SPN) daha önce doğrulanandan farklı.");
        }
    }

    private async Task HandleDomainAuthTokenAsync(byte[] payload)
    {
        if (_domainCtx is null || _domainCompleted || _consentReceived)
            throw new ProtocolException("Beklenmeyen DOMAIN_AUTH_TOKEN.");
        var token = DomainAuthMessages.DecodeToken(payload);
        await StepDomainAsync(token).ConfigureAwait(false);
    }

    private async Task StepDomainAsync(byte[] incoming)
    {
        var ctx = _domainCtx!;
        DomainAuthStep step;
        try
        {
            // SSPI etki alanı denetleyicisine gidebilir: okuma döngüsünü değil iş parçacığı havuzunu bekletir.
            step = await Task.Run(() => ctx.Step(incoming)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.CoreLog.Warn("domain auth step failed", ex);
            throw new DomainAuthException("Windows hesabıyla belirteç üretilemedi.");
        }
        if (step.Status == DomainAuthStatus.Failed)
        {
            Diagnostics.CoreLog.Warn("domain auth failed: " + (step.Error ?? "?"));
            throw new DomainAuthException("Windows hesabıyla doğrulanamadı.");
        }
        if (step.Output is { Length: > 0 } output)
        {
            if (output.Length > ProtocolLimits.MaxDomainAuthTokenBytes || ++_domainTokensSent > ProtocolLimits.MaxDomainAuthRounds)
                throw new DomainAuthException("Doğrulama belirteci sınırı aşıldı.");
            await _conn.SendAsync(MessageType.DomainAuthToken, DomainAuthMessages.EncodeToken(output)).ConfigureAwait(false);
        }
        if (step.Status == DomainAuthStatus.Completed)
        {
            _domainCompleted = true;
            DisposeDomainAuth();
            if (_spnToPin is { } spn && DomainSpn is { Pins: { } pins } expect)
            {
                try { pins.PinDomainSpn(expect.PinKey, spn); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Diagnostics.CoreLog.Warn("domain auth: SPN pin could not be saved", ex);
                }
            }
        }
    }

    /// <summary>CONSENT accepted=true geldiğinde: domain istendiyse alışveriş (karşılıklı doğrulama dahil) bitmiş olmalı.</summary>
    private void RequireDomainAuthCompleted()
    {
        if (DomainAuthClient is not null && !_domainCompleted)
            throw new DomainAuthException("Host karşılıklı doğrulamayı tamamlamadan kabul etti.");
    }

    private void DisposeDomainAuth()
    {
        try { _domainCtx?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Diagnostics.CoreLog.Warn("domain auth dispose failed", ex); }
        _domainCtx = null;
        _domainBinding?.Dispose();
        _domainBinding = null;
    }
}
