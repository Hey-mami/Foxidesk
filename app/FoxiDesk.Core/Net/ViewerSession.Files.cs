using System.Security.Cryptography;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

// S3-2: viewer → host dosya gönderimi (docs/protocol.md §4.2).
public sealed partial class ViewerSession
{
    /// <summary>FILE_CANCEL'dan sonra host'un FILE_RESULT'ını en fazla bu kadar bekle.</summary>
    private static readonly TimeSpan CancelResultWait = TimeSpan.FromSeconds(5);

    private readonly Lock _fileLock = new();
    private OutgoingFile? _file;
    private uint _nextFileId;
    private bool _filesClosed;

    private sealed class OutgoingFile(uint id, string name, long size, CancellationToken ct, string? dir = null)
    {
        public uint Id { get; } = id;
        /// <summary>S5-2: host'taki alt klasör ("a/b") veya null.</summary>
        public string? Dir { get; } = dir;
        public string Name { get; } = name;
        public long Size { get; } = size;
        public CancellationTokenSource Cts { get; } = CancellationTokenSource.CreateLinkedTokenSource(ct);
        public TaskCompletionSource<long> Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<FileTransferResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Gönderilmeye başlanan son baytın sonu (ACK doğrulaması için çerçeve yazılmadan önce artırılır).</summary>
        public long Sent;
        /// <summary>Host'un onayladığı ofset (FILE_ACCEPT / FILE_ACK).</summary>
        public long Acked;
        private TaskCompletionSource _ackChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AckChanged => Volatile.Read(ref _ackChanged).Task;

        public void SignalAck() =>
            Interlocked.Exchange(ref _ackChanged, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

        public void Finish(string reason) => Result.TrySetResult(FileTransferResult.Fail(Name, Size, reason));
    }

    // Test kancaları (internal): teklifi değiştirme (host doğrulamasını sınamak için), ham dosya mesajı gönderme/izleme.
    internal Func<FileOfferMessage, FileOfferMessage>? OfferHook { get; set; }
    internal Action<MessageType, byte[]>? FileMessageObserver { get; set; }
    internal ValueTask SendRawAsync(MessageType type, byte[] payload) => _conn.SendAsync(type, payload);

    /// <summary>Bir dosya gönderimi bitti (başarı, ret, iptal, bağlantı kopması). Gönderimi başlatan iş parçacığından tetiklenir.</summary>
    public event Action<FileTransferResult>? FileTransferFinished;

    /// <summary>Şu anda bir dosya gönderiliyor mu (v1: oturum başına en fazla bir).</summary>
    public bool IsSendingFile
    {
        get { lock (_fileLock) return _file is not null; }
    }

    /// <summary>
    /// Dosyayı host'a gönderir (S3-2): SHA-256 hesaplar, FILE_OFFER gönderir, FILE_ACCEPT'teki ofsetten (devam) başlayarak
    /// 64 KiB'lık parçaları düşük öncelikle gönderir (en fazla 1 MiB onaylanmamış), FILE_DONE ve FILE_RESULT'ı bekler.
    /// Hiç istisna fırlatmaz (yalnızca <paramref name="path"/> boşsa); sonuç <see cref="FileTransferResult"/>.
    /// İzin yoksa ("no_permission"), zaten bir gönderim sürüyorsa ("busy"), ad güvenli değilse ("bad_name"),
    /// dosya 4 GiB'tan büyükse ("too_large") veya okunamazsa ("io") ağa hiçbir şey gönderilmez.
    /// <paramref name="ct"/> veya <see cref="CancelFile"/> iptali FILE_CANCEL gönderir ("cancelled").
    /// </summary>
    public Task<FileTransferResult> SendFileAsync(string path, IProgress<FileTransferProgress>? progress, CancellationToken ct) =>
        SendFileAsync(path, null, progress, ct);

    /// <summary>
    /// S5-2: <see cref="SendFileAsync(string, IProgress{FileTransferProgress}?, CancellationToken)"/> gibi; dosya host'ta
    /// hedef klasörün altındaki <paramref name="remoteFolder"/> alt klasörüne yazılır (klasör gönderimi; "a/b", her parça
    /// güvenli ad olmalı, aksi "bad_name"). null/"" = hedef klasörün kendisi.
    /// </summary>
    public async Task<FileTransferResult> SendFileAsync(string path, string? remoteFolder, IProgress<FileTransferProgress>? progress, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string name = Path.GetFileName(path);
        if (!Allowed(p => p.FileTransfer))
            return Finished(FileTransferResult.Fail(name, 0, FileTransferReasons.NoPermission));
        if (!FileNameRules.IsSafe(name) || !string.IsNullOrEmpty(remoteFolder) && !RemotePathRules.IsValid(remoteFolder))
            return Finished(FileTransferResult.Fail(name, 0, FileTransferReasons.BadName));

        FileStream fs;
        try
        {
            fs = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            CoreLog.Warn("file open failed", ex);
            return Finished(FileTransferResult.Fail(name, 0, FileTransferReasons.Io));
        }

        await using (fs.ConfigureAwait(false))
        {
            long size = fs.Length;
            if (size > ProtocolLimits.MaxFileSize)
                return Finished(FileTransferResult.Fail(name, size, FileTransferReasons.TooLarge));

            OutgoingFile f;
            lock (_fileLock)
            {
                if (_file is not null)
                    return Finished(FileTransferResult.Fail(name, size, FileTransferReasons.Busy));
                if (_filesClosed)
                    return Finished(FileTransferResult.Fail(name, size, FileTransferReasons.ConnectionLost));
                f = new OutgoingFile(++_nextFileId, name, size, ct, string.IsNullOrEmpty(remoteFolder) ? null : remoteFolder);
                _file = f;
            }
            FileTransferResult result;
            try
            {
                result = await TransferAsync(f, fs, progress).ConfigureAwait(false);
            }
            finally
            {
                lock (_fileLock)
                {
                    if (ReferenceEquals(_file, f))
                        _file = null;
                }
                f.Cts.Dispose();
            }
            return Finished(result);
        }
    }

    /// <summary>Süren gönderimi iptal eder (FILE_CANCEL). Gönderim yoksa hiçbir şey yapmaz.</summary>
    public void CancelFile()
    {
        OutgoingFile? f;
        lock (_fileLock)
            f = _file;
        try { f?.Cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task<FileTransferResult> TransferAsync(OutgoingFile f, FileStream fs, IProgress<FileTransferProgress>? progress)
    {
        var ct = f.Cts.Token;
        bool offered = false;
        try
        {
            progress?.Report(new FileTransferProgress(f.Name, 0, 0, f.Size));
            string hash = Hex.Lower(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
            if (fs.Length != f.Size)
                return FileTransferResult.Fail(f.Name, f.Size, FileTransferReasons.Io); // okurken değişti

            offered = true;
            var offer = new FileOfferMessage(f.Id, f.Name, (ulong)f.Size, hash, f.Dir);
            if (OfferHook is { } hook)
                offer = hook(offer);
            if (!await TrySendFileFrameAsync(MessageType.FileOffer, FileMessages.EncodeOffer(offer), lowPriority: false, ct).ConfigureAwait(false))
                return Lost(f);

            await Task.WhenAny(f.Accepted.Task, f.Result.Task).WaitAsync(ct).ConfigureAwait(false);
            if (f.Result.Task.IsCompleted)
                return await f.Result.Task.ConfigureAwait(false);
            long offset = await f.Accepted.Task.ConfigureAwait(false);

            fs.Position = offset;
            Volatile.Write(ref f.Sent, offset);
            var buf = new byte[ProtocolLimits.MaxFileChunkData];
            while (f.Sent < f.Size)
            {
                ct.ThrowIfCancellationRequested();
                if (f.Result.Task.IsCompleted)
                    return await f.Result.Task.ConfigureAwait(false); // host aktarımı bitirdi (ör. io)
                int n = (int)Math.Min(buf.Length, f.Size - f.Sent);

                // Akış denetimi: onaylanmamış veri en fazla 1 MiB.
                while (true)
                {
                    var changed = f.AckChanged; // koşuldan ÖNCE al: arada gelen ACK kaçmasın
                    if (f.Sent + n - Volatile.Read(ref f.Acked) <= ProtocolLimits.FileWindowBytes)
                        break;
                    await Task.WhenAny(changed, f.Result.Task).WaitAsync(ct).ConfigureAwait(false);
                    if (f.Result.Task.IsCompleted)
                        return await f.Result.Task.ConfigureAwait(false);
                }

                await fs.ReadExactlyAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                long at = f.Sent;
                Volatile.Write(ref f.Sent, at + n); // ACK doğrulaması: host bu parçayı onaylayabilir
                if (!await TrySendFileFrameAsync(MessageType.FileChunk, FileMessages.EncodeChunk(f.Id, (ulong)at, buf.AsSpan(0, n)),
                        lowPriority: true, ct).ConfigureAwait(false))
                    return Lost(f);
                progress?.Report(new FileTransferProgress(f.Name, at + n, Volatile.Read(ref f.Acked), f.Size));
            }

            if (!await TrySendFileFrameAsync(MessageType.FileDone, Messages.EncodeU32(f.Id), lowPriority: false, ct).ConfigureAwait(false))
                return Lost(f);
            var result = await f.Result.Task.WaitAsync(ct).ConfigureAwait(false);
            if (result.Ok)
                progress?.Report(new FileTransferProgress(f.Name, f.Size, f.Size, f.Size));
            return result;
        }
        catch (OperationCanceledException) when (f.Cts.IsCancellationRequested)
        {
            return await CancelAsync(f, offered).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ağ hataları TrySendFileFrameAsync'te yakalanır: buraya yalnızca yerel dosya okuma hataları gelir.
            if (f.Result.Task.IsCompleted)
                return await f.Result.Task.ConfigureAwait(false);
            // Yerel dosya okunamadı veya kısaldı: host'taki kısmi dosya silinsin.
            CoreLog.Warn("file read failed", ex);
            if (offered)
                await CancelAsync(f, offered: true).ConfigureAwait(false);
            return FileTransferResult.Fail(f.Name, f.Size, FileTransferReasons.Io);
        }
    }

    /// <summary>Dosya çerçevesi gönderir; bağlantı koptuysa (G/Ç, kapatılmış akış, yazma zaman aşımı) false.</summary>
    private async ValueTask<bool> TrySendFileFrameAsync(MessageType type, byte[] payload, bool lowPriority, CancellationToken ct)
    {
        try
        {
            if (lowPriority)
                await _conn.SendLowPriorityAsync(type, payload, ct).ConfigureAwait(false);
            else
                await _conn.SendAsync(type, payload, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // kullanıcı iptali: FILE_CANCEL yolu
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Bağlantı koptu: host bir sonuç bildirdiyse o, yoksa connection_lost.</summary>
    private static FileTransferResult Lost(OutgoingFile f) =>
        f.Result.Task.IsCompletedSuccessfully ? f.Result.Task.Result : FileTransferResult.Fail(f.Name, f.Size, FileTransferReasons.ConnectionLost);

    private async Task<FileTransferResult> CancelAsync(OutgoingFile f, bool offered)
    {
        var cancelled = FileTransferResult.Fail(f.Name, f.Size, FileTransferReasons.Cancelled);
        if (!offered || f.Result.Task.IsCompleted)
            return f.Result.Task.IsCompletedSuccessfully ? f.Result.Task.Result : cancelled;
        await SendAsync(MessageType.FileCancel, Messages.EncodeU32(f.Id)).ConfigureAwait(false);
        try
        {
            // Host kısmi dosyayı silip "cancelled" ile yanıtlar; yanıtı bekle ki çağıran temizliği bilsin.
            var r = await f.Result.Task.WaitAsync(CancelResultWait).ConfigureAwait(false);
            return r.Ok ? r : cancelled;
        }
        catch (TimeoutException)
        {
            return cancelled;
        }
    }

    private FileTransferResult Finished(FileTransferResult r)
    {
        CoreLog.Raise(FileTransferFinished, r, nameof(FileTransferFinished));
        return r;
    }

    /// <summary>Okuma döngüsünden: host'un FILE_ACCEPT / FILE_ACK / FILE_RESULT / FILE_CANCEL mesajları.</summary>
    private void HandleFileMessage(Frame frame)
    {
        var p = frame.Payload;
        FileMessageObserver?.Invoke(frame.Type, p);
        OutgoingFile? f;
        lock (_fileLock)
            f = _file;
        switch (frame.Type)
        {
            case MessageType.FileAccept:
            {
                var m = FileMessages.DecodeOffset(p);
                if (f is null || f.Id != m.Id)
                    return; // vazgeçilmiş aktarım
                if (f.Accepted.Task.IsCompleted)
                    throw new ProtocolException("İkinci FILE_ACCEPT.");
                if (m.Offset > (ulong)f.Size)
                    throw new ProtocolException("FILE_ACCEPT ofseti dosya boyutunu aşıyor.");
                Volatile.Write(ref f.Acked, (long)m.Offset);
                f.Accepted.TrySetResult((long)m.Offset);
                break;
            }
            case MessageType.FileAck:
            {
                var m = FileMessages.DecodeOffset(p);
                if (f is null || f.Id != m.Id)
                    return;
                if (!f.Accepted.Task.IsCompleted || m.Offset < (ulong)Volatile.Read(ref f.Acked) || m.Offset > (ulong)Volatile.Read(ref f.Sent))
                    throw new ProtocolException("FILE_ACK ofseti geçersiz.");
                Volatile.Write(ref f.Acked, (long)m.Offset);
                f.SignalAck();
                break;
            }
            case MessageType.FileResult:
            {
                var m = FileMessages.DecodeResult(p);
                if (f is null || f.Id != m.Id)
                    return;
                f.Result.TrySetResult(new FileTransferResult(f.Name, f.Size, m.Ok, m.Reason));
                break;
            }
            case MessageType.FileCancel:
            {
                uint id = Messages.DecodeU32(p);
                if (f is not null && f.Id == id)
                    f.Finish(FileTransferReasons.Cancelled);
                break;
            }
        }
    }

    /// <summary>Oturum kapandı: süren gönderim "connection_lost" ile biter; yenisi başlatılamaz.</summary>
    private void FailFileTransfers()
    {
        OutgoingFile? f;
        lock (_fileLock)
        {
            _filesClosed = true;
            f = _file;
        }
        FailFsTransfers(); // S5-2: indirmeler ve bekleyen listelemeler
        f?.Finish(FileTransferReasons.ConnectionLost);
    }
}
