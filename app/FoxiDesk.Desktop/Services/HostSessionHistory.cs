using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// S5-3: host tarafı oturum geçmişi (gelen bağlantılar). Uygulama modunda AppHost, servis modunda arayüz ajanı
/// (oturum açmış kullanıcının %LOCALAPPDATA% klasörü) yazar. Karşı tarafın ID'si host'ta doğrulanmış olarak bilinmez:
/// anahtar parmak izinin ilk 16 hanesi yazılır. Özellikler = verilen izinler (+ katılımsız). Oturum başına bir kayıt.
/// </summary>
public sealed class HostSessionHistory(SessionHistoryStore? store)
{
    private readonly Dictionary<string, SessionHistoryRecorder> _open = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public void Started(SessionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var fp = info.PeerFingerprintHex ?? "";
        var rec = new SessionHistoryRecorder(store, SessionDirection.Incoming, fp.Length > 16 ? fp[..16] : fp,
            UiText.PeerNameOrNull(info.PeerName) ?? "", info.StartedAt);
        rec.Use(SessionFeatures.View);
        if (info.Permissions.Control) rec.Use(SessionFeatures.Control);
        if (info.Permissions.Clipboard) rec.Use(SessionFeatures.Clipboard);
        if (info.Permissions.FileTransfer) rec.Use(SessionFeatures.File);
        if (info.Unattended) rec.Use(SessionFeatures.Unattended);
        lock (_lock) _open[info.SessionId] = rec;
    }

    /// <summary>Bitiş. <paramref name="sessionId"/> null: açık tüm oturumlar (servis modunda bant tek oturum bilir).</summary>
    public void Ended(string? sessionId, string reason)
    {
        List<SessionHistoryRecorder> done;
        lock (_lock)
        {
            if (sessionId is null)
            {
                done = [.. _open.Values];
                _open.Clear();
            }
            else
            {
                done = _open.Remove(sessionId, out var r) ? [r] : [];
            }
        }
        foreach (var r in done) r.Finish(DateTimeOffset.Now, reason);
    }
}

/// <summary>S5-3: kullanıcının oturum geçmişi dosyası (%LOCALAPPDATA%\&lt;Ürün&gt;\session-history.jsonl).</summary>
public static class SessionHistoryStores
{
    public static SessionHistoryStore Default { get; } = new(SessionHistoryStore.DefaultPath);
}
