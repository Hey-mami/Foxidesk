using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S4-2/S4-4 (servis tarafı): o an bağlı iki yardımcı süreci tutar ve <see cref="HostAgent"/> ile bağlar:
/// <list type="bullet">
/// <item><b>Yakalama</b> (<see cref="AgentRole.Capture"/>, SYSTEM, arayüzsüz): host oturumunun ekran yakalaması ve girdisi.</item>
/// <item><b>Arayüz</b> (<see cref="AgentRole.Ui"/>, oturum açmış kullanıcı): onay paneli, bant, pano. Oturum açma
///   ekranında (kullanıcı yok) arayüz süreci yoktur: onay istekleri reddedilir, katılımsız oturum sürer ve bant kullanıcı
///   oturum açıp arayüz bağlanınca hemen gösterilir (etkin oturum yeniden bildirilir).</item>
/// <item>Bant bekçisi (PLAN.md §5 kural 1): oturum sürerken kullanıcı oturum açmışsa ama arayüz süreci
///   <see cref="UiGrace"/> boyunca bağlı değilse (ör. kullanıcı/uzak taraf süreci sonlandırdı) oturum kesilir — bant
///   gizlenerek oturum sürdürülemez.</item>
/// <item>Banttaki "Bağlantıyı kes" → <see cref="HostAgent.DisconnectActiveSession"/>.</item>
/// </list>
/// </summary>
public sealed class AgentHub : IDisposable
{
    /// <summary>Varsayılan bant bekleme süresi: arayüz süreci yeniden başlatılabilsin (WPF soğuk açılış dahil).</summary>
    public static readonly TimeSpan DefaultUiGrace = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private AgentLink? _capture;
    private AgentLink? _ui;
    private SessionInfo? _session;
    private HostAgent? _agent;
    private Timer? _watchdog;
    private long _uiMissingSince = -1;

    private readonly Func<bool> _interactiveUser;
    private readonly IImageEncoder _encoder;
    private readonly IVideoEncoderFactory? _video;
    private ProxyHostPlatform _platform;

    /// <param name="interactiveUser">Konsolda oturum açmış bir kullanıcı var mı.</param>
    /// <param name="video">Servis tarafında H.264 kodlayıcı fabrikası (S4-4); null → yalnızca JPEG.</param>
    /// <param name="uiGrace">Bant bekçisinin süresi (testler kısaltır).</param>
    public AgentHub(Func<bool> interactiveUser, string localName, IImageEncoder encoder, IVideoEncoderFactory? video = null,
        TimeSpan? uiGrace = null)
    {
        ArgumentNullException.ThrowIfNull(interactiveUser);
        ArgumentNullException.ThrowIfNull(encoder);
        _interactiveUser = interactiveUser;
        _encoder = encoder;
        _video = video;
        UiGrace = uiGrace ?? DefaultUiGrace;
        _platform = NewPlatform(localName);
    }

    public TimeSpan UiGrace { get; }

    private ProxyHostPlatform NewPlatform(string localName) =>
        new(() => Capture, () => Ui, _interactiveUser, localName, _encoder, _video);

    /// <summary>Geçerli host platformu (yardımcı süreçlere yönlendirir).</summary>
    public ProxyHostPlatform Platform
    {
        get { lock (_lock) return _platform; }
    }

    /// <summary>Ayarlar değişti (ör. görünen ad): yeni host ajanı için yeni platform; pano aboneliği taşınır.</summary>
    public ProxyHostPlatform ReplacePlatform(string localName)
    {
        var next = NewPlatform(localName);
        ProxyHostPlatform prev;
        AgentLink? ui;
        lock (_lock)
        {
            prev = _platform;
            _platform = next;
            ui = _ui;
        }
        prev.OnUiLinkChanged(ui, null);
        next.OnUiLinkChanged(null, ui);
        return next;
    }

    /// <summary>Bağlı ve HELLO'su doğrulanmış yakalama ajanı; yoksa null.</summary>
    public AgentLink? Capture
    {
        get { lock (_lock) return _capture is { IsOpen: true } c ? c : null; }
    }

    /// <summary>Bağlı ve HELLO'su doğrulanmış arayüz ajanı (kullanıcı süreci); yoksa null.</summary>
    public AgentLink? Ui
    {
        get { lock (_lock) return _ui is { IsOpen: true } c ? c : null; }
    }

    /// <summary>Bir yardımcı süreç bağlandı (true) / ayrıldı (false).</summary>
    public event Action<AgentRole, bool>? AgentChanged;

    /// <summary>Bant bekçisi oturumu kesti (arayüz süreci yok).</summary>
    public event Action? BannerUnavailable;

    /// <summary>Host ajanının oturum olaylarını bağlar. Ajan değişince (ayar değişikliği) yeniden çağrılabilir.</summary>
    public void Bind(HostAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        lock (_lock)
            _agent = agent;
        agent.SessionStarted += info =>
        {
            AgentLink? l;
            lock (_lock)
            {
                _session = info;
                l = _ui;
                _uiMissingSince = -1;
                _watchdog ??= new Timer(_ => CheckBanner(), null, TimeSpan.FromMilliseconds(250), WatchdogPeriod);
            }
            l?.SessionStarted(info);
        };
        agent.SessionEnded += (_, reason) =>
        {
            AgentLink? l;
            Timer? t;
            lock (_lock)
            {
                _session = null;
                l = _ui;
                t = _watchdog;
                _watchdog = null;
            }
            t?.Dispose();
            l?.SessionEnded(reason);
        };
    }

    private TimeSpan WatchdogPeriod => TimeSpan.FromMilliseconds(Math.Clamp(UiGrace.TotalMilliseconds / 4, 50, 1000));

    /// <summary>Etkin bir oturum var mı (durum dosyası için).</summary>
    public bool InSession
    {
        get { lock (_lock) return _session is not null; }
    }

    private void CheckBanner()
    {
        bool user;
        try { user = _interactiveUser(); }
        catch (Exception ex)
        {
            CoreLog.Warn("interactive user check failed", ex);
            user = true; // emin değilsek bant gerekli say
        }
        HostAgent? agent = null;
        lock (_lock)
        {
            if (_session is null || (_ui is { IsOpen: true }) || !user)
            {
                _uiMissingSince = -1;
                return;
            }
            long now = Environment.TickCount64;
            if (_uiMissingSince < 0)
            {
                _uiMissingSince = now;
                return;
            }
            if (now - _uiMissingSince < (long)UiGrace.TotalMilliseconds)
                return;
            _uiMissingSince = -1;
            agent = _agent;
        }
        CoreLog.Warn("session banner unavailable; disconnecting session");
        CoreLog.Raise(BannerUnavailable, nameof(BannerUnavailable));
        agent?.DisconnectActiveSession();
    }

    /// <summary>
    /// Bir yardımcı süreç kanalını sonuna kadar yürütür: HELLO (rol + kimlik) doğrulanınca o rolün geçerli bağlantısı
    /// olur, kanal kapanınca bırakılır. Her rolde aynı anda tek bağlantı: yenisi bağlanınca eskisi kapatılır.
    /// </summary>
    public async Task RunLinkAsync(Stream stream, AgentRole role, Func<int, int, bool> validateHello, CancellationToken ct)
    {
        var link = new AgentLink(stream, role, validateHello);
        if (role == AgentRole.Ui)
            link.DisconnectRequested += OnDisconnectRequested;
        var run = link.RunAsync(ct);
        AgentLink? previous = null;
        try
        {
            try
            {
                await link.Ready.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or AgentProtocolException)
            {
                return; // HELLO gelmedi/doğrulanamadı: run aşağıda biter
            }

            SessionInfo? session;
            ProxyHostPlatform platform;
            lock (_lock)
            {
                if (role == AgentRole.Capture)
                {
                    previous = _capture;
                    _capture = link;
                }
                else
                {
                    previous = _ui;
                    _ui = link;
                }
                session = _session;
                platform = _platform;
            }
            if (role == AgentRole.Ui)
                platform.OnUiLinkChanged(previous, link);
            if (previous is not null)
                await previous.DisposeAsync().ConfigureAwait(false);
            if (role == AgentRole.Ui && session is not null)
                link.SessionStarted(session); // oturum sürüyorsa bant hemen görünsün
            CoreLog.Raise(AgentChanged, role, true, nameof(AgentChanged));
        }
        finally
        {
            try { await run.ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or AgentProtocolException or OperationCanceledException or ObjectDisposedException)
            {
                if (ex is AgentProtocolException)
                    CoreLog.Warn("agent link protocol violation", ex);
            }
            bool wasCurrent;
            ProxyHostPlatform platform;
            lock (_lock)
            {
                if (role == AgentRole.Capture)
                {
                    wasCurrent = ReferenceEquals(_capture, link);
                    if (wasCurrent)
                        _capture = null;
                }
                else
                {
                    wasCurrent = ReferenceEquals(_ui, link);
                    if (wasCurrent)
                        _ui = null;
                }
                platform = _platform;
            }
            if (wasCurrent)
            {
                if (role == AgentRole.Ui)
                    platform.OnUiLinkChanged(link, null);
                CoreLog.Raise(AgentChanged, role, false, nameof(AgentChanged));
            }
            if (role == AgentRole.Ui)
                link.DisconnectRequested -= OnDisconnectRequested;
            await link.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnDisconnectRequested()
    {
        HostAgent? a;
        lock (_lock)
            a = _agent;
        a?.DisconnectActiveSession();
    }

    public void Dispose()
    {
        Timer? t;
        lock (_lock)
        {
            t = _watchdog;
            _watchdog = null;
        }
        t?.Dispose();
    }
}
