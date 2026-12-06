using System.Net.Security;
using System.Security.Authentication.ExtendedProtection;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

/// <summary>S6-3: Windows hesabıyla (Kerberos) doğrulanamadı — bilet alınamadı, host'un kimliği doğrulanamadı vb.</summary>
internal sealed class DomainAuthException(string message) : Exception(message);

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
    private int _domainTokensSent;

    /// <summary>S6-3: bu oturum Windows (domain) hesabıyla istendi.</summary>
    public bool DomainAuthRequested => DomainAuthClient is not null;

    /// <summary>
    /// S6-3: host'un bildirdiği hizmet adındaki bilgisayar adı (ör. <c>pc03.sirket.local</c>); Kerberos karşılıklı
    /// doğrulaması bittiğinde bu adın gerçekten o bilgisayar hesabına ait olduğu kanıtlanmış olur. Yoksa null.
    /// </summary>
    public string? DomainAuthTarget { get; private set; }

    internal IDomainAuthClient? DomainAuthClient { get; init; }

    private async Task HandleDomainAuthInfoAsync(byte[] payload)
    {
        if (DomainAuthClient is not { } client || _domainStarted || _consentReceived)
            throw new ProtocolException("Beklenmeyen DOMAIN_AUTH_INFO.");
        _domainStarted = true;
        var info = DomainAuthMessages.DecodeInfo(payload);
        ChannelBinding? binding;
        try
        {
            binding = _tls.TransportContext?.GetChannelBinding(ChannelBindingKind.Endpoint);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or PlatformNotSupportedException)
        {
            binding = null;
        }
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
        DomainAuthTarget = info.Spn[DomainAuthMessages.SpnPrefix.Length..];
        await StepDomainAsync([]).ConfigureAwait(false);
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
