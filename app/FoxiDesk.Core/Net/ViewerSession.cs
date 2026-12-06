using System.Text;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

public sealed record TileUpdate(uint FrameNo, int ScreenWidth, int ScreenHeight,
                                IReadOnlyList<(PixelRect Rect, byte[] Jpeg)> Tiles);

/// <summary>
/// Viewer tarafında kurulmuş oturum. Olaylar okuma döngüsünün iş parçacığından tetiklenir; arayüz kendi
/// iş parçacığına aktarmalıdır. TILES için ACK, <see cref="TilesReceived"/> işleyicileri döndükten sonra
/// otomatik gönderilir (yavaş işleyici = doğal geri basınç). VIDEO_FRAME için ACK varışta, işleyicilerden önce gönderilir
/// (S7 P5; bkz. <see cref="VideoFrameReceived"/>).
/// Gönderme yöntemleri oturum kapandıktan sonra sessizce hiçbir şey yapmaz; izin verilmeyen girdi
/// (ör. control=false iken klavye) gönderilmez (host da ayrıca yok sayar).
/// </summary>
public sealed partial class ViewerSession : IAsyncDisposable
{
    private readonly PeerConnection _conn;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private Task? _runTask;
    private volatile Permissions? _permissions;
    private volatile bool _closing;
    /// <summary>Host'un bildirdiği kapanma nedeni (CLOSE veya reddedilen CONSENT).</summary>
    private volatile string? _peerReason;
    private bool _consentReceived;
    private int _closedRaised;
    private int _disposed;
    private readonly Timings _timings;
    private volatile VideoStreamConfig? _videoConfig;

    internal ViewerSession(PeerConnection conn, string targetId, SecureChannelResult channel, string peerName, Timings timings)
    {
        _conn = conn;
        _timings = timings;
        conn.RoundTripMeasured = rtt => CoreLog.Raise(RoundTripMeasured, rtt, nameof(RoundTripMeasured));
        TargetId = targetId;
        SecurityCode = channel.SecurityCode;
        PeerFingerprintHex = channel.PeerFingerprintHex;
        PeerName = peerName;
        _tls = channel.Stream;
    }

    public string TargetId { get; }
    public string SecurityCode { get; }
    public string PeerFingerprintHex { get; }
    public string PeerName { get; }
    public Permissions? Permissions => _permissions;

    /// <summary>Faz 7: bu viewer'ın HELLO'da ilan ettiği kodekler (tercih sırası; sonda her zaman "jpeg-tiles").</summary>
    public IReadOnlyList<string> LocalCodecs { get; internal init; } = [ProtocolLimits.CodecJpegTiles];

    /// <summary>Faz 7: host'un HELLO'da ilan ettiği kodekler (eski host: yalnızca "jpeg-tiles").</summary>
    public IReadOnlyList<string> PeerCodecs { get; internal init; } = [];

    /// <summary>Faz 7: son VIDEO_CONFIG; video akışı yoksa null (görüntü JPEG karolarla gelir).</summary>
    public VideoStreamConfig? VideoConfig => _videoConfig;

    /// <summary>Faz 7: etkin görüntü kodeği ("h264" veya "jpeg-tiles").</summary>
    public string Codec => _videoConfig?.Codec ?? ProtocolLimits.CodecJpegTiles;

    /// <summary>Faz 7: yumuşatılmış gidiş-dönüş süresi (PING/PONG, ~2 sn'de bir); henüz ölçülmediyse null.</summary>
    public TimeSpan? RoundTripTime => _conn.Rtt.Smoothed;

    /// <summary>Tanı (test): PING/PONG sayaçları.</summary>
    internal (int Sent, int Matched, int Unknown) RttCounters => _conn.Rtt.Counters;

    /// <summary>
    /// S4-2: host HELLO'da <c>caps.sas=true</c> bildirdi (servis modu + <c>SoftwareSASGeneration</c> ilkesi).
    /// Ctrl+Alt+Del düğmesi yalnızca bu true ve kontrol izni varken etkinleştirilmelidir.
    /// </summary>
    public bool HostSupportsSas { get; internal init; }

    /// <summary>S4-2: bu oturum katılımsız erişim şifresiyle istendi.</summary>
    public bool UnattendedRequested { get; internal init; }

    /// <summary>Test kancası: false ise izinsiz girdi de gönderilir (host'un yok saymasını sınamak için).</summary>
    internal bool EnforceLocalPermissions { get; set; } = true;

    public event Action<ConsentResult>? ConsentReceived;
    public event Action<IReadOnlyList<MonitorInfo>, int>? ScreenInfoReceived;
    public event Action<TileUpdate>? TilesReceived;
    public event Action<CursorState>? CursorReceived;
    public event Action<string>? ClipboardReceived;
    /// <summary>Faz 7: her RTT ölçümünde (okuma iş parçacığından).</summary>
    public event Action<TimeSpan>? RoundTripMeasured;
    /// <summary>Faz 7: video akışı (yeniden) başladı: çözücü bu ayarlarla oluşturulmalı; ardından ilk kare anahtar karedir.</summary>
    public event Action<VideoStreamConfig>? VideoConfigReceived;
    /// <summary>
    /// Faz 7: kodlanmış bir video karesi. S7 (P5): ACK kare varınca, işleyiciler çağrılmadan ÖNCE gönderilir (çözme süresi
    /// host'un döngüsünden çıkar). Geri basınç yine doğaldır: işleyiciler dönene kadar sonraki kare okunmaz/onaylanmaz;
    /// kareyi başka bir iş parçacığına devreden işleyici kendi kuyruğunu sınırlı tutmalı (doluysa beklemeli).
    /// Çözücü hata verirse <see cref="RequestKeyframeAsync"/> çağrılmalı.
    /// </summary>
    public event Action<VideoFrameUpdate>? VideoFrameReceived;
    /// <summary>S7: host'un saniyelik kodlama ölçümleri (VIDEO_STATS; yalnızca sayılar). Okuma iş parçacığından.</summary>
    public event Action<VideoStats>? VideoStatsReceived;
    /// <summary>Oturum bitti; parametre neden ("user", "rejected", "busy", "timeout", "connection_lost", "protocol", …). Bir kez tetiklenir.</summary>
    public event Action<string>? Closed;

    /// <summary>Okuma döngüsü; bağlantı kapanınca biter. Yalnızca bir kez çağrılabilir.</summary>
    public Task RunAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_runTask is not null)
                throw new InvalidOperationException("RunAsync zaten çağrıldı.");
            _runTask = RunCoreAsync(ct);
            return _runTask;
        }
    }

    private async Task RunCoreAsync(CancellationToken ct)
    {
        await Task.Yield();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        string reason = CloseReasons.Error;
        Task<string>? reader = null;
        Task? pinger = null;
        try
        {
            reader = ReadLoopAsync();
            pinger = _conn.PingLoopAsync(cts.Token, _timings.RttProbeInterval);
            var first = await Task.WhenAny(reader, pinger, Task.Delay(Timeout.Infinite, cts.Token)).ConfigureAwait(false);
            reason = ReasonFor(first);
        }
        catch (Exception ex)
        {
            reason = ReasonFor(ex);
        }
        finally
        {
            _closing = true;
            await cts.CancelAsync().ConfigureAwait(false);
            if (pinger is not null)
            {
                try { await pinger.ConfigureAwait(false); }
                catch (Exception) { /* nedeni yukarıda belirlendi */ }
            }
            bool peerClosed = reader is { IsCompleted: true };
            await _conn.CloseAsync(peerClosed ? null : WireReason(reason), reader).ConfigureAwait(false);
            // CloseAsync okuyucunun bitmesini bekledi: host bir neden bildirdiyse (CLOSE), aynı anda yaşanan bir
            // G/Ç hatası (ör. kapanan bağlantıya PING yazılamadı) bu nedeni ezmemeli.
            FailFileTransfers();
            FailToolWaits();
            DisposeDomainAuth(); // S6-3
            RaiseClosed(CloseReasons.PreferPeer(reason, _peerReason));
        }
    }

    private async Task<string> ReadLoopAsync()
    {
        await Task.Yield();
        while (true)
        {
            Frame? read;
            try
            {
                read = await _conn.ReadAsync(_conn.Lifetime).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                return CloseReasons.ConnectionLost;
            }
            if (read is not { } f)
                return CloseReasons.ConnectionLost;
            if (_closing)
                continue;
            CountReceived(f.Payload.Length + 5); // S5-3: bit hızı göstergesi (yalnızca sayı)
            if (await _conn.HandleKeepAliveAsync(f).ConfigureAwait(false))
                continue;

            var p = f.Payload;
            switch (f.Type)
            {
                case MessageType.Close:
                    return _peerReason = Messages.DecodeClose(p);
                case MessageType.Consent:
                    if (_consentReceived)
                        throw new ProtocolException("İkinci CONSENT.");
                    _consentReceived = true;
                    var c = Messages.DecodeConsent(p);
                    if (c.Accepted)
                        RequireDomainAuthCompleted(); // S6-3: karşılıklı doğrulama bitmeden kabul yok
                    if (c.Accepted)
                        _permissions = c.Permissions;
                    CoreLog.Raise(ConsentReceived, new ConsentResult(c.Accepted, c.Permissions), nameof(ConsentReceived));
                    if (!c.Accepted)
                        return _peerReason = c.Reason ?? CloseReasons.Rejected;
                    break;
                case MessageType.ScreenInfo:
                    RequireAccepted();
                    var si = Messages.DecodeScreenInfo(p);
                    CoreLog.Raise(ScreenInfoReceived, si.Monitors, si.Active, nameof(ScreenInfoReceived));
                    break;
                case MessageType.Tiles:
                    RequireAccepted();
                    var tiles = Messages.DecodeTiles(p);
                    Messages.ValidateJpegTiles(tiles); // kod çözücüye gitmeden önce boyut denetimi
                    CoreLog.Raise(TilesReceived, tiles, nameof(TilesReceived));
                    await _conn.SendAsync(MessageType.Ack, Messages.EncodeU32(tiles.FrameNo)).ConfigureAwait(false);
                    break;
                case MessageType.VideoConfig:
                    RequireAccepted();
                    var vc = VideoMessages.DecodeConfig(p);
                    if (!LocalCodecs.Contains(vc.Codec))
                        throw new ProtocolException("İlan edilmemiş kodek.");
                    _videoConfig = vc;
                    CoreLog.Raise(VideoConfigReceived, vc, nameof(VideoConfigReceived));
                    break;
                case MessageType.VideoFrame:
                    RequireAccepted();
                    if (_videoConfig is null)
                        throw new ProtocolException("VIDEO_CONFIG'ten önce VIDEO_FRAME.");
                    var vf = VideoMessages.DecodeFrame(p);
                    // S7 (P5): erken ACK — kare varınca (biçim denetiminden sonra, çözmeden önce). Geri basınç sürer:
                    // işleyici dönene kadar sonraki kare okunmaz ve onaylanmaz.
                    await _conn.SendAsync(MessageType.Ack, Messages.EncodeU32(vf.FrameNo)).ConfigureAwait(false);
                    CoreLog.Raise(VideoFrameReceived, vf, nameof(VideoFrameReceived));
                    break;
                case MessageType.VideoStats: // S7: yalnızca sayılar (Ctrl+Shift+D paneli)
                    RequireAccepted();
                    if (VideoMessages.DecodeStats(p) is { } stats)
                        CoreLog.Raise(VideoStatsReceived, stats, nameof(VideoStatsReceived));
                    break;
                case MessageType.Cursor:
                    RequireAccepted();
                    var cursor = Messages.DecodeCursor(p);
                    CoreLog.Raise(CursorReceived, cursor, nameof(CursorReceived));
                    break;
                case MessageType.Clipboard:
                    RequireAccepted();
                    string text = Messages.DecodeText(p, ProtocolLimits.MaxClipboardBytes);
                    if (_permissions?.Clipboard == true)
                        CoreLog.Raise(ClipboardReceived, text, nameof(ClipboardReceived));
                    break;
                case MessageType.FileAccept:
                case MessageType.FileAck:
                case MessageType.FileResult:
                case MessageType.FileCancel:
                    RequireAccepted();
                    HandleFileMessage(f);
                    break;
                case MessageType.Chat:          // S5-1
                case MessageType.AnnotateState:
                case MessageType.Annotate:      // yalnızca viewer → host: HandleCollab ihlal sayar
                    RequireAccepted();
                    HandleCollab(f);
                    break;
                case MessageType.FsList:      // S5-2: dosya göz atma / indirme
                case MessageType.FsFile:
                case MessageType.FsChunk:
                case MessageType.FsEnd:
                case MessageType.FsPerms:
                    RequireAccepted();
                    await HandleFsMessageAsync(f).ConfigureAwait(false);
                    break;
                case MessageType.DomainAuthInfo:  // S6-3
                    await HandleDomainAuthInfoAsync(p).ConfigureAwait(false);
                    break;
                case MessageType.DomainAuthToken: // S6-3
                    await HandleDomainAuthTokenAsync(p).ConfigureAwait(false);
                    break;
                case MessageType.FsListRequest: // S5-2: yalnızca viewer → host
                case MessageType.FsGet:
                case MessageType.FsAck:
                case MessageType.FsCancel:
                case MessageType.SasRequest:  // S4-2: yalnızca viewer → host
                case MessageType.UnattendedAuth:
                case MessageType.FileOffer:   // v1: yalnızca viewer → host
                case MessageType.FileChunk:
                case MessageType.FileDone:
                case MessageType.Hello:
                case MessageType.Ack:
                case MessageType.SelectMonitor:
                case MessageType.Refresh:
                case MessageType.KeyframeReq:
                case MessageType.InputKey:
                case MessageType.InputMouse:
                case MessageType.InputText:
                case MessageType.ReleaseAll:
                    throw new ProtocolException("Host'tan beklenmeyen mesaj türü.");
                default:
                    if (ToolMessages.IsToolMessage(f.Type))
                        HandleToolMessage(f); // S5-3 (ViewerSession.Tools.cs)
                    break; // bilinmeyen türler yok sayılır
            }
        }
    }

    private void RequireAccepted()
    {
        if (_permissions is null)
            throw new ProtocolException("Onaydan önce oturum mesajı.");
    }

    // ── Gönderme ─────────────────────────────────────────────────────────────
    public ValueTask SendKeyAsync(ushort scanCode, bool up, bool extended) =>
        Allowed(p => p.Control)
            ? SendAsync(MessageType.InputKey, Messages.EncodeKey(new KeyMessage(scanCode, up, extended)))
            : ValueTask.CompletedTask;

    /// <summary>Metni 4 KiB'lık (UTF-8) parçalara bölerek gönderir.</summary>
    public async ValueTask SendTextAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Allowed(p => p.Control) || text.Length == 0)
            return;
        foreach (var chunk in SplitUtf8(text, ProtocolLimits.MaxInputTextBytes))
            await SendAsync(MessageType.InputText, chunk).ConfigureAwait(false);
    }

    public ValueTask SendMouseAsync(MouseInput input) =>
        Allowed(p => p.Control) ? SendAsync(MessageType.InputMouse, Messages.EncodeMouse(input)) : ValueTask.CompletedTask;

    public ValueTask ReleaseAllAsync() =>
        Allowed(p => p.Control) ? SendAsync(MessageType.ReleaseAll, ReadOnlyMemory<byte>.Empty) : ValueTask.CompletedTask;

    /// <summary>
    /// S4-2: Ctrl+Alt+Del (SAS_REQ, 0x50). Yalnızca kontrol izni varken ve host desteklediğini bildirdiyse gönderilir;
    /// host da ayrıca denetler (izinsizse yok sayar).
    /// </summary>
    public ValueTask SendSasAsync() =>
        (HostSupportsSas || !EnforceLocalPermissions) && Allowed(p => p.Control)
            ? SendAsync(MessageType.SasRequest, ReadOnlyMemory<byte>.Empty)
            : ValueTask.CompletedTask;

    public ValueTask SelectMonitorAsync(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return Allowed(p => p.View) ? SendAsync(MessageType.SelectMonitor, Messages.EncodeSelectMonitor(index)) : ValueTask.CompletedTask;
    }

    public ValueTask RequestRefreshAsync() =>
        Allowed(p => p.View) ? SendAsync(MessageType.Refresh, ReadOnlyMemory<byte>.Empty) : ValueTask.CompletedTask;

    /// <summary>
    /// Faz 7: KEYFRAME_REQ — çözücü hatası, monitör değişimi veya yenileme sonrası host bir sonraki video karesini
    /// anahtar kare olarak kodlar. Video akışı yoksa (JPEG) hiçbir şey yapmaz.
    /// </summary>
    public ValueTask RequestKeyframeAsync() =>
        _videoConfig is not null && Allowed(p => p.View)
            ? SendAsync(MessageType.KeyframeReq, ReadOnlyMemory<byte>.Empty)
            : ValueTask.CompletedTask;

    /// <summary>Panoyu gönderir. 1 MiB'tan büyük (UTF-8) veya geçersiz metin gönderilmez.</summary>
    public ValueTask SendClipboardAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Allowed(p => p.Clipboard))
            return ValueTask.CompletedTask;
        byte[] payload;
        try { payload = Messages.EncodeText(text, ProtocolLimits.MaxClipboardBytes); }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or EncoderFallbackException)
        {
            CoreLog.Warn("clipboard text too large or invalid; not sent");
            return ValueTask.CompletedTask;
        }
        return SendAsync(MessageType.Clipboard, payload);
    }

    private bool Allowed(Func<Permissions, bool> check)
    {
        if (_closing || _conn.IsDisposed)
            return false;
        if (!EnforceLocalPermissions)
            return true;
        return _permissions is { } p && check(p);
    }

    private async ValueTask SendAsync(MessageType type, ReadOnlyMemory<byte> payload)
    {
        try
        {
            await _conn.SendAsync(type, payload).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Bağlantı koptu: okuma döngüsü fark edip Closed'ı tetikler.
        }
    }

    internal static IEnumerable<byte[]> SplitUtf8(string text, int maxBytes)
    {
        var buf = new List<byte>(Math.Min(maxBytes, text.Length * 3));
        Span<byte> tmp = stackalloc byte[4];
        var chunks = new List<byte[]>();
        foreach (var r in text.EnumerateRunes())
        {
            int n = r.EncodeToUtf8(tmp);
            if (buf.Count + n > maxBytes)
            {
                chunks.Add([.. buf]);
                buf.Clear();
            }
            for (int i = 0; i < n; i++)
                buf.Add(tmp[i]);
        }
        if (buf.Count > 0)
            chunks.Add([.. buf]);
        return chunks;
    }

    // ── Kapatma ──────────────────────────────────────────────────────────────
    /// <summary>CLOSE {"reason":"user"} gönderir, bağlantıyı kapatır ve RunAsync'in bitmesini bekler.</summary>
    public async ValueTask DisposeAsync()
    {
        Task? run;
        lock (_lock)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            run = _runTask;
        }
        if (run is not null)
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            try { await run.ConfigureAwait(false); }
            catch (Exception ex) { CoreLog.Warn("viewer session run failed", ex); }
        }
        else
        {
            _closing = true;
            await _conn.CloseAsync(CloseReasons.User, null).ConfigureAwait(false);
            FailFileTransfers();
            FailToolWaits();
            RaiseClosed(CloseReasons.User);
        }
        _stop.Dispose();
    }

    private void RaiseClosed(string reason)
    {
        if (Interlocked.Exchange(ref _closedRaised, 1) == 0)
            CoreLog.Raise(Closed, reason, nameof(Closed));
    }

    private static string WireReason(string reason) => reason switch
    {
        CloseReasons.Timeout or CloseReasons.Protocol or CloseReasons.Error => reason,
        CloseReasons.DomainAuthFailed or CloseReasons.DomainSpnMismatch => CloseReasons.Error,
        _ => CloseReasons.User,
    };

    private string ReasonFor(Task t)
    {
        if (t is Task<string> { IsCompletedSuccessfully: true } s)
            return s.Result;
        if (t.IsCanceled || t.IsCompletedSuccessfully)
            return CloseReasons.User;
        return ReasonFor(t.Exception!.GetBaseException());
    }

    private static string ReasonFor(Exception ex) => ex switch
    {
        ProtocolException => CloseReasons.Protocol,
        DomainSpnMismatchException => CloseReasons.DomainSpnMismatch,
        DomainAuthException => CloseReasons.DomainAuthFailed,
        TimeoutException => CloseReasons.Timeout,
        IOException or ObjectDisposedException => CloseReasons.ConnectionLost,
        OperationCanceledException => CloseReasons.User,
        _ => CloseReasons.Error,
    };
}
