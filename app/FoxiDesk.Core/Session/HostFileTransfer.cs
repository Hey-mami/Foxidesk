using System.Security.Cryptography;
using System.Text;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

/// <summary>
/// Host tarafında gelen dosya aktarımı (S3-2, docs/protocol.md §4.2). Yalnızca oturumun okuma döngüsünden,
/// sırayla çağrılır (kilit gerekmez). Oturum başına en fazla bir etkin aktarım; ikinci teklif "busy".
/// Ağdan gelen her alan düşman kabul edilir: ad <see cref="FileNameRules"/>, boyut ≤ 4 GiB, parçalar sıralı ve
/// pencere içinde olmalı. SHA-256 artımlı hesaplanır ve FILE_DONE'da karşılaştırılır; iptal, hata ve bağlantı
/// kopmasında kısmi dosya <see cref="IFileSink.Abort"/> ile silinir.
/// </summary>
internal sealed class HostFileTransfer
{
    private const int MaxClosedIds = 256;

    private readonly PeerConnection _conn;
    private readonly IFileReceiver? _receiver;
    private readonly Action<string, string> _audit;
    private readonly Action<FileActivity>? _activity;
    /// <summary>S5-2: host kullanıcısı iptal istedi (UI iş parçacığından); okuma döngüsü bir sonraki parçada uygular.</summary>
    private volatile bool _cancelRequested;
    private readonly HashSet<uint> _closedIds = [];
    private readonly Queue<uint> _closedOrder = new();
    private Incoming? _active;

    private sealed class Incoming(uint id, string name, long size, string sha256Hex, IFileSink sink) : IDisposable
    {
        public uint Id { get; } = id;
        public string Name { get; } = name;
        public long Size { get; } = size;
        public string Sha256Hex { get; } = sha256Hex;
        public IFileSink Sink { get; } = sink;
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long Received { get; set; }
        public long LastAck { get; set; }

        public void Dispose()
        {
            Hash.Dispose();
            Sink.Dispose();
        }
    }

    /// <param name="audit">(olay, ayrıntı): "file_received" / "file_rejected"; ayrıntıda yalnızca güvenli ad (veya ad özeti) ve boyut.</param>
    /// <param name="activity">S5-2: bant için aktarım durumu (okuma iş parçacığından).</param>
    public HostFileTransfer(PeerConnection conn, IFileReceiver? receiver, Action<string, string> audit, Action<FileActivity>? activity = null)
    {
        _conn = conn;
        _receiver = receiver;
        _audit = audit;
        _activity = activity;
    }

    /// <summary>
    /// S5-2: host kullanıcısı süren alımı iptal etti (herhangi bir iş parçacığından). Viewer'dan gelen bir sonraki parçada
    /// kısmi dosya silinir ve viewer'a <c>FILE_RESULT cancelled</c> gider. Etkin aktarım yoksa etkisiz.
    /// </summary>
    public void RequestCancel()
    {
        if (Volatile.Read(ref _active) is not null)
            _cancelRequested = true;
    }

    /// <summary>Test/tanılama: etkin aktarım var mı.</summary>
    internal bool HasActive => _active is not null;

    /// <summary>FILE_OFFER / FILE_CHUNK / FILE_DONE / FILE_CANCEL işler. Protokol ihlalinde <see cref="ProtocolException"/>.</summary>
    public async ValueTask HandleAsync(Frame f, Permissions? perms)
    {
        switch (f.Type)
        {
            case MessageType.FileOffer:
                await OnOfferAsync(FileMessages.DecodeOffer(f.Payload), perms).ConfigureAwait(false);
                break;
            case MessageType.FileChunk:
                await OnChunkAsync(FileMessages.DecodeChunk(f.Payload)).ConfigureAwait(false);
                break;
            case MessageType.FileDone:
                await OnDoneAsync(Messages.DecodeU32(f.Payload)).ConfigureAwait(false);
                break;
            case MessageType.FileCancel:
                await OnCancelAsync(Messages.DecodeU32(f.Payload)).ConfigureAwait(false);
                break;
            default:
                throw new ProtocolException("Viewer'dan beklenmeyen dosya mesajı.");
        }
    }

    /// <summary>Oturum bitiyor: etkin aktarım varsa kısmi dosyayı siler ve denetim kaydı yazar. İstisna fırlatmaz.</summary>
    public void AbortActive(string reason)
    {
        if (_active is not { } a)
            return;
        _active = null;
        try
        {
            AbortSink(a);
            Report(a, FileActivityState.Finished, TextSanitizer.ReasonCode(reason));
            _audit("file_rejected", Detail(TextSanitizer.ReasonCode(reason), a.Size, a.Name));
        }
        catch (Exception ex)
        {
            CoreLog.Warn("file abort failed", ex);
        }
    }

    // ── FILE_OFFER ───────────────────────────────────────────────────────────
    private async ValueTask OnOfferAsync(FileOfferMessage o, Permissions? perms)
    {
        if (_active is { } cur && cur.Id == o.Id || _closedIds.Contains(o.Id))
            throw new ProtocolException("FILE_OFFER kimliği yeniden kullanıldı.");

        string? reject = null;
        string[] folder = [];
        if (perms?.FileTransfer != true)
            reject = FileTransferReasons.NoPermission;
        else if (_active is not null)
            reject = FileTransferReasons.Busy;
        else if (o.Size > ProtocolLimits.MaxFileSize)
            reject = FileTransferReasons.TooLarge;
        else if (!FileNameRules.IsSafe(o.Name) || o.Dir is not null && !RemotePathRules.TrySplit(o.Dir, out folder))
            reject = FileTransferReasons.BadName;
        else if (_receiver is null)
            reject = FileTransferReasons.Rejected;
        if (reject is not null)
        {
            // Güvenli olmayan ad loga yazılmaz; yalnızca özeti (eşleştirme için).
            string name = FileNameRules.IsSafe(o.Name) ? o.Name : NameHash(o.Name);
            await RejectAsync(o.Id, reject, (long)Math.Min(o.Size, long.MaxValue), name).ConfigureAwait(false);
            return;
        }

        long size = (long)o.Size;
        IFileSink sink;
        try
        {
            sink = folder.Length == 0 ? _receiver!.Begin(o.Name, size, o.Sha256Hex) : _receiver!.Begin(o.Name, folder, size, o.Sha256Hex);
        }
        catch (NotSupportedException)
        {
            await RejectAsync(o.Id, FileTransferReasons.Rejected, size, o.Name).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLog.Warn("file receiver begin failed", ex);
            await RejectAsync(o.Id, FileTransferReasons.Io, size, o.Name).ConfigureAwait(false);
            return;
        }

        var a = new Incoming(o.Id, o.Name, size, o.Sha256Hex, sink);
        long offset;
        try
        {
            offset = SeedResume(a);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            CoreLog.Warn("file resume read failed", ex);
            AbortSink(a);
            await RejectAsync(o.Id, FileTransferReasons.Io, size, o.Name).ConfigureAwait(false);
            return;
        }
        a.Received = a.LastAck = offset;
        _cancelRequested = false;
        _active = a;
        Report(a, FileActivityState.Started, null);
        await _conn.SendAsync(MessageType.FileAccept,
            FileMessages.EncodeOffset(new FileOffsetMessage(o.Id, (ulong)offset))).ConfigureAwait(false);
    }

    /// <summary>Alıcı önceki denemeden kalan veri verdiyse (devam) onu özete katar; devam ofsetini döner.</summary>
    private static long SeedResume(Incoming a)
    {
        var data = a.Sink.Data;
        long existing = data.Length;
        if (existing > a.Size)
        {
            data.SetLength(0);
            existing = 0;
        }
        if (existing > 0)
        {
            data.Position = 0;
            var buf = new byte[ProtocolLimits.MaxFileChunkData];
            long left = existing;
            while (left > 0)
            {
                int n = data.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0)
                    throw new IOException("Kısmi dosya beklenenden kısa.");
                a.Hash.AppendData(buf, 0, n);
                left -= n;
            }
        }
        data.Position = existing;
        return existing;
    }

    // ── FILE_CHUNK ───────────────────────────────────────────────────────────
    private async ValueTask OnChunkAsync(FileChunkMessage c)
    {
        if (_active is not { } a || a.Id != c.Id)
        {
            if (_closedIds.Contains(c.Id))
                return; // iptal/hata sonrası yolda kalmış parça
            throw new ProtocolException("Bilinmeyen aktarım için FILE_CHUNK.");
        }
        long len = c.Data.Length;
        if (c.Offset != (ulong)a.Received)
            throw new ProtocolException("FILE_CHUNK ofseti sıralı değil.");
        if (a.Received + len > a.Size)
            throw new ProtocolException("FILE_CHUNK dosya boyutunu aşıyor.");
        if (a.Received + len - a.LastAck > ProtocolLimits.FileWindowBytes)
            throw new ProtocolException("FILE_CHUNK akış penceresini aşıyor.");
        if (_cancelRequested)
        {
            await FailActiveAsync(a, FileTransferReasons.Cancelled).ConfigureAwait(false);
            return;
        }

        try
        {
            a.Sink.Data.Write(c.Data.Span);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            CoreLog.Warn("file write failed", ex);
            await FailActiveAsync(a, FileTransferReasons.Io).ConfigureAwait(false);
            return;
        }
        a.Hash.AppendData(c.Data.Span);
        a.Received += len;
        if (a.Received - a.LastAck >= ProtocolLimits.FileAckEveryBytes)
        {
            a.LastAck = a.Received;
            Report(a, FileActivityState.Progress, null);
            await _conn.SendAsync(MessageType.FileAck,
                FileMessages.EncodeOffset(new FileOffsetMessage(a.Id, (ulong)a.Received))).ConfigureAwait(false);
        }
    }

    // ── FILE_DONE ────────────────────────────────────────────────────────────
    private async ValueTask OnDoneAsync(uint id)
    {
        if (_active is not { } a || a.Id != id)
        {
            if (_closedIds.Contains(id))
                return;
            throw new ProtocolException("Bilinmeyen aktarım için FILE_DONE.");
        }
        if (a.Received != a.Size)
            throw new ProtocolException("FILE_DONE dosya tamamlanmadan geldi.");
        if (_cancelRequested)
        {
            await FailActiveAsync(a, FileTransferReasons.Cancelled).ConfigureAwait(false);
            return;
        }

        byte[] actual = a.Hash.GetHashAndReset();
        byte[] expected = Convert.FromHexString(a.Sha256Hex);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            await FailActiveAsync(a, FileTransferReasons.HashMismatch).ConfigureAwait(false);
            return;
        }

        string saved;
        try
        {
            a.Sink.Data.Flush();
            saved = a.Sink.Commit();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLog.Warn("file commit failed", ex);
            await FailActiveAsync(a, FileTransferReasons.Io).ConfigureAwait(false);
            return;
        }
        Close(a);
        a.Dispose();
        Report(a, FileActivityState.Finished, null);
        _audit("file_received", Detail(null, a.Size, string.IsNullOrEmpty(saved) ? a.Name : saved));
        await _conn.SendAsync(MessageType.FileResult,
            FileMessages.EncodeResult(new FileResultMessage(a.Id, true, null))).ConfigureAwait(false);
    }

    // ── FILE_CANCEL ──────────────────────────────────────────────────────────
    private async ValueTask OnCancelAsync(uint id)
    {
        if (_active is not { } a || a.Id != id)
            return; // zaten bitmiş/reddedilmiş aktarım: yok say
        await FailActiveAsync(a, FileTransferReasons.Cancelled).ConfigureAwait(false);
    }

    // ── Yardımcılar ──────────────────────────────────────────────────────────
    private async ValueTask FailActiveAsync(Incoming a, string reason)
    {
        Close(a);
        AbortSink(a);
        Report(a, FileActivityState.Finished, reason);
        _audit("file_rejected", Detail(reason, a.Size, a.Name));
        await _conn.SendAsync(MessageType.FileResult,
            FileMessages.EncodeResult(new FileResultMessage(a.Id, false, reason))).ConfigureAwait(false);
    }

    private async ValueTask RejectAsync(uint id, string reason, long size, string auditName)
    {
        Remember(id);
        _audit("file_rejected", Detail(reason, size, auditName));
        await _conn.SendAsync(MessageType.FileResult,
            FileMessages.EncodeResult(new FileResultMessage(id, false, reason))).ConfigureAwait(false);
    }

    private void Close(Incoming a)
    {
        if (ReferenceEquals(_active, a))
            _active = null;
        Remember(a.Id);
    }

    private void Report(Incoming a, FileActivityState state, string? reason)
    {
        if (_activity is not { } cb)
            return;
        try { cb(new FileActivity(FileDirection.FromViewer, state, a.Name, a.Size, a.Received, reason)); }
        catch (Exception ex) { CoreLog.Warn("file activity handler failed", ex); }
    }

    private void Remember(uint id)
    {
        if (!_closedIds.Add(id))
            return;
        _closedOrder.Enqueue(id);
        if (_closedOrder.Count > MaxClosedIds)
            _closedIds.Remove(_closedOrder.Dequeue());
    }

    private static void AbortSink(Incoming a)
    {
        try { a.Sink.Abort(); }
        catch (Exception ex) { CoreLog.Warn("file sink abort failed", ex); }
        try { a.Dispose(); }
        catch (Exception ex) { CoreLog.Warn("file sink dispose failed", ex); }
    }

    /// <summary>Güvenli olmayan adın kısa özeti (loga ham ad yazılmaz).</summary>
    private static string NameHash(string name) =>
        "#" + Hex.Lower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];

    private static string Detail(string? reason, long size, string name) =>
        (reason is null ? "" : "reason=" + reason + ";") + "size=" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";name=" + name;
}
