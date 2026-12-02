using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S4-2/S4-4 (servis tarafı): <see cref="IHostPlatform"/>'u yardımcı süreçlere yönlendirir: yakalama ve girdi →
/// yakalama ajanı (SYSTEM, arayüzsüz); onay ve pano → arayüz ajanı (oturum açmış kullanıcı). Yakalama ajanı yeniden
/// başlarsa (oturum değişti, çöktü) yakalayıcı yeni ajanda yeniden açılır ve tam kare ister; ajan yokken kare gelmez,
/// girdi düşer. Arayüz ajanı yoksa (oturum açma ekranı) onay istekleri reddedilir (kimse onaylayamaz — sessiz kabul YOK).
/// Dosya aktarımı servis modunda kapalıdır (<see cref="Files"/> = null): dosyalar SYSTEM adına yazılmamalı.
/// Video (H.264, S4-4): kodlama servis sürecinde yapılır — ajandan gelen BGRA farkları <see cref="FrameAssembler"/> ile
/// tam kareye birleştirilir ve <c>HostSession</c> bunu <see cref="Video"/> fabrikasıyla kodlar (kanalda yeni
/// ayrıştırıcı yok). Kodlayıcı yoksa/bozulursa oturum JPEG karolara düşer.
/// </summary>
public sealed class ProxyHostPlatform : IHostPlatform
{
    private readonly Func<AgentLink?> _capture;
    private readonly Func<bool> _interactiveUser;
    private readonly ProxyInput _input;
    private readonly ProxyClipboard _clipboard;
    private readonly ProxyConsent _consent;

    /// <param name="capture">O an bağlı ve hazır yakalama ajanı (yoksa null).</param>
    /// <param name="ui">O an bağlı ve hazır arayüz ajanı (yoksa null).</param>
    /// <param name="interactiveUser">Konsolda oturum açmış bir kullanıcı var mı (yoksa onay istenmez, reddedilir).</param>
    /// <param name="video">H.264 kodlayıcı fabrikası (servis sürecinde); null → yalnızca JPEG.</param>
    public ProxyHostPlatform(Func<AgentLink?> capture, Func<AgentLink?> ui, Func<bool> interactiveUser, string localName,
        IImageEncoder encoder, IVideoEncoderFactory? video = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(interactiveUser);
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(encoder);
        _capture = capture;
        _interactiveUser = interactiveUser;
        LocalName = localName;
        Encoder = encoder;
        Video = video;
        _input = new ProxyInput(capture);
        _clipboard = new ProxyClipboard(ui);
        _consent = new ProxyConsent(ui, interactiveUser);
    }

    public string LocalName { get; }
    public IImageEncoder Encoder { get; }
    /// <summary>S4-4: servis modunda H.264 (kodlama servis sürecinde, birleştirilmiş BGRA kare üzerinde).</summary>
    public IVideoEncoderFactory? Video { get; }
    public IInputInjector Input => _input;
    public IClipboard Clipboard => _clipboard;
    public IConsentPrompt Consent => _consent;
    public IFileReceiver? Files => null;

    public IScreenCapturer CreateCapturer() => new ProxyCapturer(_capture);

    /// <summary>Yeni bir arayüz ajanı bağlandı (veya gitti): pano aboneliği yeni ajana taşınır.</summary>
    public void OnUiLinkChanged(AgentLink? previous, AgentLink? current) => _clipboard.Move(previous, current);

    private sealed class ProxyCapturer(Func<AgentLink?> link) : IScreenCapturer
    {
        private readonly FrameAssembler _assembler = new();
        private AgentLink? _open;
        private List<MonitorInfo> _monitors = [new MonitorInfo(0, "", 0, 0, 1024, 768, true)];
        private int _selected;
        private int _wantMonitor = -1;

        public int SelectedMonitor => _selected;

        public IReadOnlyList<MonitorInfo> GetMonitors()
        {
            if (Current() is { } l)
            {
                try
                {
                    var (mons, active) = l.GetMonitorsAsync(CancellationToken.None).GetAwaiter().GetResult();
                    _monitors = mons;
                    _selected = active;
                }
                catch (Exception ex) when (IsLinkFailure(ex))
                {
                    CoreLog.Warn("agent monitors failed", ex);
                }
            }
            return _monitors;
        }

        public void SelectMonitor(int index)
        {
            _wantMonitor = index;
            if (Current() is { } l)
            {
                try
                {
                    l.SelectMonitorAsync(index, CancellationToken.None).GetAwaiter().GetResult();
                    _selected = index;
                    _assembler.Reset();
                }
                catch (Exception ex) when (IsLinkFailure(ex))
                {
                    CoreLog.Warn("agent select monitor failed", ex);
                }
            }
        }

        public CapturedFrame? Capture(TimeSpan timeout)
        {
            var l = Current();
            if (l is null)
            {
                Thread.Sleep(timeout);
                return null;
            }
            try
            {
                var payload = l.CaptureNextAsync(timeout, CancellationToken.None).GetAwaiter().GetResult();
                return payload is null ? null : _assembler.Apply(payload);
            }
            catch (Exception ex) when (IsLinkFailure(ex))
            {
                // Ajan kapandı/değişti: bir sonraki çağrıda yeni ajanda yeniden açılır.
                CoreLog.Warn("agent capture failed", ex);
                _open = null;
                Thread.Sleep(timeout);
                return null;
            }
        }

        /// <summary>Geçerli ajan; değiştiyse yakalayıcıyı orada açar (monitör seçimi taşınır, sonraki kare tam kare).</summary>
        private AgentLink? Current()
        {
            var l = link();
            if (l is null || !l.IsOpen)
                return null;
            if (ReferenceEquals(l, _open))
                return l;
            try
            {
                l.CaptureOpenAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (_wantMonitor >= 0)
                    l.SelectMonitorAsync(_wantMonitor, CancellationToken.None).GetAwaiter().GetResult();
                _assembler.Reset();
                _open = l;
                return l;
            }
            catch (Exception ex) when (IsLinkFailure(ex))
            {
                CoreLog.Warn("agent capture open failed", ex);
                return null;
            }
        }

        public void Dispose()
        {
            if (_open is { IsOpen: true } l)
                l.CaptureClose();
            _open = null;
        }
    }

    private sealed class ProxyInput(Func<AgentLink?> link) : IInputInjector
    {
        public void Key(ushort scanCode, bool up, bool extended) => link()?.Key(scanCode, up, extended);
        public void Text(string text) => link()?.Text(text);
        public void Mouse(MouseInput input, MonitorInfo monitor) => link()?.Mouse(input, monitor);
        public void ReleaseAll() => link()?.ReleaseAll();
    }

    private sealed class ProxyClipboard(Func<AgentLink?> link) : IClipboard
    {
        private readonly Lock _lock = new();
        private Action<string>? _handlers;

        public event Action<string>? TextChanged
        {
            add
            {
                lock (_lock)
                {
                    bool first = _handlers is null;
                    _handlers += value;
                    if (first)
                        link()?.WatchClipboard(true);
                }
            }
            remove
            {
                lock (_lock)
                {
                    _handlers -= value;
                    if (_handlers is null)
                        link()?.WatchClipboard(false);
                }
            }
        }

        public void SetText(string text) => link()?.SetClipboard(text);

        public void Move(AgentLink? previous, AgentLink? current)
        {
            if (previous is not null)
                previous.ClipboardChanged -= Raise;
            if (current is null)
                return;
            current.ClipboardChanged += Raise;
            lock (_lock)
            {
                if (_handlers is not null)
                    current.WatchClipboard(true);
            }
        }

        private void Raise(string text)
        {
            Action<string>? h;
            lock (_lock)
                h = _handlers;
            CoreLog.Raise(h, text, nameof(TextChanged));
        }
    }

    private sealed class ProxyConsent(Func<AgentLink?> link, Func<bool> interactiveUser) : IConsentPrompt
    {
        public async Task<ConsentResult> AskAsync(ConsentRequest request, CancellationToken ct)
        {
            bool user;
            try { user = interactiveUser(); }
            catch (Exception ex)
            {
                CoreLog.Warn("interactive user check failed", ex);
                user = false;
            }
            // Oturum açmış kullanıcı yoksa (oturum açma ekranı) onaylayacak kimse yok: reddet.
            if (!user || link() is not { IsOpen: true } l)
                return new ConsentResult(false, Permissions.None);
            try
            {
                return await l.AskConsentAsync(request, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsLinkFailure(ex))
            {
                CoreLog.Warn("agent consent failed", ex);
                return new ConsentResult(false, Permissions.None);
            }
        }
    }

    private static bool IsLinkFailure(Exception ex) =>
        ex is IOException or TimeoutException or AgentProtocolException or AgentRemoteException or ObjectDisposedException;
}
