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
    /// S5-2: etkin oturumda "Dosya alabilir" iznini açar/kapatır (viewer'a FS_PERMS gider, kapatılınca süren indirme durur).
    /// Etkin onaylı oturum yoksa veya platform göz atmayı desteklemiyorsa (açarken) false.
    /// </summary>
    public bool SetFileReadAllowed(bool allowed)
    {
        SessionSlot? slot;
        lock (_lock)
            slot = _active;
        return slot?.Session?.SetFileRead(allowed) == true;
    }

    /// <summary>S5-2: etkin oturumdaki dosya aktarımlarını (indirme ve gönderim) iptal eder. Yoksa etkisiz.</summary>
    public void CancelFileTransfers()
    {
        SessionSlot? slot;
        lock (_lock)
            slot = _active;
        slot?.Session?.CancelFileTransfers();
    }

    /// <summary>S5-2: platform dosya göz atmayı destekliyor (onay penceresinde "Dosya alabilir" gösterilir).</summary>
    public bool SupportsFileRead => _platform.FileRoots is not null;

    private void OnFileActivity(FileActivity a) => CoreLog.Raise(FileActivity, a, nameof(FileActivity));

    private void OnPermissionsChanged(Permissions p) => CoreLog.Raise(SessionPermissionsChanged, p, nameof(SessionPermissionsChanged));
}
