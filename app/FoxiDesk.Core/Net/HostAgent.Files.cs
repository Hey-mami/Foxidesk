using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Net;

// S5-2: host tarafında dosya aktarımlarının izlenmesi ve "Dosya alabilir" izninin oturum sırasında değiştirilmesi.
public sealed partial class HostAgent
{
    /// <summary>
    /// S5-2: etkin oturumda bir dosya aktarımı başladı / ilerledi / bitti (iki yönde). Bant "Dosya gönderiliyor: ad"
    /// gösterir. Arka plan iş parçacığından tetiklenir; ad yalnızca güvenli dosya adıdır (yol yok).
    /// </summary>
    public event Action<FileActivity>? FileActivity;

    /// <summary>S5-2: etkin oturumun izinleri değişti (ör. "Dosya alabilir" kapatıldı). Arka plan iş parçacığından.</summary>
    public event Action<Permissions>? SessionPermissionsChanged;

    /// <summary>
    /// S5-2 + S5-4: <paramref name="sessionId"/> oturumunda "Dosya alabilir" iznini açar/kapatır (viewer'a FS_PERMS
    /// gider, kapatılınca süren indirme durur). Oturum yoksa/onaysızsa veya platform göz atmayı desteklemiyorsa false.
    /// </summary>
    public bool SetFileReadAllowed(string sessionId, bool allowed)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return FindSession(sessionId)?.SetFileRead(allowed) == true;
    }

    /// <summary>
    /// Tüm oturumlarda "Dosya alabilir" iznini açar/kapatır (tek izleyicide eski davranış). En az birinde uygulandıysa true.
    /// </summary>
    public bool SetFileReadAllowed(bool allowed)
    {
        bool any = false;
        foreach (var s in Sessions)
            any |= s.SetFileRead(allowed);
        return any;
    }

    /// <summary>
    /// S5-2: dosya aktarımlarını (indirme ve gönderim) iptal eder: <paramref name="sessionId"/> verilirse yalnızca o
    /// oturumda, null ise tüm oturumlarda. Oturum yoksa etkisiz.
    /// </summary>
    public void CancelFileTransfers(string? sessionId = null)
    {
        foreach (var s in Sessions)
        {
            if (sessionId is null || s.SessionId == sessionId)
                s.CancelFileTransfers();
        }
    }

    /// <summary>S5-4: <see cref="FileActivity"/> + hangi oturumda olduğu (oturum kimliği). Arka plan iş parçacığından.</summary>
    public event Action<string, FileActivity>? SessionFileActivity;

    /// <summary>S5-4: <see cref="SessionPermissionsChanged"/> + oturum kimliği. Arka plan iş parçacığından.</summary>
    public event Action<string, Permissions>? SessionPermissionsChangedFor;

    /// <summary>S5-2: platform dosya göz atmayı destekliyor (onay penceresinde "Dosya alabilir" gösterilir).</summary>
    public bool SupportsFileRead => _platform.FileRoots is not null;

    private void OnFileActivity(string sessionId, FileActivity a)
    {
        CoreLog.Raise(FileActivity, a, nameof(FileActivity));
        CoreLog.Raise(SessionFileActivity, sessionId, a, nameof(SessionFileActivity));
    }

    private void OnPermissionsChanged(string sessionId, Permissions p)
    {
        CoreLog.Raise(SessionPermissionsChanged, p, nameof(SessionPermissionsChanged));
        CoreLog.Raise(SessionPermissionsChangedFor, sessionId, p, nameof(SessionPermissionsChangedFor));
    }
}
