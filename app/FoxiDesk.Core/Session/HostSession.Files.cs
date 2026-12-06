using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

// S5-2: host → viewer dosya göz atma/indirme ve oturum sırasında "Dosya alabilir" izninin değişmesi.
internal sealed partial class HostSession
{
    private HostFileServer? _fileServerField;

    /// <summary>S5-2: host'taki dosya aktarımı başladı/ilerledi/bitti (bant). Okuma veya gönderici iş parçacığından.</summary>
    public Action<FileActivity>? FileActivity { get; init; }

    /// <summary>S5-2: oturumun izinleri değişti (host "Dosya alabilir"i açtı/kapattı).</summary>
    public Action<Permissions>? PermissionsChanged { get; init; }

    private HostFileServer FileServer
    {
        get
        {
            // Okuma döngüsü ve UI iş parçacığı (SetFileRead) erişebilir: ilk oluşturma yarışsız.
            var s = Volatile.Read(ref _fileServerField);
            if (s is not null)
                return s;
            var created = new HostFileServer(_conn, _platform.FileRoots, () => _perms?.FileRead == true,
                (evt, detail) => Audit(evt, detail: detail), RaiseFileActivity, _conn.Lifetime);
            return Interlocked.CompareExchange(ref _fileServerField, created, null) ?? created;
        }
    }

    /// <summary>
    /// Onaydaki izinler: platform göz atmayı desteklemiyorsa "Dosya alabilir", dosya almıyorsa (hata avı 2: servis modu
    /// <c>ProxyHostPlatform</c>, <see cref="Platform.IHostPlatform.Files"/> null) "Dosya gönderebilir" kapalı tutulur;
    /// S6-2: merkezi ilke dosya izinlerini kısıtlar (onay paneli veya katılımsız erişim ne derse desin).
    /// </summary>
    private Permissions EffectivePermissions(Permissions p)
    {
        if (p.FileRead && _platform.FileRoots is null)
            p = p with { FileRead = false };
        if (p.FileTransfer && _platform.Files is null)
            p = p with { FileTransfer = false };
        return Policy.Restrict(p);
    }

    private void RaiseFileActivity(FileActivity a) => CoreLog.Raise(FileActivity, a, nameof(FileActivity));

    /// <summary>
    /// S5-2: host kullanıcısı "Dosya alabilir" iznini oturum sırasında değiştirir. Viewer'a FS_PERMS gider; kapatılınca süren
    /// indirme "no_permission" ile durur. Onaydan önce veya platform desteklemiyorsa (açma isteğinde) false döner.
    /// </summary>
    public bool SetFileRead(bool allowed)
    {
        var cur = _perms;
        if (cur is null || _closing)
            return false;
        if (allowed && (_platform.FileRoots is null || !Policy.FileReadAllowed))
            return false; // S6-2: ilke "Dosya alabilir"i yasaklıyorsa oturum sırasında da açılamaz
        if (cur.FileRead == allowed)
            return true;
        var next = cur with { FileRead = allowed };
        _perms = next;
        if (!allowed)
            FileServer.CancelDownload(RemoteFileReasons.NoPermission);
        Audit("permissions", next, detail: allowed ? "file_read=on" : "file_read=off");
        _ = SendPermsAsync(allowed);
        CoreLog.Raise(PermissionsChanged, next, nameof(PermissionsChanged));
        return true;
    }

    /// <summary>S5-2: host kullanıcısı süren dosya aktarımlarını (iki yönde) iptal eder.</summary>
    public void CancelFileTransfers()
    {
        FileServer.CancelDownload(RemoteFileReasons.Cancelled);
        _files.RequestCancel();
    }

    private async Task SendPermsAsync(bool allowed)
    {
        try
        {
            await _conn.SendAsync(MessageType.FsPerms, FsMessages.EncodePerms(allowed)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private Task StopFileServerAsync() =>
        Volatile.Read(ref _fileServerField) is { } s ? s.StopAsync() : Task.CompletedTask;
}
