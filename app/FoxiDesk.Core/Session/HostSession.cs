using System.Text;
using System.Threading.Channels;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Screen;

namespace FoxiDesk.Core.Session;

/// <summary>
/// Host tarafında tek bir oturum (docs/protocol.md §4.1): HELLO → onay → CONSENT → SCREEN_INFO → TILES/CURSOR.
/// Yakalama ayrı bir iş parçacığında çalışır; geri basınç için uyarlanır bir pencere kadar (S7 P5:
/// <see cref="Timings.MinUnackedFrames"/>..<see cref="Timings.MaxUnackedFrames"/>) onaylanmamış kare tutulur ve beklerken değişen bölgeler <see cref="DirtyTileMap"/>'te birikir.
/// İzinsiz gelen INPUT_* / CLIPBOARD mesajları yok sayılır; izinsiz FILE_OFFER "no_permission" ile reddedilir
/// (dosya aktarımı: <see cref="HostFileTransfer"/>).
/// </summary>
internal sealed partial class HostSession
{
    private readonly PeerConnection _conn;
    private readonly SecureChannelResult _channel;
    private readonly string _sessionId;
    private readonly IHostPlatform _platform;
    private readonly Timings _t;
    private readonly Action<AuditEvent> _audit;
    private readonly bool _busyReject;
    private readonly CancellationToken _agentToken;
    private readonly CancellationTokenSource _cts;
    private readonly Lock _ctsLock = new();
    private readonly Lock _ackLock = new();
    private bool _ctsDisposed;
    private string? _localReason;
    private volatile Permissions? _perms;
    private volatile MonitorInfo? _monitor;
    private volatile bool _closing;
    /// <summary>Viewer'ın CLOSE ile bildirdiği neden.</summary>
    private volatile string? _peerReason;
    private int _pendingMonitor = -1;
    private int _refresh;
    private uint _lastSent, _lastAcked;
    private int _maxInFlight, _framesSent;
    private string _peerName = "?";
    private Channel<string>? _clipboardOut;
    /// <summary>Yalnızca yakalama iş parçacığı: ortak tampon okunurken gönderilecek mesajlar (S5-4).</summary>
    private List<(MessageType Type, byte[] Payload)>? _outbox;
    /// <summary>S7 (P5): yakalama döngüsünün o anki aboneliği; ACK gelince döngü uyandırılır (yoklama beklemesi yok).</summary>
    private volatile ScreenSubscription? _wakeOnAck;
    private volatile SessionInfo? _info;
    private readonly HostFileTransfer _files;
    /// <summary>S4-2: viewer HELLO'da <c>caps.unattended</c> dedi (okuma döngüsü başlamadan önce yazılır).</summary>
    private bool _viewerUnattended;
    private int _authReceived;
    private bool _unattendedGranted;
    private long _lastSasTicks = long.MinValue / 2;
    private readonly TaskCompletionSource<string> _unattendedAuth = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>S6-3: viewer HELLO'da <c>caps.unattended</c> + <c>caps.domainAuth</c> dedi (okuma döngüsünden önce yazılır).</summary>
    private bool _viewerDomainAuth;
    private bool _viewerDomainNtlm;
    /// <summary>S6-3: DOMAIN_AUTH_INFO gönderildi; ancak bundan sonra (ve karar verilene kadar) DOMAIN_AUTH_TOKEN kabul edilir.</summary>
    private volatile bool _domainInfoSent, _domainDone;
    private int _domainTokensReceived;
    private readonly Channel<byte[]> _domainTokens = Channel.CreateBounded<byte[]>(1);
    /// <summary>S6-3: doğrulanmış domain kullanıcısı (denetim kaydına eklenir). Belirteç saklanmaz.</summary>
    private volatile string? _domainUser, _domainSid;

    public HostSession(
        PeerConnection conn, SecureChannelResult channel, string sessionId, IHostPlatform platform,
        Timings timings, Action<AuditEvent> audit, bool busyReject, CancellationToken agentToken)
    {
        _conn = conn;
        _channel = channel;
        _sessionId = sessionId;
        _platform = platform;
        _t = timings;
        _audit = audit;
        _busyReject = busyReject;
        _agentToken = agentToken;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(agentToken);
        _files = new HostFileTransfer(conn, platform.Files, (evt, detail) => Audit(evt, detail: detail), RaiseFileActivity);
        _adaptive = new AdaptiveQuality(timings.Adaptive with { StartJpegQuality = timings.JpegQuality });
        _hostCodecs = HostCodecs(platform);
        conn.RoundTripMeasured = _adaptive.OnRtt; // Faz 7: PING RTT, uyarlanabilir kalitenin taban gecikmesi
    }

    public Action<SessionInfo>? Started { get; init; }

    /// <summary>
    /// S6-2: bu oturum için merkezi ilke anlık görüntüsü (ajan her bağlantıda okur). Gelen bağlantı kapalıysa ret;
    /// dosya izinleri kısıtlanır, yeniden başlatma reddedilir. Sohbet/çizim/araçlar/katılımsız ajan tarafında kapatılır.
    /// </summary>
    public Policy.HostPolicy Policy { get; init; } = FoxiDesk.Core.Policy.HostPolicy.None;

    /// <summary>S4-2: katılımsız erişim (yalnızca servis modunda). null: UNATTENDED_AUTH her zaman reddedilir.</summary>
    public IUnattendedAccess? Unattended { get; init; }

    /// <summary>S6-3: domain grubuyla katılımsız erişim (yalnızca servis modu). null: <c>caps.domainAuth</c> her zaman reddedilir.</summary>
    public Service.DomainUnattendedAccess? DomainAuth { get; init; }

    /// <summary>S4-2: Ctrl+Alt+Del. null veya kullanılamıyorsa HELLO'da <c>caps.sas</c> bildirilmez, SAS_REQ yok sayılır.</summary>
    public ISecureAttention? Sas { get; init; }

    public Action<SessionInfo, string>? Ended { get; init; }

    /// <summary>
    /// S5-4: ajanın paylaşılan yakalayıcıları (aynı monitörü izleyen oturumlar tek yakalayıcıyı paylaşır). null: oturum
    /// kendi yakalayıcısını açar (testler).
    /// </summary>
    internal ScreenFeeds? Screens { get; init; }

    /// <summary>Oturum kimliği (relay sid veya "lan-…"); ajan içinde benzersiz.</summary>
    public string SessionId => _sessionId;

    /// <summary>Onaylanıp başladıysa oturum bilgisi; aksi hâlde null.</summary>
    public SessionInfo? Info => _info;

    // Test/tanılama istatistikleri.
    internal int MaxInFlightObserved => Volatile.Read(ref _maxInFlight);
    internal int FramesSent => Volatile.Read(ref _framesSent);
    internal uint LastSentFrameNo { get { lock (_ackLock) return _lastSent; } }

    /// <summary>Oturumu yerel istekle kapatır (ör. "Bağlantıyı kes" düğmesi).</summary>
    public void RequestClose(string reason)
    {
        Interlocked.CompareExchange(ref _localReason, reason, null);
        lock (_ctsLock)
        {
            if (!_ctsDisposed)
                _cts.Cancel();
        }
    }

    public async Task RunAsync()
    {
        var ct = _cts.Token;
        string reason = CloseReasons.Error;
        SessionInfo? info = null;
        Task<string>? reader = null;
        Task? pinger = null, capture = null, clipboard = null;
        long startedTicks = 0;
        bool subscribed = false;
        try
        {
            // Hata avı 2 (W-6): kurum gelen bağlantıları kapattıysa (DisableIncoming) ret öncesi HELLO'da ad açıklanmaz.
            string helloName = Policy.IncomingAllowed ? TextSanitizer.DisplayName(_platform.LocalName) : "";
            await _conn.SendAsync(MessageType.Hello,
                Messages.EncodeHello(HelloMessage.Create(helloName, ProtocolLimits.RoleHost, _hostCodecs)
                    with { Sas = SasAvailable(), Chat = ChatEnabled && !_busyReject, Annotate = AnnotationSupported && !_busyReject }), ct)
                .ConfigureAwait(false);
            var first = await _conn.ReadWithTimeoutAsync(_t.HelloTimeout, ct).ConfigureAwait(false);
            if (first.Type != MessageType.Hello)
                throw new ProtocolException("HELLO bekleniyordu.");
            var hello = Messages.DecodeHello(first.Payload);
            if (hello.Role != ProtocolLimits.RoleViewer)
                throw new ProtocolException("Karşı taraf viewer değil.");
            _peerName = hello.Name;
            _codec = VideoMessages.Negotiate(hello.Codecs, _hostCodecs) ?? ProtocolLimits.CodecJpegTiles;
            _viewerUnattended = hello.Unattended;
            _viewerDomainAuth = hello.Unattended && hello.DomainAuth; // S6-3
            _viewerDomainNtlm = hello.DomainNtlm; // hata avı 2
            SetViewerCaps(hello); // S5-1
            _viewerStats = hello.Stats; // S7: VIDEO_STATS
            Audit(_viewerUnattended ? "unattended_request" : "request", detail: _viewerDomainAuth ? "domain" : null);

            reader = ReadLoopAsync();
            pinger = _conn.PingLoopAsync(ct);

            ConsentResult? consent = null;
            string? reject = null;
            Task? endedBy = null;
            bool policyReject = false;
            if (_busyReject)
                reject = CloseReasons.Busy;
            else if (!Policy.IncomingAllowed)
                (reject, policyReject) = (CloseReasons.Rejected, true); // S6-2: kurum gelen bağlantıları kapatmış; onay sorulmaz
            else if (!hello.Codecs.Contains(ProtocolLimits.CodecJpegTiles))
                reject = CloseReasons.Unsupported;
            else if (_viewerDomainAuth)
                (consent, reject, endedBy) = await DomainConsentAsync(reader, pinger, ct).ConfigureAwait(false); // S6-3
            else if (_viewerUnattended)
                (consent, reject, endedBy) = await UnattendedConsentAsync(reader, pinger, ct).ConfigureAwait(false);
            else
                (consent, reject, endedBy) = await AskConsentAsync(reader, pinger, ct).ConfigureAwait(false);

            if (endedBy is not null)
            {
                reason = ReasonFor(endedBy);
                return;
            }
            if (consent is null)
            {
                reason = reject ?? CloseReasons.Rejected;
                // Önce denetim kaydı: viewer reddi gördüğünde kayıt yazılmış olur (sıra belirli).
                Audit("reject", detail: policyReject ? "policy" : reason);
                await _conn.SendAsync(MessageType.Consent,
                    Messages.EncodeConsent(new ConsentMessage(false, Permissions.None, reason)), ct).ConfigureAwait(false);
                return;
            }

            var perms = EffectivePermissions(consent.Permissions ?? Permissions.None);
            // İzinler CONSENT yazılmadan ÖNCE etkinleşir (S3-10): viewer CONSENT'i alır almaz izinli bir mesaj
            // (FILE_OFFER, girdi) gönderebilir; okuma döngüsü bu mesajı, bu iş parçacığı SendAsync'ten dönmeden
            // işleyebilir. Eskiden o arada _perms null olduğundan yasal mesaj "no_permission" alıyor/yok sayılıyordu.
            // Güvenlik: kullanıcı onayı zaten verildi (yukarıda); onaydan önce gelen mesajlar yine yok sayılır.
            _perms = perms;
            if (perms.Control)
                EnterControl(); // S6-0: oturum sonunda yalnızca son kontrol oturumu genel bırakma yapar
            await _conn.SendAsync(MessageType.Consent,
                Messages.EncodeConsent(new ConsentMessage(true, perms, null)), ct).ConfigureAwait(false);
            startedTicks = Environment.TickCount64;
            info = new SessionInfo(_sessionId, _peerName, _channel.PeerFingerprintHex, _channel.SecurityCode, perms, DateTimeOffset.UtcNow)
            {
                Unattended = _unattendedGranted,
                DomainUser = _unattendedGranted ? _domainUser : null, // S6-3: bant bunu gösterir
            };
            _info = info; // S5-1: CONSENT'ten hemen sonra gelen sohbet atılmasın
            Audit("accept", perms, detail: !_unattendedGranted ? null : _domainUser is not null ? "unattended_domain" : "unattended");
            if (consent.AllowUnattended && !_unattendedGranted && Unattended is { } ua)
                AllowUnattendedDevice(ua);
            Audit("start", perms);
            CoreLog.Raise(Started, info, nameof(Started));
            await StartCollabAsync(info, ct).ConfigureAwait(false); // S5-1: ilk ANNOTATE_STATE
            await SendToolsInfoAsync(perms, ct).ConfigureAwait(false); // S5-3

            var running = new List<Task> { reader, pinger, Task.Delay(Timeout.Infinite, ct) };
            if (perms.View)
            {
                capture = Task.Factory.StartNew(() => CaptureLoopWithVideo(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                running.Add(capture);
            }
            if (perms.Clipboard)
            {
                _clipboardOut = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                });
                _platform.Clipboard.TextChanged += OnLocalClipboard;
                subscribed = true;
                clipboard = ClipboardLoopAsync(_clipboardOut.Reader, ct);
                running.Add(clipboard);
            }

            reason = ReasonFor(await Task.WhenAny(running).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            reason = ex is OperationCanceledException ? LocalReason() : ReasonFor(ex);
            if (reason is CloseReasons.Error or CloseReasons.Protocol)
                CoreLog.Warn("host session failed (" + reason + ")", ex);
        }
        finally
        {
            _closing = true;
            if (subscribed)
                _platform.Clipboard.TextChanged -= OnLocalClipboard;
            lock (_ctsLock)
                _cts.Cancel();

            foreach (var t in new[] { pinger, capture, clipboard })
            {
                if (t is null) continue;
                try { await t.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or SilenceTimeoutException) { }
                catch (Exception ex) { CoreLog.Warn("host session task failed", ex); }
            }

            bool peerClosed = reader is { IsCompleted: true };
            await _conn.CloseAsync(peerClosed ? null : reason, reader).ConfigureAwait(false);
            reason = CloseReasons.PreferPeer(reason, _peerReason); // okuyucu bitti: viewer CLOSE ile neden bildirdiyse o geçerli
            // Okuyucu bitti (dosya durumuna artık yalnızca burası dokunur): yarım kalan aktarımın kısmi dosyasını sil.
            _files.AbortActive(reason);
            await StopFileServerAsync().ConfigureAwait(false); // S5-2: süren indirmeyi durdur

            if (_perms?.Control == true)
                ReleaseInputOnEnd(); // S6-0: başka kontrol oturumu sürüyorsa yalnızca bu oturumun basılı tuttukları
            if (info is not null)
            {
                Audit("end", info.Permissions, TimeSpan.FromMilliseconds(Environment.TickCount64 - startedTicks), reason);
                CoreLog.Raise(Ended, info, reason, nameof(Ended));
            }
            lock (_ctsLock)
            {
                _ctsDisposed = true;
                _cts.Dispose();
            }
        }
    }

    // ── Katılımsız erişim (S4-2) ─────────────────────────────────────────────
    private bool SasAvailable()
    {
        try { return Sas?.IsAvailable == true; }
        catch (Exception ex)
        {
            CoreLog.Warn("SAS availability check failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Viewer HELLO'da <c>caps.unattended</c> dedi: onay penceresi AÇILMAZ; UNATTENDED_AUTH beklenir ve iki koşul
    /// (izin listesi + şifre) denetlenir. Başarısızlığın nedeni viewer'a söylenmez (<c>unattended_denied</c>).
    /// </summary>
    private async Task<(ConsentResult? Accepted, string? Reject, Task? EndedBy)> UnattendedConsentAsync(
        Task reader, Task pinger, CancellationToken ct)
    {
        var timeout = Task.Delay(_t.HelloTimeout, ct);
        var done = await Task.WhenAny(_unattendedAuth.Task, reader, pinger, timeout).ConfigureAwait(false);
        if (done != _unattendedAuth.Task)
        {
            if (done == timeout && !timeout.IsCanceled)
                return (null, CloseReasons.Timeout, null);
            return (null, null, done);
        }
        string password = await _unattendedAuth.Task.ConfigureAwait(false);
        var access = Unattended;
        if (access is null)
        {
            Audit("unattended_fail", detail: "unavailable");
            return (null, CloseReasons.UnattendedDenied, null);
        }

        UnattendedDecision decision;
        try
        {
            byte[] spki = (byte[])_channel.PeerSpkiSha256.Clone();
            decision = await Task.Run(() => access.Authenticate(spki, password), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            CoreLog.Warn("unattended authentication failed", ex);
            decision = new UnattendedDecision(UnattendedOutcome.Denied, Permissions.None, "error");
        }

        bool granted = decision.Outcome == UnattendedOutcome.Granted;
        Audit(granted ? "unattended_ok" : "unattended_fail", detail: decision.Detail);
        if (reader.IsCompleted)
            return (null, null, reader);
        if (!granted)
            return (null, CloseReasons.UnattendedDenied, null);
        _unattendedGranted = true;
        return (new ConsentResult(true, decision.Permissions), null, null);
    }

    private void HandleUnattendedAuth(ReadOnlySpan<byte> payload)
    {
        // Yalnızca HELLO'da duyurulduysa ve yalnızca bir kez; aksi protokol ihlalidir (bağlantı kapanır).
        // S6-3: domain kimliği istendiyse şifre gönderilemez.
        if (!_viewerUnattended || _viewerDomainAuth || Interlocked.Exchange(ref _authReceived, 1) != 0)
            throw new ProtocolException("Beklenmeyen UNATTENDED_AUTH.");
        _unattendedAuth.TrySetResult(Messages.DecodeUnattendedAuth(payload));
    }

    private void AllowUnattendedDevice(IUnattendedAccess access)
    {
        try
        {
            access.AllowDevice((byte[])_channel.PeerSpkiSha256.Clone(), _peerName);
            Audit("unattended_allow");
        }
        catch (Exception ex)
        {
            CoreLog.Warn("unattended allowlist update failed", ex);
            Audit("error", detail: "unattended_allow");
        }
    }

    private void HandleSas(Permissions? perms)
    {
        if (perms?.Control != true || !SasAvailable())
            return; // izinsiz/desteklenmeyen: diğer girdiler gibi yok sayılır
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastSasTicks) < 1000)
            return; // saniyede en fazla bir SAS
        Interlocked.Exchange(ref _lastSasTicks, now);
        Audit("sas");
        var sas = Sas!;
        Inject(sas.Send);
    }

    // ── Onay ─────────────────────────────────────────────────────────────────
    private async Task<(ConsentResult? Accepted, string? Reject, Task? EndedBy)> AskConsentAsync(
        Task reader, Task pinger, CancellationToken ct)
    {
        var request = new ConsentRequest(_peerName, _channel.PeerFingerprintHex, _channel.SecurityCode, false, null,
            OfferUnattendedAllowlist: Unattended is not null, OfferFileRead: _platform.FileRoots is not null && Policy.FileReadAllowed,
            OfferFileTransfer: _platform.Files is not null && Policy.FileTransferAllowed); // hata avı 2: alıcı yoksa (servis vekili) sunulmaz
        using var askCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<ConsentResult> ask;
        try
        {
            ask = _platform.Consent.AskAsync(request, askCts.Token);
        }
        catch (Exception ex)
        {
            CoreLog.Warn("consent prompt failed", ex);
            return (null, CloseReasons.Error, null);
        }

        var timeout = Task.Delay(_t.ConsentTimeout, ct);
        var done = await Task.WhenAny(ask, reader, pinger, timeout).ConfigureAwait(false);
        if (done == ask)
        {
            if (ask.IsCanceled && ct.IsCancellationRequested)
                return (null, null, ask);
            try
            {
                var r = await ask.ConfigureAwait(false);
                return r is { Accepted: true } ? (r, null, null) : (null, CloseReasons.Rejected, null);
            }
            catch (OperationCanceledException)
            {
                return (null, CloseReasons.Timeout, null);
            }
            catch (Exception ex)
            {
                CoreLog.Warn("consent prompt failed", ex);
                return (null, CloseReasons.Error, null);
            }
        }

        // Zaman aşımı veya bağlantı bitti: pencereyi kapat (iptal), sonucunu yok say.
        await askCts.CancelAsync().ConfigureAwait(false);
        CoreLog.Observe(ask, "consent prompt");
        if (done == timeout && !timeout.IsCanceled)
            return (null, CloseReasons.Timeout, null);
        return (null, null, done);
    }

    // ── Okuma döngüsü ────────────────────────────────────────────────────────
    /// <summary>Karşı tarafın kapanma nedenini (CLOSE) veya "connection_lost" döner; protokol ihlalinde fırlatır.</summary>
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
            {
                if (f.Type == MessageType.Close)
                    return CloseReasons.User;
                continue;
            }
            if (await _conn.HandleKeepAliveAsync(f).ConfigureAwait(false))
                continue;
            if (f.Type == MessageType.Close)
                return _peerReason = Messages.DecodeClose(f.Payload);
            if (f.Type == MessageType.UnattendedAuth)
                HandleUnattendedAuth(f.Payload);
            else if (f.Type == MessageType.DomainAuthToken)
                HandleDomainAuthToken(f.Payload); // S6-3
            else if (f.Type is MessageType.FileOffer or MessageType.FileChunk or MessageType.FileDone or MessageType.FileCancel)
                await _files.HandleAsync(f, _perms).ConfigureAwait(false); // izin denetimi içeride (no_permission)
            else if (f.Type is MessageType.Chat or MessageType.Annotate or MessageType.AnnotateState)
                HandleCollab(f); // S5-1: onay/izin denetimi içeride
            else if (HostFileServer.IsFsType(f.Type))
                await FileServer.HandleAsync(f).ConfigureAwait(false); // S5-2: izin denetimi içeride (no_permission)
            else if (ToolMessages.IsToolMessage(f.Type))
                HandleToolMessage(f); // S5-3 (HostSession.Tools.cs)
            else
                Dispatch(f);
        }
    }

    private void Dispatch(Frame f)
    {
        var perms = _perms; // onaydan önce null: hiçbir izin yok
        var p = f.Payload;
        switch (f.Type)
        {
            case MessageType.Ack:
                HandleAck(Messages.DecodeU32(p));
                break;
            case MessageType.SelectMonitor:
                int index = Messages.DecodeSelectMonitor(p);
                if (perms?.View == true)
                    Volatile.Write(ref _pendingMonitor, index);
                break;
            case MessageType.Refresh:
                Messages.DecodeEmpty(p);
                if (perms?.View == true)
                    Volatile.Write(ref _refresh, 1);
                break;
            case MessageType.KeyframeReq:
                Messages.DecodeEmpty(p);
                if (perms?.View == true)
                    Volatile.Write(ref _keyframeRequested, 1);
                break;
            case MessageType.InputKey:
                var key = Messages.DecodeKey(p);
                if (perms?.Control == true)
                {
                    TrackKey(key.ScanCode, key.Up, key.Extended);
                    Inject(() => _platform.Input.Key(key.ScanCode, key.Up, key.Extended));
                }
                break;
            case MessageType.InputMouse:
                var mouse = Messages.DecodeMouse(p);
                if (perms?.Control == true && _monitor is { } mon)
                {
                    TrackMouse(mouse);
                    Inject(() => _platform.Input.Mouse(mouse, mon));
                }
                break;
            case MessageType.InputText:
                string text = Messages.DecodeText(p, ProtocolLimits.MaxInputTextBytes);
                if (perms?.Control == true && text.Length > 0)
                    Inject(() => _platform.Input.Text(text));
                break;
            case MessageType.ReleaseAll:
                Messages.DecodeEmpty(p);
                if (perms?.Control == true)
                    ReleaseRequested();
                break;
            case MessageType.Clipboard:
                string clip = Messages.DecodeText(p, ProtocolLimits.MaxClipboardBytes);
                if (perms?.Clipboard == true)
                    Inject(() => _platform.Clipboard.SetText(clip));
                break;
            case MessageType.SasRequest:
                Messages.DecodeEmpty(p);
                HandleSas(perms);
                break;
            case MessageType.Hello:
            case MessageType.Consent:
            case MessageType.ScreenInfo:
            case MessageType.Tiles:
            case MessageType.Cursor:
            case MessageType.VideoConfig:
            case MessageType.VideoFrame:
            case MessageType.VideoStats:
            case MessageType.FileAccept:
            case MessageType.FileResult:
            case MessageType.FileAck:
            case MessageType.DomainAuthInfo: // S6-3: yalnızca host → viewer
                throw new ProtocolException("Viewer'dan beklenmeyen mesaj türü.");
            default:
                // İleriye dönük uyumluluk: bilinmeyen türler yok sayılır.
                break;
        }
    }

    private static void Inject(Action action)
    {
        try { action(); }
        catch (Exception ex) { CoreLog.Warn("platform call failed", ex); }
    }

    private void HandleAck(uint frameNo)
    {
        lock (_ackLock)
        {
            if (frameNo > _lastSent)
                throw new ProtocolException("Gönderilmemiş kare için ACK.");
            if (frameNo > _lastAcked)
                _lastAcked = frameNo;
        }
        _adaptive.OnAck(frameNo);
        _wakeOnAck?.Signal(); // pencere açıldı: bekleyen kare hemen kodlansın
    }

    // ── Yakalama ve gönderme (ayrı iş parçacığı) ─────────────────────────────
    /// <summary>
    /// S5-4: ekran ortak yakalayıcıdan (<see cref="ScreenFeed"/>) gelir; bu iş parçacığı yalnızca bu oturumun kodlamasını
    /// ve gönderimini yapar. JPEG karolar ve videonun hazırlanması (<see cref="IVideoEncoder.Stage"/>) okuma kilidi altında
    /// (ortak tampon sabit); video kodlaması (S7 P7) ve gönderim kilit dışında (<see cref="_outbox"/>).
    /// </summary>
    private void CaptureLoop(CancellationToken ct)
    {
        ScreenFeeds? own = Screens is null ? new ScreenFeeds(_platform, _t) : null;
        var feeds = Screens ?? own!;
        var sub = feeds.Subscribe(null, ct);
        _wakeOnAck = sub;
        var outbox = new List<(MessageType Type, byte[] Payload)>();
        try
        {
            CursorState? lastCursor = null;
            int seenMonitors = 0, seenSource = 0, seenCursor = 0, seenShape = 0;
            var wait = TimeSpan.Zero;
            while (!ct.IsCancellationRequested)
            {
                int sel = Interlocked.Exchange(ref _pendingMonitor, -1);
                if (sel >= 0)
                {
                    var next = feeds.Select(sub, sel, ct);
                    if (!ReferenceEquals(next, sub))
                    {
                        sub = next;
                        _wakeOnAck = sub;
                        seenMonitors = seenSource = seenCursor = seenShape = -1; // yeni yakalayıcı: her şey yeniden
                    }
                }
                if (wait > TimeSpan.Zero)
                    sub.Wait(wait, ct);
                if (ct.IsCancellationRequested)
                    break;
                var feed = sub.Feed;
                if (feed.Fault is { } fault)
                    throw new InvalidOperationException("Ekran yakalama başarısız.", fault);

                outbox.Clear();
                _outbox = outbox;
                bool encodeVideo = false, dirtyPending;
                using (feed.EnterRead())
                {
                    var dirty = sub.Dirty;
                    var differ = feed.Differ;
                    if (feed.SourceVersion != seenSource)
                    {
                        seenSource = feed.SourceVersion;
                        lastCursor = null;
                        OnVideoSourceChanged();
                    }
                    if (feed.MonitorVersion != seenMonitors && feed.Current is { } current)
                    {
                        seenMonitors = feed.MonitorVersion;
                        _monitor = current;
                        _toolsMonitors = [.. feed.Monitors]; // S5-3: sistem bilgisindeki ekranlar
                        SendScreenInfo([.. feed.Monitors], current.Index, ct);
                    }
                    if (Interlocked.Exchange(ref _refresh, 0) == 1 && differ.Buffer is not null)
                    {
                        dirty.EnsureSize(differ.Width, differ.Height);
                        dirty.AddAll();
                    }
                    if (feed.CursorVersion != seenCursor && feed.Cursor is { } cursor)
                    {
                        seenCursor = feed.CursorVersion;
                        var c = feed.ShapeVersion != seenShape && feed.Shape is { } shape ? cursor with { Shape = shape } : cursor;
                        seenShape = feed.ShapeVersion;
                        if (CursorChanged(c, lastCursor))
                        {
                            SendCursor(c, ct);
                            lastCursor = c;
                        }
                    }

                    if (VideoActive)
                        encodeVideo = PrepareVideo(differ, dirty, ct); // S7 P7: yalnızca hazırlık (Stage) kilit altında
                    else if (!dirty.IsEmpty && differ.Buffer is not null && CanSendFrame())
                        SendTiles(differ, dirty, _adaptive.JpegQuality, ProtocolLimits.MaxPayload, ct);
                    dirtyPending = !dirty.IsEmpty;
                }
                _outbox = null;
                foreach (var (type, payload) in outbox)
                    _conn.SendAsync(type, payload, ct).AsTask().GetAwaiter().GetResult();
                if (encodeVideo)
                    EncodePrepared(ct); // kilit dışında: yavaş kodlama yakalamayı/diğer izleyicileri bekletmez
                wait = Volatile.Read(ref _refresh) == 1 ? TimeSpan.Zero : NextCaptureTimeout(dirtyPending);
                MaybeSendStats(ct); // S7 (HostSession.Video.cs)
            }
        }
        finally
        {
            _outbox = null;
            _wakeOnAck = null;
            sub.Dispose();
        }
    }

    private void SendScreenInfo(List<MonitorInfo> monitors, int active, CancellationToken ct) =>
        SendSync(MessageType.ScreenInfo, Messages.EncodeScreenInfo(new ScreenInfoMessage(monitors, active)), ct);

    private static bool CursorChanged(CursorState c, CursorState? last) =>
        c.Shape is not null || last is null || c.X != last.X || c.Y != last.Y || c.Visible != last.Visible;

    private void SendCursor(CursorState c, CancellationToken ct)
    {
        byte[] payload;
        try { payload = Messages.EncodeCursor(c); }
        catch (ArgumentOutOfRangeException)
        {
            // Desteklenmeyen şekil (ör. 256 pikselden büyük): yalnızca konum gönderilir.
            payload = Messages.EncodeCursor(c with { Shape = null });
        }
        SendSync(MessageType.Cursor, payload, ct);
    }

    /// <summary>
    /// Yeni kare gönderilebilir mi (S7 P5): onaysız kare sayısı pencerenin altında olmalı. Alt sınırın
    /// (<see cref="Timings.MinUnackedFrames"/>) üstündeki kareler ayrıca yalnızca en eski onaysız kare taban RTT +
    /// <see cref="Timings.QueueDelaySlack"/>'ten genç ise gönderilir: yavaş viewer/kuyruk varken pencere büyüse de
    /// gecikme birikmez (yalnızca gerçekten RTT'nin doldurduğu boru hattı derinleşir).
    /// </summary>
    private bool CanSendFrame()
    {
        int window = CurrentWindow();
        uint inFlight;
        lock (_ackLock)
            inFlight = _lastSent - _lastAcked;
        if (inFlight >= (uint)window)
            return false;
        if (inFlight < (uint)Math.Max(1, _t.MinUnackedFrames))
            return true;
        long baseRtt = _adaptive.BaseDelayMs ?? 0;
        return _adaptive.OldestInFlightMs() <= baseRtt + (long)_t.QueueDelaySlack.TotalMilliseconds;
    }

    /// <param name="quality">JPEG kalitesi (uyarlanabilir; hibrit yenilemede yüksek).</param>
    /// <param name="maxBytes">Mesajın yaklaşık üst sınırı; sığmayan karolar <paramref name="dirty"/>'ye geri konur.</param>
    private void SendTiles(TileDiffer differ, DirtyTileMap dirty, int quality, int maxBytes, CancellationToken ct)
    {
        var rects = dirty.Take();
        var tiles = new List<(PixelRect Rect, byte[] Data)>(rects.Count);
        long size = ProtocolLimits.TilesHeaderBytes;
        for (int i = 0; i < rects.Count; i++)
        {
            byte[] jpeg = _platform.Encoder.EncodeJpeg(differ.Buffer, differ.Stride, rects[i], quality);
            if (jpeg.Length == 0)
                continue;
            long add = ProtocolLimits.TileHeaderBytes + jpeg.Length;
            if (size + add > Math.Min(maxBytes, ProtocolLimits.MaxPayload) && (tiles.Count > 0 || size + add > ProtocolLimits.MaxPayload))
            {
                if (tiles.Count == 0)
                {
                    CoreLog.Warn("encoded tile exceeds frame limit; dropped");
                    continue;
                }
                // Sığmayanlar bir sonraki karede gönderilir.
                for (int j = i; j < rects.Count; j++)
                    dirty.Add(rects[j]);
                break;
            }
            tiles.Add((rects[i], jpeg));
            size += add;
        }
        if (tiles.Count == 0)
            return;

        uint frameNo;
        int inFlight;
        lock (_ackLock)
        {
            frameNo = ++_lastSent;
            inFlight = (int)(_lastSent - _lastAcked);
            if (inFlight > _maxInFlight)
                _maxInFlight = inFlight;
        }
        var payload = Messages.EncodeTiles(frameNo, differ.Width, differ.Height, tiles);
        _adaptive.OnSent(frameNo, payload.Length);
        NoteTilesSent(payload.Length, inFlight); // S7 ölçüm
        SendSync(MessageType.Tiles, payload, ct);
        Interlocked.Increment(ref _framesSent);
    }

    /// <summary>
    /// Yakalama iş parçacığından gönderim. Ortak tampon kilidi tutulurken (<see cref="_outbox"/> dolu) mesaj sıraya alınır ve
    /// kilit bırakılınca gönderilir; aksi hâlde hemen (SynchronizationContext yok: kilitlenme riski yok).
    /// </summary>
    private void SendSync(MessageType type, byte[] payload, CancellationToken ct)
    {
        if (_outbox is { } box)
        {
            box.Add((type, payload));
            return;
        }
        _conn.SendAsync(type, payload, ct).AsTask().GetAwaiter().GetResult();
    }

    // ── Pano ─────────────────────────────────────────────────────────────────
    private void OnLocalClipboard(string text)
    {
        if (!_closing && _perms?.Clipboard == true && text is not null)
            _clipboardOut?.Writer.TryWrite(text);
    }

    private async Task ClipboardLoopAsync(ChannelReader<string> source, CancellationToken ct)
    {
        await foreach (var text in source.ReadAllAsync(ct).ConfigureAwait(false))
        {
            byte[] payload;
            try { payload = Messages.EncodeText(text, ProtocolLimits.MaxClipboardBytes); }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or EncoderFallbackException)
            {
                CoreLog.Warn("local clipboard text too large or invalid; not sent");
                continue;
            }
            await _conn.SendAsync(MessageType.Clipboard, payload, ct).ConfigureAwait(false);
        }
    }

    // ── Yardımcılar ──────────────────────────────────────────────────────────
    private string LocalReason() =>
        Volatile.Read(ref _localReason) ?? (_agentToken.IsCancellationRequested ? CloseReasons.Stopped : CloseReasons.User);

    private string ReasonFor(Task t)
    {
        if (t is Task<string> { IsCompletedSuccessfully: true } s)
            return s.Result;
        if (t.IsCanceled || t.IsCompletedSuccessfully)
            return LocalReason();
        return ReasonFor(t.Exception!.GetBaseException());
    }

    private string ReasonFor(Exception ex) => ex switch
    {
        ProtocolException => CloseReasons.Protocol,
        TimeoutException => CloseReasons.Timeout,
        IOException or ObjectDisposedException => CloseReasons.ConnectionLost,
        OperationCanceledException => LocalReason(),
        _ => CloseReasons.Error,
    };

    private void Audit(string evt, Permissions? perms = null, TimeSpan? duration = null, string? detail = null) =>
        _audit(new AuditEvent(DateTimeOffset.UtcNow, evt, _peerName, _channel.PeerFingerprintHex, perms, duration, detail)
        {
            SessionId = _sessionId,
            User = _domainUser,   // S6-3: domain kimliği doğrulandıysa (veya denenip üye çıkmadıysa) her olayda
            UserSid = _domainSid,
        });
}
