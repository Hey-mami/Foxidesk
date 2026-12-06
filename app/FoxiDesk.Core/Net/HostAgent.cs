using System.Net.Security;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Policy;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>
/// Host tarafı: relay'e kayıt olur (yeniden bağlanma: 1, 2, 4 … 30 sn), gelen bağlantıları kabul eder ve
/// oturumları yürütür. S5-4: aynı anda en fazla <see cref="MaxSessions"/> oturum (onay bekleyen istekler dahil);
/// her gelen izleyici KENDİ onayından (veya katılımsız doğrulamasından) geçer — başka bir oturumun kabul edilmiş
/// olması hiçbir şey vermez. Sınır doluyken gelen istek için veri bağlantısı kurulur, HELLO sonrası
/// <c>CONSENT accepted=false reason="busy"</c> gönderilip kapatılır; böylece viewer 15 sn relay zaman aşımı yerine
/// anlaşılır bir neden görür. Aynı anda en fazla bir "meşgul" yanıtı işlenir; fazlası join edilmeden bırakılır
/// (relay "timeout" döner). Oturumlar <see cref="HostSession"/> nesneleridir (oturum başına özellikler buraya bağlanır);
/// ekran yakalama paylaşılır (<see cref="ScreenFeeds"/>).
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
    private readonly List<SessionSlot> _slots = [];
    /// <summary>S6-0: Control izinli oturum sayısı (son çıkan genel "hepsini bırak" yapar).</summary>
    private readonly ControlSessionCounter _controlSessions = new();
    private ScreenFeeds? _screens;
    private Task? _busyTask;
    private int _maxSessions = DefaultMaxSessions;
    private int _startedSessions;
    private string? _id;
    private HostAgentStatus _status = HostAgentStatus.Stopped;
    private bool _registered, _everRegistered, _running;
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

    /// <summary>
    /// S6-3: domain grubuyla katılımsız erişim (yalnızca servis modu; varsayılan kapalı). null: viewer
    /// <c>caps.domainAuth</c> isterse <c>unattended_denied</c>.
    /// </summary>
    public Service.DomainUnattendedAccess? DomainAuth { get; init; }

    /// <summary>S4-2: Ctrl+Alt+Del (yalnızca servis modu). null: HELLO'da <c>caps.sas</c> bildirilmez.</summary>
    public ISecureAttention? Sas { get; init; }

    /// <summary>
    /// S5-3: oturum araçları (sistem bilgisi, yeniden başlatma, kilitleme, MAC). null: araç mesajları yok sayılır.
    /// RunAsync'ten önce ayarlanır.
    /// </summary>
    public IHostSessionTools? Tools { get; set; }

    /// <summary>
    /// S6-2: merkezi (Grup İlkesi) ilkeler. Her gelen bağlantıda yeniden çağrılır (GPO yenilemesi yeniden başlatmadan
    /// geçerli olur); o oturum boyunca aynı anlık görüntü kullanılır. Yaptırım burada ve <c>HostSession</c>'dadır:
    /// gelen bağlantı kapalıysa ret, sınır, katılımsız erişim, dosya izinleri, sohbet/çizim, araçlar, yeniden başlatma.
    /// Varsayılan: ilke yok. Sağlayıcı hata atarsa ilke yok sayılır ve loglanır.
    /// </summary>
    public Func<HostPolicy> Policy { get; set; } = static () => HostPolicy.None;

    private HostPolicy CurrentPolicy()
    {
        try
        {
            return Policy() ?? HostPolicy.None;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CoreLog.Warn("policy provider failed", ex);
            return HostPolicy.None;
        }
    }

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

    /// <summary>S5-4: varsayılan eşzamanlı oturum sınırı.</summary>
    public const int DefaultMaxSessions = 2;
    /// <summary>S5-4: <see cref="MaxSessions"/>'ın üst sınırı.</summary>
    public const int MaxSessionsLimit = 4;

    /// <summary>
    /// S5-4: aynı anda en fazla bu kadar oturum (onay bekleyen istekler dahil; 1–<see cref="MaxSessionsLimit"/>, varsayılan
    /// <see cref="DefaultMaxSessions"/>). Sınır doluyken gelen istek "busy" alır. Çalışırken değiştirilebilir; düşürmek
    /// süren oturumları kesmez, yalnızca yenilerini etkiler.
    /// </summary>
    public int MaxSessions
    {
        get { lock (_lock) return _maxSessions; }
        set
        {
            lock (_lock)
                _maxSessions = Math.Clamp(value, 1, MaxSessionsLimit);
        }
    }

    /// <summary>Test kancası: etkin (onaylı veya onay bekleyen) bir oturum yuvası var mı.</summary>
    internal bool HasActiveSession
    {
        get { lock (_lock) return _slots.Count > 0; }
    }

    /// <summary>Test kancası: etkin (onaylı veya onay bekleyen) oturum yuvası sayısı.</summary>
    internal int SlotCount
    {
        get { lock (_lock) return _slots.Count; }
    }

    /// <summary>S5-4: paylaşılan ekran yakalayıcıları (testler için de görünür).</summary>
    internal ScreenFeeds Screens
    {
        get { lock (_lock) return _screens ??= new ScreenFeeds(_platform, Timings); }
    }

    /// <summary>S5-4: onaylanmış (başlamış) oturumlar, başlama sırasıyla.</summary>
    public IReadOnlyList<SessionInfo> ActiveSessions
    {
        get
        {
            lock (_lock)
                return [.. _slots.Select(s => s.Session?.Info).OfType<SessionInfo>().OrderBy(i => i.StartedAt)];
        }
    }

    /// <summary>
    /// S5-4: oturum nesneleri (onay bekleyenler dahil). Oturum başına özellikler (sohbet, dosya yöneticisi, araçlar)
    /// <see cref="HostSession"/>'a bağlanır; genel API'leri oturum kimliğiyle <see cref="FindSession"/> kullanmalıdır.
    /// </summary>
    internal IReadOnlyList<HostSession> Sessions
    {
        get
        {
            lock (_lock)
                return [.. _slots.Select(s => s.Session).OfType<HostSession>()];
        }
    }

    /// <summary>S5-4: kimliği verilen oturum (yoksa null).</summary>
    internal HostSession? FindSession(string sessionId)
    {
        lock (_lock)
            return _slots.Select(s => s.Session).FirstOrDefault(s => s?.SessionId == sessionId);
    }

    /// <summary>Tüm oturumları (ve bekleyen onay isteklerini) kapatır ("Hepsini kes").</summary>
    public void DisconnectActiveSession()
    {
        SessionSlot[] slots;
        lock (_lock)
            slots = [.. _slots];
        foreach (var slot in slots)
            slot.Close(CloseReasons.User);
    }

    /// <summary>S5-4: tek bir oturumu kapatır (banttaki o izleyicinin "Bağlantıyı kes" düğmesi). Diğerleri sürer.</summary>
    /// <returns>Böyle bir oturum vardı.</returns>
    public bool DisconnectSession(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        SessionSlot? slot;
        lock (_lock)
            slot = _slots.FirstOrDefault(s => s.SessionId == sessionId);
        slot?.Close(CloseReasons.User);
        return slot is not null;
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
        var policy = CurrentPolicy(); // S6-2: kilit dışında oku (kayıt defteri)
        lock (_lock)
        {
            if (agentToken.IsCancellationRequested)
                return false;
            if (_slots.Count < policy.CapSessions(_maxSessions))
            {
                var slot = new SessionSlot(sid, agentToken);
                _slots.Add(slot);
                slot.Task = Task.Run(() => RunSessionAsync(slot, sid, busy: false, lanChannel, policy), CancellationToken.None);
            }
            else if (_busyTask is null || _busyTask.IsCompleted)
            {
                var slot = new SessionSlot(sid, agentToken);
                _busyTask = Task.Run(() => RunSessionAsync(slot, sid, busy: true, lanChannel, policy), CancellationToken.None);
            }
            else
            {
                CoreLog.Warn("incoming dropped: busy");
                return false;
            }
            return true;
        }
    }

    private async Task RunSessionAsync(SessionSlot slot, string sid, bool busy, SecureChannelResult? lanChannel, HostPolicy policy)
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
                Policy = policy, // S6-2
                Unattended = busy || !policy.UnattendedAllowed ? null : Unattended,
                DomainAuth = busy || !policy.UnattendedAllowed ? null : DomainAuth, // S6-3 (katılımsız erişimin bir biçimi; S6-2 ilkesi kapatırsa yok)
                Sas = Sas,
                Screens = busy ? null : Screens,
                ChatEnabled = ChatEnabled && !busy && policy.ChatAllowed,       // S5-1, S6-2
                AnnotationSupported = AnnotationSupported && !busy && policy.AnnotationAllowed,
                ChatIn = busy ? null : OnChat,
                AnnotationIn = busy ? null : OnAnnotation,
                FileActivity = busy ? null : a => OnFileActivity(sid, a),              // S5-2 (+ S5-4 oturum kimliği)
                PermissionsChanged = busy ? null : p => OnPermissionsChanged(sid, p),  // S5-2
                Tools = busy || !policy.SessionToolsAllowed ? null : Tools,
                ControlSessions = _controlSessions, // S6-0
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
            WriteAudit(new AuditEvent(DateTimeOffset.UtcNow, "error", null, null, null, null, "connect:" + code) { SessionId = sid });
        }
        finally
        {
            lock (_lock)
                _slots.Remove(slot);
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
            _startedSessions++;
        UpdateStatus();
        CoreLog.Raise(SessionStarted, info, nameof(SessionStarted));
    }

    private void OnSessionEnded(SessionInfo info, string reason)
    {
        lock (_lock)
            _startedSessions--;
        UpdateStatus();
        CoreLog.Raise(SessionEnded, info, reason, nameof(SessionEnded));
    }

    private async Task StopSessionsAsync()
    {
        var tasks = new List<Task?>();
        lock (_lock)
        {
            foreach (var slot in _slots)
            {
                slot.Close(CloseReasons.Stopped);
                tasks.Add(slot.Task);
            }
            tasks.Add(_busyTask);
        }
        foreach (var t in tasks)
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
                : _startedSessions > 0 ? HostAgentStatus.InSession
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
    private sealed class SessionSlot(string sessionId, CancellationToken agentToken) : IDisposable
    {
        public string SessionId { get; } = sessionId;

        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(agentToken);
        private readonly Lock _lock = new();
        private HostSession? _session;
        private bool _closed, _disposed;

        public Task? Task { get; set; }
        public CancellationToken Token => _cts.Token;

        /// <summary>Kurulmuş oturum (henüz yoksa null). Kapatılırken de döner; slot listeden çıkınca kaybolur.</summary>
        public HostSession? Session
        {
            get { lock (_lock) return _session; }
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
