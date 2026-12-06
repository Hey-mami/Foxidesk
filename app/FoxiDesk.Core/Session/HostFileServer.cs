using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

/// <summary>
/// S5-2: host tarafında dosya göz atma ve indirme (docs/protocol.md §4.2.1). Mesajlar okuma döngüsünden gelir; dosya
/// sistemi işleri (listeleme, okuma) ayrı görevlerde çalışır ki okuma döngüsü (girdi, ACK) beklemesin.
/// - İzin: her istekte yeniden denetlenir ("Dosya alabilir" oturum sırasında kapatılabilir; kapanınca süren indirme
///   "no_permission" ile durur).
/// - Aynı anda en fazla bir listeleme ve bir indirme ("busy").
/// - Akış denetimi: viewer'ın FS_ACK ile onaylamadığı en fazla 1 MiB; FS_CHUNK düşük öncelikli.
/// - Yollar <see cref="HostFileBrowser"/> ile çözülür (kök dışı yok, bağlantı izlenmez, gizli/sistem yok).
/// - Denetim kaydı: "file_browse" (oturumda ilk listeleme; yol yazılmaz), "file_sent" / "file_send_failed" (ad + boyut).
/// </summary>
internal sealed class HostFileServer
{
    private readonly PeerConnection _conn;
    private readonly IFileRoots? _roots;
    private readonly Func<bool> _allowed;
    private readonly Action<string, string> _audit;
    private readonly Action<FileActivity>? _activity;
    private readonly CancellationToken _session;
    private readonly Lock _lock = new();
    private Outgoing? _dl;
    private Task? _dlTask, _listTask;
    private bool _listing; // _lock altında: listeleme yanıtı henüz hazırlanıyor
    private uint _lastGetId;
    private bool _anyGet;
    private int _browsed;
    private volatile bool _stopped;

    private sealed class Outgoing(uint id, string name, CancellationToken session) : IDisposable
    {
        public uint Id { get; } = id;
        public string Name { get; } = name;
        public CancellationTokenSource Cts { get; } = CancellationTokenSource.CreateLinkedTokenSource(session);
        public long Size;
        public long Sent;
        public long Acked;
        public volatile string? CancelReason;
        private TaskCompletionSource _ackChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AckChanged => Volatile.Read(ref _ackChanged).Task;

        public void SignalAck() =>
            Interlocked.Exchange(ref _ackChanged, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

        public void Cancel(string reason)
        {
            CancelReason ??= reason;
            try { Cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose() => Cts.Dispose();
    }

    /// <param name="allowed">Şu an "Dosya alabilir" izni var mı (oturumun güncel izinleri).</param>
    /// <param name="audit">(olay, ayrıntı) — ayrıntıda yalnızca güvenli ad ve boyut; yol asla.</param>
    /// <param name="activity">Bant için aktarım durumu (gönderici görevden).</param>
    public HostFileServer(PeerConnection conn, IFileRoots? roots, Func<bool> allowed, Action<string, string> audit,
        Action<FileActivity>? activity, CancellationToken session)
    {
        _conn = conn;
        _roots = roots;
        _allowed = allowed;
        _audit = audit;
        _activity = activity;
        _session = session;
    }

    /// <summary>Test/tanılama: süren indirme var mı.</summary>
    internal bool HasActiveDownload
    {
        get { lock (_lock) return _dl is not null; }
    }

    public static bool IsFsType(MessageType t) => t is >= MessageType.FsListRequest and <= MessageType.FsPerms;

    /// <summary>Okuma döngüsünden. Protokol ihlalinde <see cref="ProtocolException"/>.</summary>
    public async ValueTask HandleAsync(Frame f)
    {
        switch (f.Type)
        {
            case MessageType.FsListRequest:
                await OnListRequestAsync(FsMessages.DecodeListRequest(f.Payload)).ConfigureAwait(false);
                break;
            case MessageType.FsGet:
                await OnGetAsync(FsMessages.DecodeGet(f.Payload)).ConfigureAwait(false);
                break;
            case MessageType.FsAck:
                OnAck(FileMessages.DecodeOffset(f.Payload));
                break;
            case MessageType.FsCancel:
                OnCancel(Messages.DecodeU32(f.Payload));
                break;
            default:
                throw new ProtocolException("Viewer'dan beklenmeyen dosya göz atma mesajı.");
        }
    }

    /// <summary>Süren indirmeyi durdurur (host kullanıcısı iptal etti veya izin kapandı). Herhangi bir iş parçacığından.</summary>
    public void CancelDownload(string reason)
    {
        Outgoing? o;
        lock (_lock)
            o = _dl;
        o?.Cancel(reason);
    }

    /// <summary>Oturum bitti: süren işleri durdurur ve (kısa süre) bekler. İstisna fırlatmaz.</summary>
    public async Task StopAsync()
    {
        _stopped = true;
        CancelDownload(RemoteFileReasons.ConnectionLost);
        Task?[] tasks;
        lock (_lock)
            tasks = [_dlTask, _listTask];
        foreach (var t in tasks)
        {
            if (t is null)
                continue;
            try { await t.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { CoreLog.Warn("file server task did not stop", ex); }
        }
    }

    // ── FS_LIST_REQ ──────────────────────────────────────────────────────────
    private async ValueTask OnListRequestAsync((uint Req, string Path) r)
    {
        string? reject = null;
        if (_roots is null)
            reject = RemoteFileReasons.Unsupported;
        else if (!_allowed())
            reject = RemoteFileReasons.NoPermission;
        else
        {
            lock (_lock)
            {
                if (_listing && _listTask is { IsCompleted: false })
                    reject = RemoteFileReasons.Busy;
                else
                    (_listing, _listTask) = (true, Task.Run(() => ListAsync(r.Req, r.Path), CancellationToken.None));
            }
        }
        if (reject is not null)
            await SendSafeAsync(MessageType.FsList, FsMessages.EncodeList(new FsListMessage(r.Req, false, "", [], false, reject)))
                .ConfigureAwait(false);
    }

    private async Task ListAsync(uint req, string path)
    {
        FsListMessage msg;
        try
        {
            msg = List(req, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            msg = new FsListMessage(req, false, path, [], false, RemoteFileReasons.Io);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // S6-0: beklenmeyen hata (platform/kök sağlayıcı) viewer'ı 30 sn bekletmesin: hemen "io" yanıtı.
            // Logda yol yok: CoreLog yalnızca istisna türünü yazar (ileti yol içerebilir).
            CoreLog.Warn("file list failed unexpectedly", ex);
            msg = new FsListMessage(req, false, path, [], false, RemoteFileReasons.Io);
        }
        if (msg.Ok && Interlocked.Exchange(ref _browsed, 1) == 0)
            _audit("file_browse", "");
        // Uzun bir listeleme bittiğinde izin kapanmış olabilir: sonucu gönderme.
        if (!_allowed())
            msg = new FsListMessage(req, false, path, [], false, RemoteFileReasons.NoPermission);
        // Yanıttan ÖNCE: viewer yanıtı alır almaz sonraki isteği gönderebilir; görev henüz bitmedi diye "busy" dönülmesin.
        lock (_lock) _listing = false;
        await SendSafeAsync(MessageType.FsList, FsMessages.EncodeList(msg)).ConfigureAwait(false);
    }

    private FsListMessage List(uint req, string path)
    {
        var roots = _roots!;
        if (path.Length == 0)
            return new FsListMessage(req, true, "", HostFileBrowser.ListRoots(roots), false, null);
        var resolved = HostFileBrowser.Resolve(roots, path, out var reason);
        if (resolved is null)
            return new FsListMessage(req, false, path, [], false, reason);
        if (!resolved.IsDirectory)
            return new FsListMessage(req, false, path, [], false, RemoteFileReasons.WrongType);
        var entries = HostFileBrowser.ListDirectory(roots, resolved.FullPath, out bool more);
        return new FsListMessage(req, true, path, entries, more, null);
    }

    // ── FS_GET ───────────────────────────────────────────────────────────────
    private async ValueTask OnGetAsync((uint Id, string Path) g)
    {
        Outgoing? o = null;
        string? reject = null;
        // Güvenli olmayan son parça loga/aktarım adına yazılmaz (özet).
        string name = RemotePathRules.TrySplit(g.Path, out var segs) && segs.Length > 0 ? segs[^1] : NameHash(g.Path);
        lock (_lock)
        {
            if (_anyGet && g.Id <= _lastGetId)
                throw new ProtocolException("FS_GET kimliği yeniden kullanıldı.");
            _anyGet = true;
            _lastGetId = g.Id;
            if (_roots is null)
                reject = RemoteFileReasons.Unsupported;
            else if (!_allowed())
                reject = RemoteFileReasons.NoPermission;
            else if (_dl is not null)
                reject = RemoteFileReasons.Busy;
            else if (!_stopped)
            {
                o = new Outgoing(g.Id, name, _session);
                _dl = o;
                _dlTask = Task.Run(() => SendFileAsync(o, g.Path), CancellationToken.None);
            }
            else
                reject = RemoteFileReasons.ConnectionLost;
        }
        if (reject is not null)
        {
            _audit("file_send_failed", Detail(reject, 0, name));
            await SendSafeAsync(MessageType.FsEnd, FsMessages.EncodeEnd(new FsEndMessage(g.Id, false, null, reject))).ConfigureAwait(false);
        }
    }

    private async Task SendFileAsync(Outgoing o, string path)
    {
        string? fail = null;
        bool started = false;
        var ct = o.Cts.Token;
        try
        {
            var resolved = HostFileBrowser.Resolve(_roots!, path, out var reason);
            if (resolved is null)
                fail = reason;
            else if (resolved.IsDirectory)
                fail = RemoteFileReasons.WrongType;
            else
            {
                var fs = new FileStream(resolved.FullPath, new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.ReadWrite | FileShare.Delete, // açık (ör. günlük) dosyalar da okunabilsin
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                });
                await using (fs.ConfigureAwait(false))
                {
                    long size = fs.Length;
                    o.Size = size;
                    if (size > ProtocolLimits.MaxFileSize)
                        fail = RemoteFileReasons.TooLarge;
                    else
                    {
                        await _conn.SendAsync(MessageType.FsFile, FsMessages.EncodeFile(new FsFileMessage(o.Id, o.Name, (ulong)size)), ct)
                            .ConfigureAwait(false);
                        started = true;
                        Report(o, FileActivityState.Started, null);
                        string hash = await StreamAsync(o, fs, size, ct).ConfigureAwait(false);
                        await _conn.SendAsync(MessageType.FsEnd, FsMessages.EncodeEnd(new FsEndMessage(o.Id, true, hash, null)), ct)
                            .ConfigureAwait(false);
                        _audit("file_sent", Detail(null, size, o.Name));
                        Report(o, FileActivityState.Finished, null);
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (o.Cts.IsCancellationRequested)
        {
            fail = o.CancelReason ?? RemoteFileReasons.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (_conn.IsDisposed || _session.IsCancellationRequested)
                fail = RemoteFileReasons.ConnectionLost;
            else
            {
                CoreLog.Warn("file read failed", ex);
                fail = RemoteFileReasons.Io;
            }
        }
        catch (ObjectDisposedException)
        {
            fail = RemoteFileReasons.ConnectionLost;
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_dl, o))
                    _dl = null;
            }
            o.Dispose();
        }

        fail ??= RemoteFileReasons.Io;
        _audit("file_send_failed", Detail(fail, o.Size, o.Name));
        if (started)
            Report(o, FileActivityState.Finished, fail);
        if (fail != RemoteFileReasons.ConnectionLost)
            await SendSafeAsync(MessageType.FsEnd, FsMessages.EncodeEnd(new FsEndMessage(o.Id, false, null, fail))).ConfigureAwait(false);
    }

    /// <summary>Dosyayı pencere içinde parça parça gönderir; SHA-256 (küçük harf hex) döner.</summary>
    private async Task<string> StreamAsync(Outgoing o, FileStream fs, long size, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[ProtocolLimits.MaxFileChunkData];
        long lastReport = 0;
        while (Volatile.Read(ref o.Sent) < size)
        {
            ct.ThrowIfCancellationRequested();
            long at = Volatile.Read(ref o.Sent);
            int n = (int)Math.Min(buf.Length, size - at);
            while (true)
            {
                var changed = o.AckChanged; // koşuldan ÖNCE al: arada gelen ACK kaçmasın
                if (at + n - Volatile.Read(ref o.Acked) <= ProtocolLimits.FileWindowBytes)
                    break;
                await changed.WaitAsync(ct).ConfigureAwait(false);
            }
            int got = await fs.ReadAtLeastAsync(buf.AsMemory(0, n), n, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            if (got < n)
                throw new IOException("Dosya okunurken küçüldü.");
            hash.AppendData(buf, 0, n);
            Volatile.Write(ref o.Sent, at + n); // ACK doğrulaması: viewer bu parçayı onaylayabilir
            await _conn.SendLowPriorityAsync(MessageType.FsChunk, FileMessages.EncodeChunk(o.Id, (ulong)at, buf.AsSpan(0, n)), ct)
                .ConfigureAwait(false);
            if (at + n - lastReport >= 1024 * 1024)
            {
                lastReport = at + n;
                Report(o, FileActivityState.Progress, null);
            }
        }
        return Hex.Lower(hash.GetHashAndReset());
    }

    // ── FS_ACK / FS_CANCEL ───────────────────────────────────────────────────
    private void OnAck(FileOffsetMessage m)
    {
        Outgoing? o;
        lock (_lock)
        {
            o = _dl;
            if (o is null || o.Id != m.Id)
            {
                if (_anyGet && m.Id <= _lastGetId)
                    return; // bitmiş/iptal edilmiş indirme için yolda kalmış onay
                throw new ProtocolException("Bilinmeyen indirme için FS_ACK.");
            }
        }
        if (m.Offset < (ulong)Volatile.Read(ref o.Acked) || m.Offset > (ulong)Volatile.Read(ref o.Sent))
            throw new ProtocolException("FS_ACK ofseti geçersiz.");
        Volatile.Write(ref o.Acked, (long)m.Offset);
        o.SignalAck();
    }

    private void OnCancel(uint id)
    {
        Outgoing? o;
        lock (_lock)
            o = _dl;
        if (o is not null && o.Id == id)
            o.Cancel(RemoteFileReasons.Cancelled);
    }

    // ── Yardımcılar ──────────────────────────────────────────────────────────
    private async ValueTask SendSafeAsync(MessageType type, byte[] payload)
    {
        try
        {
            await _conn.SendAsync(type, payload).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Bağlantı koptu: oturum kapanıyor.
        }
    }

    private void Report(Outgoing o, FileActivityState state, string? reason)
    {
        if (_activity is not { } cb)
            return;
        try { cb(new FileActivity(FileDirection.ToViewer, state, o.Name, o.Size, Volatile.Read(ref o.Sent), reason)); }
        catch (Exception ex) { CoreLog.Warn("file activity handler failed", ex); }
    }

    private static string NameHash(string name) =>
        "#" + Hex.Lower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];

    private static string Detail(string? reason, long size, string name) =>
        (reason is null ? "" : "reason=" + reason + ";") + "size=" + size.ToString(CultureInfo.InvariantCulture) + ";name=" + name;
}
