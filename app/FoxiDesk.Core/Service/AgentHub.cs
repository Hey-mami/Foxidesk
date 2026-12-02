using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S4-2 (servis tarafı): o an bağlı oturum ajanını tutar ve <see cref="HostAgent"/> ile bağlar:
/// <list type="bullet">
/// <item><see cref="Platform"/>: host oturumunun yakalama/girdi/pano/onayı ajana gider.</item>
/// <item>Oturum başlayınca/bitince ajana bildirilir (bant). Ajan sonradan bağlanırsa (kullanıcı oturum açtı, ajan
///   yeniden başladı) etkin oturum yeniden bildirilir: bant her zaman görünür (PLAN.md §5 kural 1).</item>
/// <item>Banttaki "Bağlantıyı kes" → <see cref="HostAgent.DisconnectActiveSession"/>.</item>
/// </list>
/// </summary>
public sealed class AgentHub
{
    private readonly Lock _lock = new();
    private AgentLink? _current;
    private SessionInfo? _session;
    private HostAgent? _agent;

    private readonly Func<bool> _interactiveUser;
    private readonly IImageEncoder _encoder;
    private ProxyHostPlatform _platform;

    public AgentHub(Func<bool> interactiveUser, string localName, IImageEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(interactiveUser);
        ArgumentNullException.ThrowIfNull(encoder);
        _interactiveUser = interactiveUser;
        _encoder = encoder;
        _platform = new ProxyHostPlatform(() => Current, interactiveUser, localName, encoder);
    }

    /// <summary>Geçerli host platformu (ajana yönlendirir).</summary>
    public ProxyHostPlatform Platform
    {
        get { lock (_lock) return _platform; }
    }

    /// <summary>Ayarlar değişti (ör. görünen ad): yeni host ajanı için yeni platform; pano aboneliği taşınır.</summary>
    public ProxyHostPlatform ReplacePlatform(string localName)
    {
        var next = new ProxyHostPlatform(() => Current, _interactiveUser, localName, _encoder);
        ProxyHostPlatform prev;
        AgentLink? link;
        lock (_lock)
        {
            prev = _platform;
            _platform = next;
            link = _current;
        }
        prev.OnLinkChanged(link, null);
        next.OnLinkChanged(null, link);
        return next;
    }

    /// <summary>Bağlı ve HELLO'su doğrulanmış ajan; yoksa null.</summary>
    public AgentLink? Current
    {
        get { lock (_lock) return _current is { IsOpen: true } c ? c : null; }
    }

    /// <summary>Ajan bağlandı (true) / ayrıldı (false).</summary>
    public event Action<bool>? AgentChanged;

    /// <summary>Host ajanının oturum olaylarını ajana bağlar. Bir kez çağrılır.</summary>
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
                l = _current;
            }
            l?.SessionStarted(info);
        };
        agent.SessionEnded += (_, reason) =>
        {
            AgentLink? l;
            lock (_lock)
            {
                _session = null;
                l = _current;
            }
            l?.SessionEnded(reason);
        };
    }

    /// <summary>Etkin bir oturum var mı (durum dosyası için).</summary>
    public bool InSession
    {
        get { lock (_lock) return _session is not null; }
    }

    /// <summary>
    /// Bir ajan kanalını sonuna kadar yürütür: HELLO doğrulanınca geçerli ajan olur, kanal kapanınca bırakılır.
    /// Aynı anda tek ajan: yenisi bağlanınca eskisi kapatılır.
    /// </summary>
    public async Task RunLinkAsync(Stream stream, Func<int, int, bool> validateHello, CancellationToken ct)
    {
        var link = new AgentLink(stream, validateHello);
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
            lock (_lock)
            {
                previous = _current;
                _current = link;
                session = _session;
            }
            Platform.OnLinkChanged(previous, link);
            if (previous is not null)
                await previous.DisposeAsync().ConfigureAwait(false);
            if (session is not null)
                link.SessionStarted(session);
            CoreLog.Raise(AgentChanged, true, nameof(AgentChanged));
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
            lock (_lock)
            {
                wasCurrent = ReferenceEquals(_current, link);
                if (wasCurrent)
                    _current = null;
            }
            if (wasCurrent)
            {
                Platform.OnLinkChanged(link, null);
                CoreLog.Raise(AgentChanged, false, nameof(AgentChanged));
            }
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
}
