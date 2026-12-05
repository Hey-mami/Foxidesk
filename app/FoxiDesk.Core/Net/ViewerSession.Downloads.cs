using System.Security.Cryptography;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

// S5-2: host dosyalarına göz atma ve indirme (docs/protocol.md §4.2.1).
public sealed partial class ViewerSession
{
    /// <summary>FS_LIST yanıtı için en uzun bekleme (yavaş ağ sürücüleri).</summary>
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(30);

    private readonly Lock _fsLock = new();
    private readonly Dictionary<uint, (string Path, TaskCompletionSource<RemoteListing> Tcs)> _lists = [];
    private uint _nextListReq;
    private uint _nextGetId;
    private IncomingDownload? _dl;
    private bool _fsClosed;

    private sealed class IncomingDownload(uint id, string expectedName, string folder, FileStream part, string partPath,
        IProgress<FileTransferProgress>? progress) : IDisposable
    {
        public uint Id { get; } = id;
        public string ExpectedName { get; } = expectedName;
        public string Folder { get; } = folder;
        public FileStream Part { get; } = part;
        public string PartPath { get; } = partPath;
        public IProgress<FileTransferProgress>? Progress { get; } = progress;
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public TaskCompletionSource<FileTransferResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name { get; set; } = expectedName;
        /// <summary>-1: FS_FILE henüz gelmedi.</summary>
        public long Size { get; set; } = -1;
        public long Received { get; set; }
        public long LastAck { get; set; }
        public bool Done { get; set; }

        public void Dispose()
        {
            Hash.Dispose();
            try { Part.Dispose(); }
            catch (IOException) { }
        }
    }

    /// <summary>Test kancası: false ise yerel yol denetimi atlanır (host doğrulamasını sınamak için).</summary>
    internal bool EnforceLocalPathRules { get; set; } = true;

    /// <summary>S5-2: host izinleri oturum sırasında değiştirdi (FS_PERMS). Okuma iş parçacığından.</summary>
    public event Action<Permissions>? PermissionsChanged;

    /// <summary>S5-2: host dosyalarına göz atılabilir mi (CONSENT/FS_PERMS <c>fileRead</c>).</summary>
    public bool CanBrowseRemote => Allowed(p => p.FileRead);

    private bool FsClosed
    {
        get { lock (_fsLock) return _fsClosed; }
    }

    /// <summary>S5-2: şu anda bir indirme sürüyor mu (oturum başına en fazla bir).</summary>
    public bool IsDownloading
    {
        get { lock (_fsLock) return _dl is not null; }
    }

    /// <summary>
    /// S5-2: uzak klasörü listeler ("" = kökler: sürücüler ve kullanıcı klasörleri). Yol "/" ayraçlı, her parça güvenli ad.
    /// Başarısızlıkta <see cref="RemoteFileException"/> (<see cref="RemoteFileReasons"/>): izin yoksa ağa bir şey gitmez.
    /// </summary>
    public async Task<RemoteListing> ListRemoteAsync(string path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (EnforceLocalPathRules && !RemotePathRules.IsValid(path))
            throw new RemoteFileException(RemoteFileReasons.BadPath);
        if (FsClosed)
            throw new RemoteFileException(RemoteFileReasons.ConnectionLost);
        if (!CanBrowseRemote)
            throw new RemoteFileException(RemoteFileReasons.NoPermission);
        var tcs = new TaskCompletionSource<RemoteListing>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint req;
        lock (_fsLock)
        {
            if (_fsClosed)
                throw new RemoteFileException(RemoteFileReasons.ConnectionLost);
            req = ++_nextListReq;
            _lists[req] = (path, tcs);
        }
        try
        {
            if (!await TrySendFileFrameAsync(MessageType.FsListRequest, FsMessages.EncodeListRequest(req, path), lowPriority: false, ct)
                    .ConfigureAwait(false))
                throw new RemoteFileException(RemoteFileReasons.ConnectionLost);
            try
            {
                return await tcs.Task.WaitAsync(ListTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new RemoteFileException(RemoteFileReasons.Timeout);
            }
        }
        finally
        {
            lock (_fsLock)
                _lists.Remove(req);
        }
    }

    /// <summary>
    /// S5-2: uzak dosyayı <paramref name="localFolder"/> klasörüne indirir (kullanıcının seçtiği klasör). Veri gizli bir
    /// <c>.part</c> dosyasına yazılır; host'un bildirdiği SHA-256 doğrulanınca son adına taşınır (var olan dosyanın üzerine
    /// yazılmaz: "ad (1).uzantı"; Windows'ta Mark-of-the-Web). Dosya asla açılmaz/çalıştırılmaz. Hiç istisna fırlatmaz:
    /// sonuç Ok (<see cref="FileTransferResult.SavedPath"/> dolu) veya <see cref="RemoteFileReasons"/> kodu.
    /// <paramref name="ct"/> iptali FS_CANCEL gönderir ("cancelled"). Aynı anda tek indirme ("busy").
    /// </summary>
    public async Task<FileTransferResult> DownloadFileAsync(string remotePath, string localFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(remotePath);
        ArgumentException.ThrowIfNullOrEmpty(localFolder);
        bool valid = RemotePathRules.TrySplit(remotePath, out var segs) && segs.Length >= 2;
        if (!valid && EnforceLocalPathRules)
            return FileTransferResult.Fail(RemotePathRules.LastSegment(remotePath), 0, RemoteFileReasons.BadPath);
        string name = valid ? segs[^1] : RemotePathRules.LastSegment(remotePath);
        if (FsClosed)
            return FileTransferResult.Fail(name, 0, RemoteFileReasons.ConnectionLost);
        if (!CanBrowseRemote)
            return FileTransferResult.Fail(name, 0, RemoteFileReasons.NoPermission);

        IncomingDownload d;
        lock (_fsLock)
        {
            if (_fsClosed)
                return FileTransferResult.Fail(name, 0, RemoteFileReasons.ConnectionLost);
            if (_dl is not null)
                return FileTransferResult.Fail(name, 0, RemoteFileReasons.Busy);
            FileStream part;
            string partPath;
            try
            {
                part = LocalDownloads.CreatePart(localFolder, 0, out partPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                CoreLog.Warn("download: local file could not be created", ex);
                return FileTransferResult.Fail(name, 0, RemoteFileReasons.Io);
            }
            d = new IncomingDownload(++_nextGetId, name, localFolder, part, partPath, progress);
            _dl = d;
        }

        try
        {
            progress?.Report(new FileTransferProgress(name, 0, 0, 0));
            if (!await TrySendFileFrameAsync(MessageType.FsGet, FsMessages.EncodeGet(d.Id, remotePath), lowPriority: false, ct)
                    .ConfigureAwait(false))
                Finish(d, FileTransferResult.Fail(name, 0, RemoteFileReasons.ConnectionLost));
            return await d.Result.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!d.Result.Task.IsCompleted)
            {
                await SendAsync(MessageType.FsCancel, Messages.EncodeU32(d.Id)).ConfigureAwait(false);
                try
                {
                    // Host "cancelled" ile yanıtlar; yanıt gelmezse yerelde bitir (geç gelen parçalar yok sayılır).
                    await d.Result.Task.WaitAsync(CancelResultWait, CancellationToken.None).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }
                Finish(d, FileTransferResult.Fail(d.Name, Math.Max(d.Size, 0), RemoteFileReasons.Cancelled));
            }
            var r = await d.Result.Task.ConfigureAwait(false);
            return r.Ok ? r : r with { Reason = RemoteFileReasons.Cancelled };
        }
    }

    /// <summary>Okuma döngüsünden: FS_LIST / FS_FILE / FS_CHUNK / FS_END / FS_PERMS.</summary>
    private async ValueTask HandleFsMessageAsync(Frame f)
    {
        switch (f.Type)
        {
            case MessageType.FsList:
                OnFsList(FsMessages.DecodeList(f.Payload));
                break;
            case MessageType.FsFile:
                OnFsFile(FsMessages.DecodeFile(f.Payload));
                break;
            case MessageType.FsChunk:
                await OnFsChunkAsync(FileMessages.DecodeChunk(f.Payload)).ConfigureAwait(false);
                break;
            case MessageType.FsEnd:
                OnFsEnd(FsMessages.DecodeEnd(f.Payload));
                break;
            case MessageType.FsPerms:
                bool fileRead = FsMessages.DecodePerms(f.Payload);
                if (_permissions is { } cur && cur.FileRead != fileRead)
                {
                    var next = cur with { FileRead = fileRead };
                    _permissions = next;
                    CoreLog.Raise(PermissionsChanged, next, nameof(PermissionsChanged));
                }
                break;
        }
    }

    private void OnFsList(FsListMessage m)
    {
        TaskCompletionSource<RemoteListing>? tcs;
        string path;
        lock (_fsLock)
        {
            if (m.Req > _nextListReq)
                throw new ProtocolException("İstenmemiş FS_LIST.");
            if (!_lists.Remove(m.Req, out var pending))
                return; // zaman aşımına uğramış / vazgeçilmiş istek
            (path, tcs) = pending;
        }
        if (!m.Ok)
        {
            tcs.TrySetException(new RemoteFileException(m.Reason ?? RemoteFileReasons.Io));
            return;
        }
        if (!string.Equals(m.Path, path, StringComparison.Ordinal))
            throw new ProtocolException("FS_LIST yolu istenen yolla aynı değil.");
        var entries = new List<RemoteEntry>(m.Entries.Count);
        foreach (var e in m.Entries)
        {
            DateTimeOffset? mtime = null;
            if (e.Mtime is long t && t is > -62_135_596_800 and < 253_402_300_800)
                mtime = DateTimeOffset.FromUnixTimeSeconds(t);
            // Kök listesinde öğeler her zaman klasör (kök) sayılır; ad = kök kimliği.
            bool dir = path.Length == 0 || e.Dir;
            entries.Add(new RemoteEntry(e.Name, dir, dir ? 0 : (long)Math.Min(e.Size, long.MaxValue), mtime, e.Link,
                path.Length == 0 ? e.Label ?? e.Name : null));
        }
        tcs.TrySetResult(new RemoteListing(path, entries, m.More));
    }

    private void OnFsFile(FsFileMessage m)
    {
        lock (_fsLock)
        {
            var d = ActiveDownload(m.Id, out bool late);
            if (d is null)
            {
                if (late)
                    return;
                throw new ProtocolException("Bilinmeyen indirme için FS_FILE.");
            }
            if (d.Size >= 0)
                throw new ProtocolException("İkinci FS_FILE.");
            // Host adı değiştiremez (kullanıcı "foto.jpg" seçti, "kurulum.exe" gelmesin); yalnızca büyük/küçük harf farkı.
            if (!FileNameRules.IsSafe(m.Name) || !string.Equals(m.Name, d.ExpectedName, StringComparison.OrdinalIgnoreCase))
                throw new ProtocolException("FS_FILE adı istenen dosyayla uyuşmuyor.");
            if (m.Size > (ulong)ProtocolLimits.MaxFileSize)
                throw new ProtocolException("FS_FILE boyutu sınırı aşıyor.");
            d.Name = m.Name;
            d.Size = (long)m.Size;
        }
    }

    private async ValueTask OnFsChunkAsync(FileChunkMessage c)
    {
        FileTransferProgress? report = null;
        bool ack = false, failed = false;
        IncomingDownload? d;
        lock (_fsLock)
        {
            d = ActiveDownload(c.Id, out bool late);
            if (d is null)
            {
                if (late)
                    return; // iptal/hata sonrası yolda kalmış parça
                throw new ProtocolException("Bilinmeyen indirme için FS_CHUNK.");
            }
            if (d.Size < 0)
                throw new ProtocolException("FS_FILE'dan önce FS_CHUNK.");
            long len = c.Data.Length;
            if (c.Offset != (ulong)d.Received)
                throw new ProtocolException("FS_CHUNK ofseti sıralı değil.");
            if (d.Received + len > d.Size)
                throw new ProtocolException("FS_CHUNK dosya boyutunu aşıyor.");
            if (d.Received + len - d.LastAck > ProtocolLimits.FileWindowBytes)
                throw new ProtocolException("FS_CHUNK akış penceresini aşıyor.");
            try
            {
                d.Part.Write(c.Data.Span);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                CoreLog.Warn("download: local write failed", ex);
                failed = true;
            }
            if (!failed)
            {
                d.Hash.AppendData(c.Data.Span);
                d.Received += len;
                if (d.Received - d.LastAck >= ProtocolLimits.FileAckEveryBytes)
                {
                    d.LastAck = d.Received;
                    ack = true;
                }
                report = new FileTransferProgress(d.Name, d.Received, d.Received, d.Size);
            }
        }
        if (failed)
        {
            // Yerel disk hatası (ör. dolu): host'a iptal, kısmi dosyayı sil.
            Finish(d, FileTransferResult.Fail(d.Name, d.Size, RemoteFileReasons.Io));
            await SendAsync(MessageType.FsCancel, Messages.EncodeU32(d.Id)).ConfigureAwait(false);
            return;
        }
        if (ack)
            await SendAsync(MessageType.FsAck, FileMessages.EncodeOffset(new FileOffsetMessage(d.Id, (ulong)report!.Sent))).ConfigureAwait(false);
        if (report is not null)
            d.Progress?.Report(report);
    }

    private void OnFsEnd(FsEndMessage m)
    {
        IncomingDownload? d;
        lock (_fsLock)
        {
            d = ActiveDownload(m.Id, out bool late);
            if (d is null)
            {
                if (late)
                    return;
                throw new ProtocolException("Bilinmeyen indirme için FS_END.");
            }
            if (m.Ok && (d.Size < 0 || d.Received != d.Size))
                throw new ProtocolException("FS_END dosya tamamlanmadan geldi.");
        }
        if (!m.Ok)
        {
            Finish(d, FileTransferResult.Fail(d.Name, Math.Max(d.Size, 0), m.Reason ?? RemoteFileReasons.Io));
            return;
        }

        lock (_fsLock)
        {
            if (d.Done)
                return;
            byte[] actual = d.Hash.GetHashAndReset();
            if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(m.Sha256Hex!)))
            {
                FinishLocked(d, FileTransferResult.Fail(d.Name, d.Size, RemoteFileReasons.HashMismatch));
                return;
            }
            string saved;
            try
            {
                d.Part.Flush(flushToDisk: true);
                d.Part.Dispose();
                saved = LocalDownloads.Commit(d.PartPath, d.Folder, d.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CoreLog.Warn("download: commit failed", ex);
                FinishLocked(d, FileTransferResult.Fail(d.Name, d.Size, RemoteFileReasons.Io));
                return;
            }
            d.Progress?.Report(new FileTransferProgress(d.Name, d.Size, d.Size, d.Size));
            FinishLocked(d, new FileTransferResult(d.Name, d.Size, true, null) { SavedPath = saved }, committed: true);
        }
    }

    /// <summary>Etkin indirme <paramref name="id"/> ise onu döner; değilse null ve <paramref name="late"/> = daha önce verilmiş bir kimlik.</summary>
    private IncomingDownload? ActiveDownload(uint id, out bool late)
    {
        late = id != 0 && id <= _nextGetId;
        return _dl is { } d && d.Id == id && !d.Done ? d : null;
    }

    private void Finish(IncomingDownload d, FileTransferResult r)
    {
        lock (_fsLock)
            FinishLocked(d, r);
    }

    private void FinishLocked(IncomingDownload d, FileTransferResult r, bool committed = false)
    {
        if (d.Done)
            return;
        d.Done = true;
        if (ReferenceEquals(_dl, d))
            _dl = null;
        d.Dispose();
        if (!committed)
            LocalDownloads.DeleteQuietly(d.PartPath);
        d.Result.TrySetResult(r);
    }

    /// <summary>Oturum kapandı: indirme "connection_lost", bekleyen listelemeler hata; yenileri başlatılamaz.</summary>
    private void FailFsTransfers()
    {
        IncomingDownload? d;
        List<TaskCompletionSource<RemoteListing>> lists;
        lock (_fsLock)
        {
            _fsClosed = true;
            d = _dl;
            lists = [.. _lists.Values.Select(v => v.Tcs)];
            _lists.Clear();
        }
        if (d is not null)
            Finish(d, FileTransferResult.Fail(d.Name, Math.Max(d.Size, 0), RemoteFileReasons.ConnectionLost));
        foreach (var t in lists)
            t.TrySetException(new RemoteFileException(RemoteFileReasons.ConnectionLost));
    }
}
