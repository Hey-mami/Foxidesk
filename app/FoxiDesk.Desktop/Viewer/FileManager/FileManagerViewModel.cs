using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer.FileManager;

/// <summary>Bölmedeki bir satır (klasör / dosya / sürücü).</summary>
public sealed class FileRow
{
    public required string Name { get; init; }
    /// <summary>Gösterilen ad (kök listesinde etiket: "Yerel Disk (C:)").</summary>
    public required string Display { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsLink { get; init; }
    public long Size { get; init; }
    public DateTimeOffset? Modified { get; init; }
    /// <summary>Yerel tam yol veya uzak yol ("C/Users/a.txt").</summary>
    public required string Path { get; init; }

    public string SizeText => IsDirectory ? "" : ViewerText.FormatBytes(Size);
    public string DateText => Modified is { } m ? m.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.GetCultureInfo("tr-TR")) : "";
    public string Kind => IsLink ? "link" : IsDirectory ? "folder" : "file";
    public string Tip => IsLink ? "Kısayol/bağlantı: güvenlik için açılmaz." : Display;
}

/// <summary>Bir bölme (yerel veya uzak): konum, satırlar, durum metni.</summary>
public sealed class FilePane : ObservableObject
{
    private string _path = "";
    private string _location = "";
    private string? _message;
    private bool _busy;

    public FilePane(string title) => Title = title;

    public string Title { get; }
    public ObservableCollection<FileRow> Rows { get; } = [];

    /// <summary>Geçerli konum ("" = en üst: sürücüler / kökler).</summary>
    public string Path
    {
        get => _path;
        internal set
        {
            if (Set(ref _path, value)) OnPropertyChanged(nameof(CanGoUp));
        }
    }

    /// <summary>Gösterilen konum ("Bu bilgisayar › C:\Users").</summary>
    public string Location
    {
        get => _location;
        internal set => Set(ref _location, value);
    }

    /// <summary>Bölmenin üstündeki bilgi/hata metni; null = yok.</summary>
    public string? Message
    {
        get => _message;
        internal set
        {
            if (Set(ref _message, value)) OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => Message != null;

    public bool IsBusy
    {
        get => _busy;
        internal set => Set(ref _busy, value);
    }

    public bool CanGoUp => Path.Length > 0;
}

public enum TransferState { Waiting, Running, Done, Failed, Cancelled }

/// <summary>Kuyruktaki bir aktarım (dosya veya tüm klasör).</summary>
public sealed class TransferItem : ObservableObject, IDisposable
{
    private TransferState _state;
    private double _progress;
    private string _status = "Sırada";
    internal readonly CancellationTokenSource Cts = new();

    public TransferItem(bool download, string name, bool folder)
    {
        IsDownload = download;
        Name = name;
        IsFolder = folder;
        CancelCommand = new RelayCommand(Cancel, () => State is TransferState.Waiting or TransferState.Running);
    }

    public bool IsDownload { get; }
    public bool IsFolder { get; }
    public string Name { get; }
    public string DirectionText => IsDownload ? "İndir" : "Gönder";
    public RelayCommand CancelCommand { get; }

    /// <summary>İndirme: uzak yol; gönderme: yerel tam yol.</summary>
    internal string Source { get; init; } = "";
    /// <summary>İndirme: yerel hedef klasör.</summary>
    internal string Target { get; init; } = "";

    public TransferState State
    {
        get => _state;
        internal set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsFailed));
            OnPropertyChanged(nameof(IsDone));
        }
    }

    public bool IsActive => State is TransferState.Waiting or TransferState.Running;
    public bool IsFailed => State is TransferState.Failed or TransferState.Cancelled;
    public bool IsDone => State == TransferState.Done;

    public double Progress
    {
        get => _progress;
        internal set => Set(ref _progress, value);
    }

    public string Status
    {
        get => _status;
        internal set => Set(ref _status, value);
    }

    /// <summary>Başarıyla indirilen son dosyanın yolu (yalnızca bilgi; dosya asla otomatik açılmaz).</summary>
    public string? SavedPath { get; internal set; }

    public void Dispose() => Cts.Dispose();

    public void Cancel()
    {
        if (!IsActive) return;
        try { Cts.Cancel(); }
        catch (ObjectDisposedException) { }
        if (State == TransferState.Waiting)
        {
            State = TransferState.Cancelled;
            Status = "İptal edildi";
        }
    }
}

/// <summary>
/// S5-2 dosya yöneticisi (AnyDesk benzeri iki bölme: bu bilgisayar | uzak bilgisayar) ve aktarım kuyruğu.
/// - İndirmeler yerel bölmenin o an açık klasörüne iner (kullanıcının seçtiği klasör); en üstteyken İndirilenler.
///   Klasör indirmesi yeni bir klasör açar ("Proje", varsa "Proje (1)"); hiçbir dosyanın üzerine yazılmaz, dosyalar
///   asla açılmaz/çalıştırılmaz.
/// - Gönderilenler karşı tarafın İndirilenler\Ürün klasörüne gider (klasörler alt klasörleriyle).
/// - Kuyruk sırayla çalışır; her öğe iptal edilebilir. Klasörlerde en fazla <see cref="MaxFolderFiles"/> dosya,
///   <see cref="MaxFolderDepth"/> derinlik; bağlantılar (symlink/junction), gizli ve sistem öğeleri atlanır.
/// </summary>
public sealed class FileManagerViewModel : ObservableObject
{
    public const int MaxFolderFiles = 10_000;
    public const int MaxFolderDepth = 32;
    private const FileAttributes SkipLocal = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;

    private readonly IRemoteFiles _remote;
    private readonly string _defaultDownloads;
    private Task? _runner;
    private string _remoteNote = "";

    public FileManagerViewModel(IRemoteFiles remote, string? defaultDownloads = null)
    {
        _remote = remote;
        _defaultDownloads = defaultDownloads ?? DefaultDownloadsFolder();
        Local = new FilePane("Bu bilgisayar");
        Remote = new FilePane("Uzak bilgisayar");
        _remote.PermissionsChanged += () => OnPermissionsChanged();
        ClearFinishedCommand = new RelayCommand(ClearFinished, () => Queue.Any(i => !i.IsActive));
        UpdateRemoteNote();
    }

    public FilePane Local { get; }
    public FilePane Remote { get; }
    public ObservableCollection<TransferItem> Queue { get; } = [];
    public RelayCommand ClearFinishedCommand { get; }

    private bool _disconnected;

    public bool CanDownload => !_disconnected && _remote.CanRead;
    public bool CanUpload => !_disconnected && _remote.CanWrite;

    /// <summary>Uzak bölmenin altındaki not (gönderilenler nereye gider / izin yok).</summary>
    public string RemoteNote
    {
        get => _remoteNote;
        private set => Set(ref _remoteNote, value);
    }

    /// <summary>İndirmelerin ineceği klasör (yerel bölme en üstteyse İndirilenler).</summary>
    public string DownloadFolder => Local.Path.Length > 0 ? Local.Path : _defaultDownloads;

    public string DownloadFolderText => $"İndirilenler buraya kaydedilir: {DownloadFolder}";

    /// <summary>Kuyruk boşaldığında tamamlanan görev (testler).</summary>
    public Task WhenIdle => _runner ?? Task.CompletedTask;

    /// <summary>Kuyrukta etkin öğe var (pencere kapanırken uyarı).</summary>
    public bool HasActiveTransfers => Queue.Any(i => i.IsActive);

    // ───────────── Açılış ve gezinme ─────────────

    public async Task InitializeAsync()
    {
        await OpenLocalAsync(Directory.Exists(_defaultDownloads) ? _defaultDownloads : "");
        await OpenRemoteAsync("");
    }

    /// <summary>Yerel klasörü açar ("" = sürücüler ve kullanıcı klasörleri).</summary>
    public Task OpenLocalAsync(string path)
    {
        Local.Message = null;
        try
        {
            var rows = path.Length == 0 ? LocalRoots() : LocalEntries(path);
            Local.Path = path;
            Local.Location = path.Length == 0 ? "Bu bilgisayar" : path;
            Replace(Local.Rows, rows);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Local.Message = "Bu klasör açılamadı (erişim izni olmayabilir).";
        }
        OnPropertyChanged(nameof(DownloadFolder));
        OnPropertyChanged(nameof(DownloadFolderText));
        return Task.CompletedTask;
    }

    /// <summary>Uzak klasörü açar ("" = kökler).</summary>
    public async Task OpenRemoteAsync(string path)
    {
        if (_disconnected) return;
        if (!_remote.CanRead)
        {
            Remote.Rows.Clear();
            Remote.Path = "";
            Remote.Location = "Uzak bilgisayar";
            Remote.Message = ViewerText.RemoteNoReadPermission;
            return;
        }
        Remote.IsBusy = true;
        Remote.Message = null;
        try
        {
            var listing = await _remote.ListAsync(path, CancellationToken.None);
            Remote.Path = path;
            Remote.Location = path.Length == 0 ? "Uzak bilgisayar" : "Uzak › " + path.Replace("/", " › ", StringComparison.Ordinal);
            var rows = listing.Entries
                .OrderByDescending(e => e.IsDirectory)
                .ThenBy(e => e.Label ?? e.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(e => new FileRow
                {
                    Name = e.Name,
                    Display = e.Label ?? e.Name,
                    IsDirectory = e.IsDirectory,
                    IsLink = e.IsLink,
                    Size = e.Size,
                    Modified = e.Modified,
                    Path = RemotePathRules.Combine(path, e.Name),
                }).ToList();
            Replace(Remote.Rows, rows);
            if (listing.Truncated)
                Remote.Message = "Bu klasörde çok fazla öğe var; yalnızca ilk 5000 tanesi gösteriliyor.";
            else if (rows.Count == 0)
                Remote.Message = path.Length == 0 ? "Karşı tarafta açılabilecek klasör yok." : "Bu klasör boş.";
        }
        catch (RemoteFileException e)
        {
            Remote.Message = ViewerText.RemoteFileMessage(e.Reason);
        }
        catch (ArgumentException)
        {
            Remote.Message = ViewerText.RemoteFileMessage(RemoteFileReasons.BadPath);
        }
        finally
        {
            Remote.IsBusy = false;
        }
    }

    /// <summary>Satıra çift tıklama: klasörse açar. Dosyalar açılmaz (yalnızca indirilebilir).</summary>
    public Task OpenRowAsync(FileRow row, bool remote)
    {
        if (!row.IsDirectory || row.IsLink) return Task.CompletedTask;
        return remote ? OpenRemoteAsync(row.Path) : OpenLocalAsync(row.Path);
    }

    public Task UpLocalAsync()
    {
        if (Local.Path.Length == 0) return Task.CompletedTask;
        var parent = System.IO.Path.GetDirectoryName(Local.Path);
        return OpenLocalAsync(parent ?? "");
    }

    public Task UpRemoteAsync() => Remote.Path.Length == 0 ? Task.CompletedTask : OpenRemoteAsync(RemotePathRules.Parent(Remote.Path));

    public Task RefreshLocalAsync() => OpenLocalAsync(Local.Path);
    public Task RefreshRemoteAsync() => OpenRemoteAsync(Remote.Path);

    // ───────────── Kuyruk ─────────────

    /// <summary>Seçili uzak satırları indirme kuyruğuna ekler (bağlantılar ve kökler atlanır).</summary>
    public void EnqueueDownloads(IEnumerable<FileRow> rows)
    {
        if (!CanDownload) return;
        string target = DownloadFolder;
        foreach (var r in rows)
        {
            if (r.IsLink || !RemotePathRules.TrySplit(r.Path, out var segs) || segs.Length < 2) continue;
            Queue.Add(new TransferItem(true, r.Name, r.IsDirectory) { Source = r.Path, Target = target });
        }
        StartRunner();
    }

    /// <summary>Yerel yolları (dosya veya klasör) gönderme kuyruğuna ekler (sürükle-bırak da buraya gelir).</summary>
    public void EnqueueUploads(IEnumerable<string> paths)
    {
        if (!CanUpload) return;
        foreach (var p in paths)
        {
            bool dir = Directory.Exists(p);
            if (!dir && !File.Exists(p)) continue;
            var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(p));
            if (name.Length == 0) continue; // sürücü kökü gönderilmez
            Queue.Add(new TransferItem(false, name, dir) { Source = p });
        }
        StartRunner();
    }

    private void ClearFinished()
    {
        foreach (var i in Queue.Where(i => !i.IsActive).ToList())
        {
            Queue.Remove(i);
            i.Dispose();
        }
    }

    /// <summary>Pencere kapanırken: bekleyen ve süren tüm aktarımları iptal eder.</summary>
    public void CancelAll()
    {
        foreach (var i in Queue.ToList())
            i.Cancel();
    }

    private void StartRunner()
    {
        if (_runner is { IsCompleted: false }) return;
        _runner = RunQueueAsync();
    }

    private async Task RunQueueAsync()
    {
        while (Queue.FirstOrDefault(i => i.State == TransferState.Waiting) is { } item)
        {
            item.State = TransferState.Running;
            item.Status = "Başlıyor…";
            try
            {
                if (item.IsDownload)
                    await RunDownloadAsync(item);
                else
                    await RunUploadAsync(item);
            }
            catch (RemoteFileException e)
            {
                // S6-0: klasör taranırken izin kalktı / bağlantı koptu: öğe başarısız, kuyruk sürer (takılı "Running" kalmaz).
                Fail(item, ViewerText.RemoteFileMessage(e.Reason));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ViewerLog.Error("Dosya aktarımı", e);
                Fail(item, ViewerText.RemoteFileMessage(RemoteFileReasons.Io));
            }
            catch (OperationCanceledException)
            {
                item.State = TransferState.Cancelled;
                item.Status = "İptal edildi";
            }
            catch (Exception e)
            {
                // S6-0: beklenmeyen hata kuyruk işleyicisini öldürmesin: logla, öğeyi başarısız say, sıradakine geç.
                ViewerLog.Error("Dosya aktarımı (beklenmeyen)", e);
                Fail(item, ViewerText.RemoteFileMessage(RemoteFileReasons.Io));
            }
            if (item.State == TransferState.Running)
                Fail(item, ViewerText.RemoteFileMessage(RemoteFileReasons.Io)); // güvenlik ağı: hiçbir öğe "Running"de kalmaz
        }
        try
        {
            if (Local.Path.Length > 0 && Directory.Exists(Local.Path)) await RefreshLocalAsync(); // inen dosyalar görünsün
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ViewerLog.Error("Yerel klasör yenilenemedi", e);
        }
    }

    private async Task RunDownloadAsync(TransferItem item)
    {
        var ct = item.Cts.Token;
        if (!item.IsFolder)
        {
            var r = await _remote.DownloadAsync(item.Source, item.Target, Progress(item, 0, 1), ct);
            Finish(item, r, 1, 1);
            return;
        }

        // Klasör: önce uzak ağaç listelenir (sınırlarla), sonra yeni bir yerel klasöre dosya dosya indirilir.
        item.Status = "Klasör taranıyor…";
        var files = new List<(string Remote, string[] Rel)>();
        int skipped = await WalkRemoteAsync(item.Source, [], files, 0, ct);
        string root = Core.Net.LocalDownloads.CreateUniqueFolder(item.Target, item.Name);
        int ok = 0, failed = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (remote, rel) = files[i];
            string folder = Core.Net.LocalDownloads.EnsureSubfolder(root, rel);
            var r = await _remote.DownloadAsync(remote, folder, Progress(item, i, files.Count), ct);
            if (r.Ok) ok++;
            else if (r.Reason == RemoteFileReasons.Cancelled) { Finish(item, r, i, files.Count); return; }
            else if (r.Reason is RemoteFileReasons.NoPermission or RemoteFileReasons.ConnectionLost) { Finish(item, r, i, files.Count); return; }
            else failed++;
        }
        item.SavedPath = root;
        FinishFolder(item, ok, failed + skipped);
    }

    /// <summary>Uzak klasörü özyinelemeli tarar; atlanan öğe sayısını döner (bağlantı, derinlik/adet sınırı, okunamayan).</summary>
    private async Task<int> WalkRemoteAsync(string path, string[] rel, List<(string Remote, string[] Rel)> files, int depth, CancellationToken ct)
    {
        if (depth > MaxFolderDepth) return 1;
        RemoteListing listing;
        try
        {
            listing = await _remote.ListAsync(path, ct);
        }
        catch (RemoteFileException e) when (e.Reason is not (RemoteFileReasons.NoPermission or RemoteFileReasons.ConnectionLost))
        {
            return 1;
        }
        int skipped = listing.Truncated ? 1 : 0;
        foreach (var e in listing.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e.IsLink) { skipped++; continue; }
            var child = RemotePathRules.Combine(path, e.Name);
            if (e.IsDirectory)
                skipped += await WalkRemoteAsync(child, [.. rel, e.Name], files, depth + 1, ct);
            else if (files.Count < MaxFolderFiles)
                files.Add((child, rel));
            else
                skipped++;
        }
        return skipped;
    }

    private async Task RunUploadAsync(TransferItem item)
    {
        var ct = item.Cts.Token;
        if (!item.IsFolder)
        {
            var r = await _remote.UploadAsync(item.Source, null, Progress(item, 0, 1), ct);
            Finish(item, r, 1, 1);
            return;
        }
        item.Status = "Klasör taranıyor…";
        var (files, skipped) = WalkLocal(item.Source, item.Name);
        int ok = 0, failed = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (path, remoteFolder) = files[i];
            var r = await _remote.UploadAsync(path, remoteFolder, Progress(item, i, files.Count), ct);
            if (r.Ok) ok++;
            else if (r.Reason is FileTransferReasons.Cancelled or FileTransferReasons.NoPermission or FileTransferReasons.ConnectionLost)
            {
                Finish(item, r, i, files.Count);
                return;
            }
            else failed++;
        }
        FinishFolder(item, ok, failed + skipped);
    }

    /// <summary>
    /// Yerel klasörü tarar: (dosya, uzak alt klasör "Proje/alt"). Bağlantılar, gizli/sistem öğeler, güvensiz adlar
    /// (karşı taraf zaten reddederdi) ve sınır aşımı atlanır.
    /// </summary>
    internal static (List<(string Path, string RemoteFolder)> Files, int Skipped) WalkLocal(string folder, string name)
    {
        var files = new List<(string, string)>();
        int skipped = 0;
        var stack = new Stack<(string Dir, string Remote, int Depth)>();
        stack.Push((folder, name, 0));
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = SkipLocal, RecurseSubdirectories = false };
        while (stack.Count > 0)
        {
            var (dir, remote, depth) = stack.Pop();
            if (!RemotePathRules.IsValid(remote)) { skipped++; continue; }
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; continue; }
            foreach (var e in entries)
            {
                if (!LocalDownloads.IsSafeName(e.Name)) { skipped++; continue; }
                if (e is DirectoryInfo)
                {
                    if (depth + 1 > MaxFolderDepth) { skipped++; continue; }
                    stack.Push((e.FullName, remote + "/" + e.Name, depth + 1));
                }
                else if (files.Count < MaxFolderFiles)
                    files.Add((e.FullName, remote));
                else
                    skipped++;
            }
        }
        return (files, skipped);
    }

    private IProgress<FileTransferProgress> Progress(TransferItem item, int index, int count) =>
        new InlineProgress(p =>
        {
            double f = p.Total > 0 ? Math.Clamp(p.Sent / (double)p.Total, 0, 1) : 0;
            double overall = count <= 1 ? f : (index + f) / count;
            string text = count <= 1
                ? p.Total > 0 ? $"{ViewerText.FormatBytes(p.Sent)} / {ViewerText.FormatBytes(p.Total)}" : "Başlıyor…"
                : $"{index + 1} / {count} dosya · {p.Name}";
            Post(() =>
            {
                if (item.State != TransferState.Running) return;
                item.Progress = overall;
                item.Status = text;
            });
        });

    private void Finish(TransferItem item, FileTransferResult r, int index, int count)
    {
        if (r.Ok)
        {
            item.State = TransferState.Done;
            item.Progress = 1;
            item.SavedPath = r.SavedPath;
            item.Status = item.IsDownload && r.SavedPath != null ? $"İndirildi: {System.IO.Path.GetFileName(r.SavedPath)}" : "Gönderildi";
            return;
        }
        if (r.Reason is FileTransferReasons.Cancelled)
        {
            item.State = TransferState.Cancelled;
            item.Status = count > 1 && index > 0 ? $"İptal edildi ({index} / {count} dosya aktarıldı)" : "İptal edildi";
            return;
        }
        Fail(item, item.IsDownload ? ViewerText.RemoteFileMessage(r.Reason) : ViewerText.FileMessage(r.Reason, r.Name));
    }

    private static void FinishFolder(TransferItem item, int ok, int problems)
    {
        item.Progress = 1;
        item.State = problems == 0 ? TransferState.Done : ok > 0 ? TransferState.Done : TransferState.Failed;
        item.Status = problems == 0
            ? $"{ok} dosya {(item.IsDownload ? "indirildi" : "gönderildi")}"
            : $"{ok} dosya {(item.IsDownload ? "indirildi" : "gönderildi")}, {problems} öğe atlandı";
    }

    private static void Fail(TransferItem item, string text)
    {
        item.State = TransferState.Failed;
        item.Status = text;
    }

    /// <summary>Oturum bitti: bekleyenler iptal, uzak bölme boşaltılır.</summary>
    public void OnDisconnected()
    {
        _disconnected = true;
        CancelAll();
        Remote.Rows.Clear();
        Remote.Message = "Bağlantı kesildi. Dosya yöneticisini kapatıp yeniden bağlanın.";
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanUpload));
    }

    private void OnPermissionsChanged() => Post(() =>
    {
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanUpload));
        UpdateRemoteNote();
        _ = OpenRemoteAsync(_remote.CanRead ? Remote.Path : "");
    });

    private void UpdateRemoteNote() =>
        RemoteNote = _remote.CanWrite ? ViewerText.RemoteUploadNote : ViewerText.RemoteNoWritePermission;

    /// <summary>UI iş parçacığına aktarır (uygulama yoksa — testler — hemen çalıştırır).</summary>
    private static void Post(Action a)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) a();
        else d.BeginInvoke(a);
    }

    // ───────────── Örnek kip (ekran görüntüleri) ─────────────

    internal void ShowLocalSample(string path, List<FileRow> rows)
    {
        Local.Path = path;
        Local.Location = path;
        Replace(Local.Rows, rows);
        OnPropertyChanged(nameof(DownloadFolder));
        OnPropertyChanged(nameof(DownloadFolderText));
    }

    internal void AddSampleTransfer(TransferItem item) => Queue.Add(item);

    // ───────────── Yerel dosya sistemi ─────────────

    private static List<FileRow> LocalRoots()
    {
        var rows = new List<FileRow>();
        void Folder(string label, Environment.SpecialFolder f)
        {
            var p = Environment.GetFolderPath(f);
            if (p.Length > 0 && Directory.Exists(p)) rows.Add(new FileRow { Name = label, Display = label, IsDirectory = true, Path = p });
        }
        Folder("Masaüstü", Environment.SpecialFolder.DesktopDirectory);
        Folder("Belgeler", Environment.SpecialFolder.MyDocuments);
        var dl = DefaultDownloadsFolder();
        if (Directory.Exists(dl)) rows.Add(new FileRow { Name = "İndirilenler", Display = "İndirilenler", IsDirectory = true, Path = dl });
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Yerel Disk" : d.VolumeLabel;
                rows.Add(new FileRow { Name = d.Name, Display = $"{label} ({d.Name.TrimEnd('\\')})", IsDirectory = true, Path = d.RootDirectory.FullName });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return rows;
    }

    private static List<FileRow> LocalEntries(string path)
    {
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        return new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts)
            .Where(e => !e.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || !e.Name.StartsWith('.'))
            .Select(e => new FileRow
            {
                Name = e.Name,
                Display = e.Name,
                IsDirectory = e is DirectoryInfo,
                IsLink = e.LinkTarget != null,
                Size = e is FileInfo fi ? SafeLength(fi) : 0,
                Modified = new DateTimeOffset(e.LastWriteTimeUtc, TimeSpan.Zero),
                Path = e.FullName,
            })
            .OrderByDescending(r => r.IsDirectory)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(5000)
            .ToList();
    }

    private static long SafeLength(FileInfo f)
    {
        try { return f.Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    internal static string DefaultDownloadsFolder() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    private static void Replace(ObservableCollection<FileRow> target, List<FileRow> rows)
    {
        target.Clear();
        foreach (var r in rows) target.Add(r);
    }

    private sealed class InlineProgress(Action<FileTransferProgress> report) : IProgress<FileTransferProgress>
    {
        public void Report(FileTransferProgress value) => report(value);
    }
}
