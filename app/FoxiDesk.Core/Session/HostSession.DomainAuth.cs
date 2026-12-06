using System.Security.Authentication.ExtendedProtection;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

/// <summary>
/// S6-3: domain (Kerberos) kimliğiyle katılımsız erişim, host tarafı (docs/protocol.md §4.1.2, ADR-009).
/// Akış: denetimler (<see cref="Service.DomainUnattendedAccess.Admit"/>) → DOMAIN_AUTH_INFO → belirteç alışverişi
/// (iç TLS kanal bağıyla) → grup üyeliği → CONSENT. Her ret viewer'a yalnızca <c>unattended_denied</c> olarak gider.
/// </summary>
internal sealed partial class HostSession
{
    /// <summary>Tüm alışveriş için üst süre (her adım ayrıca <see cref="Timings.HelloTimeout"/>).</summary>
    private static readonly TimeSpan DomainAuthTotalTimeout = TimeSpan.FromSeconds(30);

    private async Task<(ConsentResult? Accepted, string? Reject, Task? EndedBy)> DomainConsentAsync(
        Task reader, Task pinger, CancellationToken ct)
    {
        var access = DomainAuth;
        if (access is null)
        {
            Audit("unattended_fail", detail: "domain_unavailable");
            return (null, CloseReasons.UnattendedDenied, null);
        }
        byte[] spki = (byte[])_channel.PeerSpkiSha256.Clone();
        Service.DomainAuthAdmission admission;
        try
        {
            admission = access.Admit(spki);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CoreLog.Warn("domain auth admission failed", ex);
            admission = new Service.DomainAuthAdmission(false, "domain_error", null, "");
        }
        if (!admission.Admitted)
        {
            Audit("unattended_fail", detail: admission.Detail);
            return (null, CloseReasons.UnattendedDenied, null);
        }

        // Kanal bağı yoksa (platform desteklemiyor) devam edilmez: aradaki bir TLS ucu belirteci başka yere aktarabilirdi.
        ChannelBinding? binding;
        try
        {
            binding = _channel.Stream.TransportContext?.GetChannelBinding(ChannelBindingKind.Endpoint);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or PlatformNotSupportedException)
        {
            CoreLog.Warn("channel binding unavailable", ex);
            binding = null;
        }
        if (binding is null)
        {
            Audit("unattended_fail", detail: "domain_no_binding");
            return (null, CloseReasons.UnattendedDenied, null);
        }

        using (binding)
        {
            IDomainAuthServerContext context;
            try
            {
                context = access.Begin(binding);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                CoreLog.Warn("domain auth begin failed", ex);
                Audit("unattended_fail", detail: "domain_error");
                return (null, CloseReasons.UnattendedDenied, null);
            }
            using (context)
                return await RunDomainExchangeAsync(access, context, admission, spki, reader, pinger, ct).ConfigureAwait(false);
        }
    }

    private async Task<(ConsentResult? Accepted, string? Reject, Task? EndedBy)> RunDomainExchangeAsync(
        Service.DomainUnattendedAccess access, IDomainAuthServerContext context, Service.DomainAuthAdmission admission,
        byte[] spki, Task reader, Task pinger, CancellationToken ct)
    {
        _domainInfoSent = true; // INFO yazılmadan önce: viewer hemen yanıt verirse okuma döngüsü belirteci kabul etsin
        await _conn.SendAsync(MessageType.DomainAuthInfo,
            DomainAuthMessages.EncodeInfo(new DomainAuthInfo(admission.ServicePrincipalName!, admission.Package)), ct).ConfigureAwait(false);

        using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
        total.CancelAfter(DomainAuthTotalTimeout);
        while (true)
        {
            var next = _domainTokens.Reader.ReadAsync(total.Token).AsTask();
            var stepTimeout = Task.Delay(_t.HelloTimeout, total.Token);
            var done = await Task.WhenAny(next, reader, pinger, stepTimeout).ConfigureAwait(false);
            if (done != next)
            {
                _domainDone = true;
                if (done == reader || done == pinger)
                {
                    Audit("unattended_fail", detail: "domain_peer_closed");
                    return (null, null, done);
                }
                if (ct.IsCancellationRequested)
                    return (null, null, done);
                access.RecordFailure(spki);
                Audit("unattended_fail", detail: "domain_timeout");
                return (null, CloseReasons.Timeout, null);
            }
            byte[] token;
            try
            {
                token = await next.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _domainDone = true;
                access.RecordFailure(spki);
                Audit("unattended_fail", detail: "domain_timeout");
                return (null, CloseReasons.Timeout, null);
            }

            DomainAuthStep step;
            try
            {
                step = await Task.Run(() => context.Step(token), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoreLog.Warn("domain auth step failed", ex);
                step = new DomainAuthStep(DomainAuthStatus.Failed, null, "error");
            }

            if (step.Status == DomainAuthStatus.Failed)
            {
                _domainDone = true;
                access.RecordFailure(spki);
                Audit("unattended_fail", detail: "domain_" + AuditCode(step.Error));
                return (null, CloseReasons.UnattendedDenied, null);
            }
            if (step.Output is { Length: > 0 } output)
            {
                if (output.Length > ProtocolLimits.MaxDomainAuthTokenBytes)
                {
                    _domainDone = true;
                    Audit("unattended_fail", detail: "domain_error");
                    return (null, CloseReasons.UnattendedDenied, null);
                }
                await _conn.SendAsync(MessageType.DomainAuthToken, DomainAuthMessages.EncodeToken(output), ct).ConfigureAwait(false);
            }
            if (step.Status == DomainAuthStatus.Completed)
                break;
        }
        _domainDone = true;

        Platform.UnattendedDecision decision;
        try
        {
            decision = access.Complete(spki, context);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CoreLog.Warn("domain auth decision failed", ex);
            decision = new Platform.UnattendedDecision(Platform.UnattendedOutcome.Denied, Platform.Permissions.None, "domain_error");
        }
        // Kim denedi: üye olmasa da kayda geçer (SIEM). Belirteç değil, yalnızca ad + SID.
        _domainUser = decision.User;
        _domainSid = decision.UserSid;
        bool granted = decision.Outcome == Platform.UnattendedOutcome.Granted;
        Audit(granted ? "unattended_ok" : "unattended_fail", detail: decision.Detail);
        if (reader.IsCompleted)
            return (null, null, reader);
        if (!granted)
            return (null, CloseReasons.UnattendedDenied, null);
        _unattendedGranted = true;
        return (new ConsentResult(true, decision.Permissions), null, null);
    }

    /// <summary>Okuma döngüsü: yalnızca INFO'dan sonra, karar verilene kadar ve en fazla <see cref="ProtocolLimits.MaxDomainAuthRounds"/> kez.</summary>
    private void HandleDomainAuthToken(ReadOnlySpan<byte> payload)
    {
        if (!_viewerDomainAuth || !_domainInfoSent || _domainDone)
            throw new ProtocolException("Beklenmeyen DOMAIN_AUTH_TOKEN.");
        if (Interlocked.Increment(ref _domainTokensReceived) > ProtocolLimits.MaxDomainAuthRounds)
            throw new ProtocolException("Çok fazla DOMAIN_AUTH_TOKEN.");
        var token = DomainAuthMessages.DecodeToken(payload);
        // Alışveriş sıralıdır (viewer yanıt beklemeden ikinci belirteç gönderemez): kuyruk doluysa ihlal.
        if (!_domainTokens.Writer.TryWrite(token))
            throw new ProtocolException("DOMAIN_AUTH_TOKEN sırası bozuk.");
    }

    /// <summary>SSPI hata kodunu denetim kaydı için kısa, güvenli bir koda indirger.</summary>
    private static string AuditCode(string? error)
    {
        if (string.IsNullOrEmpty(error))
            return "failed";
        var clean = new string([.. error.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(40)]);
        return clean.Length == 0 ? "failed" : clean.ToLowerInvariant();
    }
}
