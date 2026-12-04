using System.IO;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer.FileManager;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer;

// S5-2: dosya yöneticisi (iki bölme: bu bilgisayar | uzak bilgisayar). Araç çubuğundaki "Dosyalar" düğmesi açar.
// Çoklu dosya veya klasör bırakılınca dosya yöneticisi açılır ve gönderimler kuyruğa eklenir.
public sealed partial class ViewerViewModel
{
    private FileManagerViewModel? _fileManager;
    private Attempt? _fileManagerAttempt;

    /// <summary>Pencere dosya yöneticisini göstermeli (yoksa açar, varsa öne getirir; içerik değiştiyse yeniler).</summary>
    internal event Action<FileManagerViewModel>? FileManagerRequested;

    /// <summary>Oturum bağlı ve karşı taraf "Dosya gönderebilir" veya "Dosya alabilir" izinlerinden birini verdi.</summary>
    public bool CanOpenFiles => IsConnected && _current?.Session != null && _permissions is { } p && (p.FileTransfer || p.FileRead);

    private static string FilesTipFor(Permissions? p) => p switch
    {
        null => "Bağlı değil.",
        { FileTransfer: true } or { FileRead: true } => ViewerText.FilesTip,
        _ => "Karşı taraf dosya izni vermedi (ne gönderme ne alma).",
    };

    private void OpenFileManager()
    {
        if (EnsureFileManager() is { } vm) FileManagerRequested?.Invoke(vm);
    }

    /// <summary>Geçerli oturum için dosya yöneticisi görünüm modeli (yeniden bağlanınca yenisi).</summary>
    private FileManagerViewModel? EnsureFileManager()
    {
        var a = _current;
        if (a?.Session is not { } s || !CanOpenFiles) return null;
        if (_fileManager == null || _fileManagerAttempt != a)
        {
            _fileManager?.CancelAll();
            _fileManager = new FileManagerViewModel(new SessionRemoteFiles(s));
            _fileManagerAttempt = a;
        }
        return _fileManager;
    }

    /// <summary>Attach'tan: FS_PERMS (host "Dosya alabilir"ı oturum sırasında açtı/kapattı) ve oturum sonu.</summary>
    private void AttachFiles(Attempt a, ViewerSession s)
    {
        s.PermissionsChanged += p => Post(a, () =>
        {
            if (a.Ended || _permissions == null) return;
            _permissions = p;
            UpdatePermissionTexts();
            ViewerLog.Info($"Dosya alabilir izni {(p.FileRead ? "açıldı" : "kapatıldı")} (karşı taraf).");
        });
        s.Closed += _ => Post(a, () =>
        {
            if (_fileManagerAttempt == a) _fileManager?.OnDisconnected();
        });
    }

    /// <summary>Viewer kapanırken: dosya yöneticisindeki aktarımlar iptal.</summary>
    private void CloseFileManager()
    {
        _fileManager?.CancelAll();
        _fileManager = null;
        _fileManagerAttempt = null;
    }

    /// <summary>
    /// Çoklu dosya / klasör bırakma: tek dosya akışı (S3-2) yerine dosya yöneticisi kuyruğu. null = tek dosya, eski akış.
    /// </summary>
    private FileDropVerdict? EvaluateMultiDrop(IReadOnlyList<string>? paths)
    {
        if (paths is not { Count: > 0 } || (paths.Count == 1 && !Directory.Exists(paths[0]))) return null;
        const string cannot = "Dosya gönderilemez";
        if (!CanSendFiles)
            return new(false, cannot, "Karşı taraf dosya izni vermedi. Gerekirse bağlantıyı kesip yeniden isteyin.", null, 0);
        int folders = paths.Count(Directory.Exists);
        int files = paths.Count - folders;
        var what = (files, folders) switch
        {
            (0, 1) => $"\"{Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0]))}\" klasörü",
            (0, _) => $"{folders} klasör",
            (_, 0) => $"{files} dosya",
            _ => $"{files} dosya ve {folders} klasör",
        };
        return new(true, $"Bırakın — {what} gönderilecek", $"{PeerLabel} – İndirilenler klasörüne · dosya yöneticisinde izleyebilirsiniz", null, 0);
    }

    /// <returns>true: bırakma dosya yöneticisine yönlendirildi.</returns>
    private bool DropToFileManager(IReadOnlyList<string>? paths)
    {
        if (EvaluateMultiDrop(paths) is not { } v) return false;
        if (!v.Ok)
        {
            ShowFileError(v.Detail, retry: false);
            return true;
        }
        if (EnsureFileManager() is { } vm)
        {
            vm.EnqueueUploads(paths!);
            FileManagerRequested?.Invoke(vm);
        }
        return true;
    }
}
