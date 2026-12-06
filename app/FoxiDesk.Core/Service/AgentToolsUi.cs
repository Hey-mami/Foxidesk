using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S5-3 (servis tarafı): oturum araçlarının arayüz kısmını o an bağlı arayüz ajanına yönlendirir. Ajan yoksa
/// (oturum açma ekranı) <see cref="For"/> null döner: onaylı oturumda yeniden başlatma reddedilir, kilit yapılamaz.
/// </summary>
public sealed class AgentToolsUi : IHostToolsUi
{
    private readonly AgentLink _link;

    private AgentToolsUi(AgentLink link) => _link = link;

    /// <summary>Hub'ın o an bağlı arayüz ajanı için uyarlayıcı; ajan yoksa null.</summary>
    public static IHostToolsUi? For(AgentHub hub)
    {
        ArgumentNullException.ThrowIfNull(hub);
        return hub.Ui is { } link ? new AgentToolsUi(link) : null;
    }

    public async Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct)
    {
        try
        {
            return await _link.ConfirmRestartAsync(peerName, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AgentProtocolException or AgentRemoteException or IOException or ObjectDisposedException or TimeoutException)
        {
            Diagnostics.CoreLog.Warn("restart confirmation via ui agent failed", ex);
            return RestartConfirmation.Unavailable; // ajan gitti / yanıt bozuk: soran yok (hata avı 2: "rejected" değil)
        }
    }

    public void LockWorkstation() => _link.LockWorkstation();
}
