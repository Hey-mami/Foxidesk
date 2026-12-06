using System.IO;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Desktop.Viewer.FileManager;

/// <summary>S5-2: dosya yöneticisinin uzak tarafı (oturum veya testlerde/ekran görüntülerinde sahte).</summary>
public interface IRemoteFiles
{
    /// <summary>Host "Dosya alabilir" izni verdi: göz atma ve indirme.</summary>
    bool CanRead { get; }
    /// <summary>Host "Dosya gönderebilir" izni verdi: karşının İndirilenler klasörüne gönderme.</summary>
    bool CanWrite { get; }
    /// <summary>İzinler değişti (host oturum sırasında açtı/kapattı). Herhangi bir iş parçacığından.</summary>
    event Action? PermissionsChanged;
    /// <exception cref="RemoteFileException">Listeleme başarısız.</exception>
    Task<RemoteListing> ListAsync(string path, CancellationToken ct);
    Task<FileTransferResult> DownloadAsync(string remotePath, string localFolder, IProgress<FileTransferProgress>? progress, CancellationToken ct);
    Task<FileTransferResult> UploadAsync(string localPath, string? remoteFolder, IProgress<FileTransferProgress>? progress, CancellationToken ct);
}

/// <summary>Gerçek oturum üzerinden (Core <see cref="ViewerSession"/>).</summary>
public sealed class SessionRemoteFiles : IRemoteFiles
{
    private readonly ViewerSession _session;

    public SessionRemoteFiles(ViewerSession session)
    {
        _session = session;
        _session.PermissionsChanged += _ => PermissionsChanged?.Invoke();
    }

    public bool CanRead => _session.CanBrowseRemote;
    public bool CanWrite => _session.Permissions?.FileTransfer == true;
    public event Action? PermissionsChanged;

    public Task<RemoteListing> ListAsync(string path, CancellationToken ct) => _session.ListRemoteAsync(path, ct);

    public Task<FileTransferResult> DownloadAsync(string remotePath, string localFolder, IProgress<FileTransferProgress>? progress, CancellationToken ct) =>
        _session.DownloadFileAsync(remotePath, localFolder, progress, ct);

    public Task<FileTransferResult> UploadAsync(string localPath, string? remoteFolder, IProgress<FileTransferProgress>? progress, CancellationToken ct) =>
        _session.SendFileAsync(localPath, remoteFolder, progress, ct);
}

/// <summary>
/// Bellekte sahte uzak dosya sistemi (ekran görüntüleri ve görünüm modeli testleri). Yollar "Kök/Klasör/ad".
/// İndirme hedef klasöre gerçekten küçük bir dosya yazar (testler sonucu denetleyebilsin).
/// </summary>
public sealed class SampleRemoteFiles : IRemoteFiles
{
    private readonly Dictionary<string, List<RemoteEntry>> _dirs = new(StringComparer.Ordinal);

    public SampleRemoteFiles(bool canRead = true, bool canWrite = true)
    {
        CanRead = canRead;
        CanWrite = canWrite;
        var t = new DateTimeOffset(2026, 11, 28, 14, 5, 0, TimeSpan.FromHours(3));
        Add("", new RemoteEntry("desktop", true, 0, null, false, "Masaüstü"));
        Add("", new RemoteEntry("documents", true, 0, null, false, "Belgeler"));
        Add("", new RemoteEntry("C", true, 0, null, false, "Yerel Disk (C:)"));
        Add("desktop", new RemoteEntry("Faturalar", true, 0, t, false, null));
        Add("desktop", new RemoteEntry("Kısayol", true, 0, t, true, null));
        Add("desktop", new RemoteEntry("Teklif 2026.pdf", false, 2_418_342, t, false, null));
        Add("desktop", new RemoteEntry("muhasebe.xlsx", false, 88_120, t.AddDays(-2), false, null));
        Add("desktop", new RemoteEntry("ekran görüntüsü.png", false, 412_004, t.AddDays(-5), false, null));
        Add("desktop/Faturalar", new RemoteEntry("Ocak.pdf", false, 120_000, t, false, null));
        Add("desktop/Faturalar", new RemoteEntry("Şubat.pdf", false, 98_000, t, false, null));
        Add("desktop/Faturalar", new RemoteEntry("Eski", true, 0, t, false, null));
        Add("desktop/Faturalar/Eski", new RemoteEntry("2025.zip", false, 5_000_000, t, false, null));
        Add("documents", new RemoteEntry("notlar.txt", false, 1_204, t, false, null));
        Add("C", new RemoteEntry("Users", true, 0, t, false, null));
    }

    public bool CanRead { get; set; }
    public bool CanWrite { get; set; }
    public event Action? PermissionsChanged;
    public List<(string Path, string? RemoteFolder)> Uploaded { get; } = [];
    public List<string> ListCalls { get; } = [];

    /// <summary>Testler: true ise indirme/gönderme <c>ct</c> iptal edilene dek bekler.</summary>
    public bool Hang { get; set; }

    /// <summary>Testler: verilen yol listelenirken fırlatılacak hata (null = yok).</summary>
    public Func<string, Exception?>? ListFault { get; set; }

    /// <summary>Testler: verilen yol indirilirken fırlatılacak hata (null = yok).</summary>
    public Func<string, Exception?>? DownloadFault { get; set; }

    public void SetPermissions(bool read, bool write)
    {
        CanRead = read;
        CanWrite = write;
        PermissionsChanged?.Invoke();
    }

    public void Add(string dir, RemoteEntry e)
    {
        if (!_dirs.TryGetValue(dir, out var list))
            _dirs[dir] = list = [];
        list.Add(e);
    }

    public Task<RemoteListing> ListAsync(string path, CancellationToken ct)
    {
        lock (ListCalls) ListCalls.Add(path);
        if (ListFault?.Invoke(path) is { } fault) throw fault;
        if (!CanRead) throw new RemoteFileException(RemoteFileReasons.NoPermission);
        if (!_dirs.TryGetValue(path, out var list))
            return path.Length > 0 && IsDir(path) ? Task.FromResult(new RemoteListing(path, [], false)) : throw new RemoteFileException(RemoteFileReasons.NotFound);
        return Task.FromResult(new RemoteListing(path, [.. list], false));
    }

    private bool IsDir(string path)
    {
        var parent = RemotePathRules.Parent(path);
        return _dirs.TryGetValue(parent, out var l) && l.Any(e => e.IsDirectory && e.Name == RemotePathRules.LastSegment(path));
    }

    public async Task<FileTransferResult> DownloadAsync(string remotePath, string localFolder, IProgress<FileTransferProgress>? progress, CancellationToken ct)
    {
        var name = RemotePathRules.LastSegment(remotePath);
        if (DownloadFault?.Invoke(remotePath) is { } fault) throw fault;
        if (!CanRead) return FileTransferResult.Fail(name, 0, RemoteFileReasons.NoPermission);
        try
        {
            if (Hang) await Task.Delay(Timeout.Infinite, ct);
            await Task.Yield();
        }
        catch (OperationCanceledException)
        {
            return FileTransferResult.Fail(name, 0, RemoteFileReasons.Cancelled);
        }
        var target = Path.Combine(localFolder, name);
        for (int n = 1; File.Exists(target); n++) target = Path.Combine(localFolder, LocalDownloads.Numbered(name, n));
        await File.WriteAllTextAsync(target, remotePath, CancellationToken.None);
        progress?.Report(new FileTransferProgress(name, 10, 10, 10));
        return new FileTransferResult(name, 10, true, null) { SavedPath = target };
    }

    public async Task<FileTransferResult> UploadAsync(string localPath, string? remoteFolder, IProgress<FileTransferProgress>? progress, CancellationToken ct)
    {
        var name = Path.GetFileName(localPath);
        if (!CanWrite) return FileTransferResult.Fail(name, 0, FileTransferReasons.NoPermission);
        try
        {
            if (Hang) await Task.Delay(Timeout.Infinite, ct);
            await Task.Yield();
        }
        catch (OperationCanceledException)
        {
            return FileTransferResult.Fail(name, 0, FileTransferReasons.Cancelled);
        }
        lock (Uploaded) Uploaded.Add((localPath, remoteFolder));
        progress?.Report(new FileTransferProgress(name, 1, 1, 1));
        return new FileTransferResult(name, 1, true, null);
    }
}
