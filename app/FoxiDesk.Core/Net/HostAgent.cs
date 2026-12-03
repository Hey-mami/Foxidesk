using System.Net.Security;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>
/// Host tarafı: relay'e kayıt olur (yeniden bağlanma: 1, 2, 4 … 30 sn), gelen bağlantıları kabul eder ve
/// oturumu yürütür. Aynı anda tek oturum vardır (onay bekleyen istek dahil). Meşgulken gelen ikinci istek için
/// veri bağlantısı kurulur, HELLO sonrası <c>CONSENT accepted=false reason="busy"</c> gönderilip kapatılır;
/// böylece viewer 15 sn relay zaman aşımı yerine anlaşılır bir neden görür. Aynı anda en fazla bir "meşgul"
/// yanıtı işlenir; fazlası join edilmeden bırakılır (relay "timeout" döner).
/// Olaylar arka plan iş parçacıklarından tetiklenir; arayüz kendi iş parçacığına aktarmalıdır.
/// </summary>
public sealed partial class HostAgent : IAsyncDisposable
{
    private readonly RelayEndpoint? _relay;
    private readonly IDeviceIdentity _identity;
    private readonly IHostPlatform _platform;
    private readonly IAuditLog _audit;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _lock = new();
    private SslStreamCertificateContext? _serverContext;
    private Task? _runTask;
    private SessionSlot? _active;
    private Task? _busyTask;
    private string? _id;
    private HostAgentStatus _status = HostAgentStatus.Stopped;
    private bool _registered, _everRegistered, _running, _inSession;
    private RelayError? _lastError;
    private string? _lastRaisedCode;
    private long _lastRaisedTicks;

    public HostAgent(RelayEndpoint relay, IDeviceIdentity identity, IHostPlatform platform, IAuditLog audit)
    {
        ArgumentNullException.ThrowIfNull(relay);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(audit);
        RelayConnection.ParsePin(relay.PinSpkiSha256Hex); // erken doğrulama
        _relay = relay;
        _identity = identity;
        _platform = platform;
        _audit = audit;
    }

    /// <summary>
    /// Yerel ağ modu (docs/protocol.md §5): relay yok; host TCP'de dinler, ID cihaz anahtarından türetilir
    /// (<see cref="LanId"/>) ve <see cref="IdAssigned"/> hemen tetiklenir. Dinlemeye başlayınca durum Online olur.
    /// Duyuru (UDP) bu sınıfın işi değildir: uygulama <see cref="LanDiscovery"/>'yi <see cref="LanPort"/> ile başlatır.
    /// </summary>
    public HostAgent(LanHostOptions lan, IDeviceIdentity identity, IHostPlatform platform, IAuditLog audit)
    {
        ArgumentNullException.ThrowIfNull(lan);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(audit);
        if (lan.Port is < 0 or > 65535 || lan.PortAttempts is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(lan));
        _lan = lan;
        _identity = identity;
        _platform = platform;
        _audit = audit;
        _id = LanId.For(identity);
    }

    internal Timings Timings { get; init; } = Timings.Default;

    /// <summary>
    /// S4-2: katılımsız erişim (yalnızca servis modu). null (varsayılan): her bağlantı için onay penceresi; viewer
    /// UNATTENDED_AUTH gönderirse <c>unattended_denied</c>.
    /// </summary>
    public IUnattendedAccess? Unattended { get; init; }

    /// <summary>S4-2: Ctrl+Alt+Del (yalnızca servis modu). null: HELLO'da <c>caps.sas</c> bildirilmez.</summary>
    public ISecureAttention? Sas { get; init; }

    /// <summary>Test kancası: her oturum nesnesi oluşturulduğunda çağrılır.</summary>
    internal Action<HostSession>? SessionCreated { get; set; }

    public string? Id
    {
        get { lock (_lock) return _id; }
    }

    public HostAgentStatus Status
    {
        get { lock (_lock) return _status; }
    }

    /// <summary>
    /// Son başarısız relay kayıt denemesi; başarılı kayıtta null olur. Ajan arka planda yeniden denemeyi sürdürür.
    /// </summary>
    public RelayError? LastError
    {
        get { lock (_lock) return _lastError; }
    }

    /// <summary>
    /// Relay'e kayıt denemesi başarısız oldu (yanlış pin, relay'e ulaşılamıyor, zaman aşımı, sürüm, hız sınırı…).
    /// Geri çekilme döngüsünü yansıtmamak için seyreltilir: kod değişince veya aynı kod en az 60 sn sonra tekrarlanınca
    /// tetiklenir. Başarılı kayıttan sonraki ilk hata her zaman tetiklenir. Kayıtlı bağlantının sonradan kopması
    /// bu olayı tetiklemez (<see cref="StatusChanged"/> → Reconnecting); ardından gelen başarısız denemeler tetikler.
    /// </summary>
    public event Action<RelayError>? ConnectionError;

    public event Action<string>? IdAssigned;
    public event Action<HostAgentStatus>? StatusChanged;
    public event Action<SessionInfo>? SessionStarted;
    public event Action<SessionInfo, string>? SessionEnded;

    /// <summary>İptal edilene (veya nesne dispose edilene) kadar çalışır. Yalnızca bir kez çağrılabilir.</summary>
    public Task RunAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposeCts.IsCancellationRequested, this);
            if (_runTask is not null)
                throw new InvalidOperationException("RunAsync zaten çağrıldı.");
            _running = true;
            _runTask = Task.Run(() => RunCoreAsync(ct), CancellationToken.None);
            return _runTask;
        }
    }

    /// <summary>Test kancası: etkin (onaylı veya onay bekleyen) bir oturum yuvası var mı. Yeni bağlantı varsa "busy" alır.</summary>
    internal bool HasActiveSession
    {
        get { lock (_lock) return _active is not null; }
    }

    /// <summary>Etkin oturumu (veya bekleyen onay isteğini) kapatır.</summary>
    public void DisconnectActiveSession()
    {
        SessionSlot? slot;
        lock (_lock)
            slot = _active;
        slot?.Close(CloseReasons.User);
    }

    public async ValueTask DisposeAsync()
    {
        Task? run;
        lock (_lock)
        {
            if (_disposeCts.IsCancellationRequested)
                return;
            _disposeCts.Cancel();
            run = _runTask;
        }
        if (run is not null)
        {
            try { await run.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException) { }
            catch (Exception ex) { CoreLog.Warn("host agent run failed", ex); }
        }
        _disposeCts.Dispose();
    }

    private async Task RunCoreAsync(CancellationToken ct)
    {
        if (_lan is not null)
        {
            await RunLanCoreAsync(ct).ConfigureAwait(false);
            return;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        var token = cts.Token;
        UpdateStatus();
        int attempt = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                RelayControl? control = null;
                try
                {
                    control = await RelayClient.RegisterAsync(_relay!, _identity, Timings, token).ConfigureAwait(false);
                    attempt = 0;
                    SetRegistered(control.Id);
                    await control.RunAsync(sid => OnIncoming(sid, token), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (RelayException ex)
                {
                    if (control is null)
                        ReportRegisterError(ex.Code, ex.Message);
                    CoreLog.Warn((control is null ? "relay register failed: " : "relay control connection ended: ") + ex.Code, ex);
                }
                catch (Exception ex)
                {
                    if (control is null)
                        ReportRegisterError(RelayErrorCodes.Error, ex.GetType().Name);
                    CoreLog.Warn(control is null ? "relay register failed" : "relay control connection failed", ex);
                }
                finally
                {
                    if (control is not null)
                        await control.DisposeAsync().ConfigureAwait(false);
                    lock (_lock)
                        _registered = false;
                    UpdateStatus();
                }

                var delay = BackoffDelay(attempt++);
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // normal durdurma
        }
        finally
        {
            await StopSessionsAsync().ConfigureAwait(false);
            lock (_lock)
                _running = false;
            UpdateStatus();
        }
    }

    internal TimeSpan BackoffDelay(int attempt)
    {
        double ms = Timings.ReconnectBase.TotalMilliseconds * Math.Pow(2, Math.Min(attempt, 16));
        return TimeSpan.FromMilliseconds(Math.Min(ms, Timings.ReconnectMax.TotalMilliseconds));
    }

    /// <param name="lanChannel">Yerel ağ modunda TLS'i zaten kurulmuş bağlantı; relay modunda null (sid ile join edilir).</param>
    /// <returns>false: bağlantı alınmadı (çağıran <paramref name="lanChannel"/>'ı kapatmalı).</returns>
    private bool OnIncoming(string sid, CancellationToken agentToken, SecureChannelResult? lanChannel = null)
    {
        lock (_lock)
        {
            if (agentToken.IsCancellationRequested)
                return false;
            if (_active is null)
            {
                var slot = new SessionSlot(agentToken);
                _active = slot;
                slot.Task = Task.Run(() => RunSessionAsync(slot, sid, busy: false, lanChannel), CancellationToken.None);
            }
            else if (_busyTask is null || _busyTask.IsCompleted)
            {
                var slot = new SessionSlot(agentToken);
                _busyTask = Task.Run(() => RunSessionAsync(slot, sid, busy: true, lanChannel), CancellationToken.None);
            }
            else
            {
                CoreLog.Warn("incoming dropped: busy");
                return false;
            }
            return true;
        }
    }

    private async Task RunSessionAsync(SessionSlot slot, string sid, bool busy, SecureChannelResult? lanChannel)
    {
        var token = slot.Token;
        try
        {
            SecureChannelResult channel = lanChannel ?? await JoinRelayAsync(sid, token).ConfigureAwait(false);

            var conn = new PeerConnection(channel.Stream, Timings);
            var session = new HostSession(conn, channel, sid, _platform, Timings, WriteAudit, busy, token)
            {
                Started = busy ? null : OnSessionStarted,
                Ended = busy ? null : OnSessionEnded,
                Unattended = busy ? null : Unattended,
                Sas = Sas,
                ChatEnabled = ChatEnabled && !busy,       // S5-1
                AnnotationSupported = AnnotationSupported && !busy,
                AnnotationAllowed = () => _annotationAllowed,
                ChatIn = busy ? null : OnChat,
                AnnotationIn = busy ? null : OnAnnotation,
            };
            if (!slot.Attach(session))
            {
                await conn.DisposeAsync().ConfigureAwait(false);
                return;
            }
            SessionCreated?.Invoke(session);
            await session.RunAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            string code = ex is RelayException re ? re.Code : "error";
            CoreLog.Warn("incoming connection failed: " + code, ex);
            WriteAudit(new AuditEvent(DateTimeOffset.UtcNow, "error", null, null, null, null, "connect:" + code));
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_active, slot))
                    _active = null;
            }
            slot.Dispose();
        }
    }

    private async Task<SecureChannelResult> JoinRelayAsync(string sid, CancellationToken token)
    {
        var stream = await RelayClient.JoinAsync(_relay!, sid, Timings, token).ConfigureAwait(false);
        SecureChannelResult channel;
        using (var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            tlsCts.CancelAfter(Timings.TlsHandshakeTimeout);
            try
            {
                _serverContext ??= SecureChannel.CreateServerContext(_identity);
                channel = await SecureChannel.AuthenticateAsHostAsync(stream, _identity, _serverContext, tlsCts.Token)
                    .ConfigureAwait(false);
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        return channel;
    }

    private void OnSessionStarted(SessionInfo info)
    {
        lock (_lock)
            _inSession = true;
        UpdateStatus();
        CoreLog.Raise(SessionStarted, info, nameof(SessionStarted));
    }

    private void OnSessionEnded(SessionInfo info, string reason)
    {
        lock (_lock)
            _inSession = false;
        UpdateStatus();
        CoreLog.Raise(SessionEnded, info, reason, nameof(SessionEnded));
    }

    private async Task StopSessionsAsync()
    {
        Task? a, b;
        lock (_lock)
        {
            _active?.Close(CloseReasons.Stopped);
            a = _active?.Task;
            b = _busyTask;
        }
        foreach (var t in new[] { a, b })
        {
            if (t is null) continue;
            try { await t.ConfigureAwait(false); }
            catch (Exception ex) { CoreLog.Warn("session task failed", ex); }
        }
    }

    private void ReportRegisterError(string code, string message)
    {
        var error = new RelayError(code, message, DateTimeOffset.UtcNow);
        bool raise;
        lock (_lock)
        {
            if (_disposeCts.IsCancellationRequested)
                return;
            _lastError = error;
            long now = Environment.TickCount64;
            raise = _lastRaisedCode != code
                    || now - _lastRaisedTicks >= (long)Timings.ConnectionErrorRepeat.TotalMilliseconds;
            if (raise)
            {
                _lastRaisedCode = code;
                _lastRaisedTicks = now;
            }
        }
        if (raise)
            CoreLog.Raise(ConnectionError, error, nameof(ConnectionError));
    }

    private void SetRegistered(string id)
    {
        bool changed;
        lock (_lock)
        {
            changed = _id != id;
            _id = id;
            _registered = true;
            _everRegistered = true;
            _lastError = null;
            _lastRaisedCode = null;
        }
        if (changed)
            CoreLog.Raise(IdAssigned, id, nameof(IdAssigned));
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        HostAgentStatus next;
        lock (_lock)
        {
            next = !_running ? HostAgentStatus.Stopped
                : _inSession ? HostAgentStatus.InSession
                : _registered ? HostAgentStatus.Online
                : _everRegistered ? HostAgentStatus.Reconnecting
                : HostAgentStatus.Connecting;
            if (next == _status)
                return;
            _status = next;
        }
        CoreLog.Raise(StatusChanged, next, nameof(StatusChanged));
    }

    private void WriteAudit(AuditEvent e)
    {
        try { _audit.Write(e); }
        catch (Exception ex) { CoreLog.Warn("audit write failed", ex); }
    }

    /// <summary>Bir gelen bağlantının yaşam süresi: iptal belirteci + (kurulduysa) oturum.</summary>
    private sealed class SessionSlot(CancellationToken agentToken) : IDisposable
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(agentToken);
        private readonly Lock _lock = new();
        private HostSession? _session;
        private bool _closed, _disposed;

        public Task? Task { get; set; }
        public CancellationToken Token => _cts.Token;

        /// <summary>S5-1: kurulmuş oturum (sohbet/çizim durumu için); yoksa null.</summary>
        public HostSession? Session
        {
            get { lock (_lock) return _closed ? null : _session; }
        }

        public bool Attach(HostSession session)
        {
            lock (_lock)
            {
                if (_closed)
                    return false;
                _session = session;
                return true;
            }
        }

        public void Close(string reason)
        {
            HostSession? s;
            lock (_lock)
            {
                _closed = true;
                s = _session;
                if (s is null && !_disposed)
                    _cts.Cancel();
            }
            s?.RequestClose(reason);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                _cts.Dispose();
            }
        }
    }
}
