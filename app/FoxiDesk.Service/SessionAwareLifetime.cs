using System.ServiceProcess;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FoxiDesk.Service;

/// <summary>Oturum değişikliği sinyali (servis yaşam döngüsünden ajan yöneticisine).</summary>
public sealed class SessionChanges
{
    /// <summary>(neden, oturum kimliği). Servis denetim iş parçacığından tetiklenir; işleyici hızlı dönmeli.</summary>
    public event Action<SessionChangeReason, int>? Changed;

    public void Raise(SessionChangeReason reason, int sessionId)
    {
        try { Changed?.Invoke(reason, sessionId); }
        catch (Exception ex) { ServiceLog.Write("session change handler failed: " + ex.GetType().Name); }
    }
}

/// <summary>
/// S4-2: <see cref="WindowsServiceLifetime"/> + <c>SERVICE_CONTROL_SESSIONCHANGE</c> (oturum açma/kapatma, kullanıcı
/// değiştirme, kilit). Ajan yöneticisi bu sinyalle etkin konsol oturumunu yeniden denetler ve gerekirse ajanı yeniden başlatır.
/// </summary>
internal sealed class SessionAwareLifetime : WindowsServiceLifetime
{
    private readonly SessionChanges _changes;

    public SessionAwareLifetime(IHostEnvironment environment, IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory, IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor, SessionChanges changes)
        : base(environment, applicationLifetime, loggerFactory, optionsAccessor, windowsServiceOptionsAccessor)
    {
        _changes = changes;
        CanHandleSessionChangeEvent = true;
        CanShutdown = true;
    }

    protected override void OnSessionChange(SessionChangeDescription changeDescription)
    {
        _changes.Raise(changeDescription.Reason, changeDescription.SessionId);
        base.OnSessionChange(changeDescription);
    }
}
