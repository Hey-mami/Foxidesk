using System.Collections.Concurrent;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Service;

/// <summary>S4-2: oturum ajanında her zaman üstte bant (PLAN.md §5 kural 1). Uygulama arayüz iş parçacığına aktarır.</summary>
public interface ISessionIndicator
{
    void Show(SessionInfo session);
    void Hide(string reason);
    /// <summary>Kullanıcı banttaki "Bağlantıyı kes"e bastı.</summary>
    event Action? DisconnectRequested;
}

/// <summary>Oturum ajanının yerel hizmetleri (Windows: giriş masaüstünü izleyen yakalayıcı/girdi, pano, onay paneli, bant).</summary>
public sealed class AgentServices
{
    /// <summary>Yakalayıcı; YALNIZCA ajanın yakalama iş parçacığında oluşturulur ve kullanılır.</summary>
    public required Func<IScreenCapturer> CreateCapturer { get; init; }
    /// <summary>Girdi; yalnızca ajanın girdi iş parçacığında çağrılır.</summary>
    public required IInputInjector Input { get; init; }
    public required IClipboard Clipboard { get; init; }
    public required IConsentPrompt Consent { get; init; }
    public required ISessionIndicator Indicator { get; init; }
    /// <summary>Yakalama/girdi iş parçacıkları başlarken bir kez çalışır (ör. giriş masaüstüne geçiş). İsteğe bağlı.</summary>
    public Action? WorkerThreadInit { get; init; }
}

/// <summary>
/// S4-2 (ajan tarafı): servisten gelen istekleri yerel hizmetlere uygular. Yakalama ve girdi ayrı, adanmış
/// iş parçacıklarında sırayla işlenir (SetThreadDesktop iş parçacığına özgüdür). Servisten gelen her mesaj doğrulanır.
/// Kanal kapanınca (servis durdu) bant kapatılır ve <see cref="RunAsync"/> biter; uygulama çıkar.
/// </summary>
public sealed class AgentServer : IAsyncDisposable
{
    private readonly AgentChannel _channel;
    private readonly AgentServices _s;
    private readonly int _pid;
    private readonly int _session;
    private readonly Worker _capture;
    private readonly Worker _input;
    private readonly ConcurrentDictionary<uint, CancellationTokenSource> _consents = new();
    private IScreenCapturer? _capturer; // yalnızca yakalama iş parçacığında
    private bool _forceFull = true;     // yalnızca yakalama iş parçacığında
    private int _lastW, _lastH;         // yalnızca yakalama iş parçacığında
    private int _clipboardWatch;
    private int _welcomed;
    private bool _sessionShown;

    public AgentServer(Stream stream, AgentServices services, int processId, int sessionId)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(services);
        _s = services;
        _pid = processId;
        _session = sessionId;
        _channel = new AgentChannel(stream) { OnMessage = OnMessageAsync };
        _capture = new Worker("Agent capture", services.WorkerThreadInit);
        _input = new Worker("Agent input", services.WorkerThreadInit);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _s.Clipboard.TextChanged += OnLocalClipboard;
        _s.Indicator.DisconnectRequested += OnDisconnect;
        try
        {
            _channel.Notify(AgentMessage.Hello, AgentCodec.EncodeHello(_pid, _session));
            await _channel.RunAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _s.Clipboard.TextChanged -= OnLocalClipboard;
            _s.Indicator.DisconnectRequested -= OnDisconnect;
            foreach (var c in _consents.Values)
            {
                try { c.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            if (_sessionShown)
                Safe(() => _s.Indicator.Hide(Session.CloseReasons.Stopped));
            _capture.Post(() =>
            {
                _capturer?.Dispose();
                _capturer = null;
            });
            _input.Post(() => Safe(_s.Input.ReleaseAll));
        }
    }

    private void OnLocalClipboard(string text)
    {
        if (Volatile.Read(ref _clipboardWatch) == 0 || text is null)
            return;
        try
        {
            _channel.Notify(AgentMessage.ClipboardChanged, Messages.EncodeText(text, ProtocolLimits.MaxClipboardBytes));
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or System.Text.EncoderFallbackException)
        {
            CoreLog.Warn("agent clipboard too large or invalid; not sent");
        }
    }

    private void OnDisconnect() => _channel.Notify(AgentMessage.DisconnectRequest, []);

    private ValueTask OnMessageAsync(AgentFrame f)
    {
        var p = f.Payload;
        if (Volatile.Read(ref _welcomed) == 0)
        {
            if (f.Type != AgentMessage.Welcome)
                throw new AgentProtocolException("WELCOME bekleniyordu.");
            Volatile.Write(ref _welcomed, 1);
            return ValueTask.CompletedTask;
        }
        switch (f.Type)
        {
            case AgentMessage.GetMonitors:
                Empty(p);
                _capture.Post(() => Reply(f, () =>
                {
                    var c = Capturer();
                    var mons = c.GetMonitors().Take(ProtocolLimits.MaxMonitors).ToList();
                    return (AgentMessage.Monitors, Messages.EncodeScreenInfo(new ScreenInfoMessage(mons, c.SelectedMonitor)));
                }));
                break;
            case AgentMessage.SelectMonitor:
                uint index = AgentCodec.DecodeU32(p);
                if (index > ProtocolLimits.MaxMonitors)
                    throw new AgentProtocolException("Monitör indeksi geçersiz.");
                _capture.Post(() => Reply(f, () =>
                {
                    var c = Capturer();
                    if (c.GetMonitors().Any(m => m.Index == (int)index))
                    {
                        c.SelectMonitor((int)index);
                        _forceFull = true;
                    }
                    return (AgentMessage.Ok, []);
                }));
                break;
            case AgentMessage.CaptureOpen:
                Empty(p);
                _capture.Post(() => Reply(f, () =>
                {
                    _capturer?.Dispose();
                    _capturer = null;
                    Capturer();
                    _forceFull = true;
                    return (AgentMessage.Ok, []);
                }));
                break;
            case AgentMessage.CaptureClose:
                Empty(p);
                _capture.Post(() =>
                {
                    _capturer?.Dispose();
                    _capturer = null;
                });
                break;
            case AgentMessage.CaptureNext:
                uint ms = AgentCodec.DecodeU32(p);
                var timeout = TimeSpan.FromMilliseconds(Math.Min(ms, 5000));
                _capture.Post(() => Reply(f, () =>
                {
                    var frame = Capturer().Capture(timeout);
                    if (frame is null)
                        return (AgentMessage.NoFrame, []);
                    bool sizeChanged = frame.Width != _lastW || frame.Height != _lastH;
                    var data = FrameDelta.Encode(frame, _forceFull || sizeChanged);
                    _forceFull = false;
                    _lastW = frame.Width;
                    _lastH = frame.Height;
                    return (AgentMessage.Frame, data);
                }));
                break;
            case AgentMessage.Key:
                KeyMessage key;
                try { key = Messages.DecodeKey(p); }
                catch (ProtocolException) { throw new AgentProtocolException("Key geçersiz."); }
                _input.Post(() => Safe(() => _s.Input.Key(key.ScanCode, key.Up, key.Extended)));
                break;
            case AgentMessage.Mouse:
                var (mouse, mon) = AgentCodec.DecodeMouse(p);
                _input.Post(() => Safe(() => _s.Input.Mouse(mouse, mon)));
                break;
            case AgentMessage.Text:
                string text = AgentCodec.DecodeText(p, ProtocolLimits.MaxInputTextBytes);
                if (text.Length > 0)
                    _input.Post(() => Safe(() => _s.Input.Text(text)));
                break;
            case AgentMessage.ReleaseAll:
                Empty(p);
                _input.Post(() => Safe(_s.Input.ReleaseAll));
                break;
            case AgentMessage.ClipboardSet:
                string clip = AgentCodec.DecodeText(p, ProtocolLimits.MaxClipboardBytes);
                Safe(() => _s.Clipboard.SetText(clip));
                break;
            case AgentMessage.ClipboardWatch:
                if (p.Length != 1 || p[0] > 1)
                    throw new AgentProtocolException("ClipboardWatch geçersiz.");
                Volatile.Write(ref _clipboardWatch, p[0]);
                break;
            case AgentMessage.ConsentAsk:
                var request = AgentCodec.DecodeConsentAsk(p);
                _ = AskAsync(f, request);
                break;
            case AgentMessage.ConsentCancel:
                uint seq = AgentCodec.DecodeU32(p);
                if (_consents.TryGetValue(seq, out var cts))
                {
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                }
                break;
            case AgentMessage.SessionStarted:
                var info = AgentCodec.DecodeSessionStarted(p);
                _sessionShown = true;
                Safe(() => _s.Indicator.Show(info));
                break;
            case AgentMessage.SessionEnded:
                string reason = AgentCodec.DecodeSessionEnded(p);
                _sessionShown = false;
                Safe(() => _s.Indicator.Hide(reason));
                _input.Post(() => Safe(_s.Input.ReleaseAll));
                break;
            default:
                throw new AgentProtocolException("Servisten beklenmeyen mesaj.");
        }
        return ValueTask.CompletedTask;
    }

    private async Task AskAsync(AgentFrame f, ConsentRequest request)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_channel.Lifetime);
        if (!_consents.TryAdd(f.Seq, cts))
        {
            _channel.Reply(f, AgentMessage.Error, AgentCodec.EncodeError("busy"));
            return;
        }
        ConsentResult result;
        try
        {
            result = await _s.Consent.AskAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = new ConsentResult(false, Permissions.None);
        }
        catch (Exception ex)
        {
            CoreLog.Warn("agent consent prompt failed", ex);
            result = new ConsentResult(false, Permissions.None);
        }
        finally
        {
            _consents.TryRemove(f.Seq, out _);
        }
        _channel.Reply(f, AgentMessage.ConsentAnswer, AgentCodec.EncodeConsentAnswer(result));
    }

    private IScreenCapturer Capturer() => _capturer ??= _s.CreateCapturer();

    private void Reply(AgentFrame request, Func<(AgentMessage Type, byte[] Payload)> work)
    {
        try
        {
            var (type, payload) = work();
            _channel.Reply(request, type, payload);
        }
        catch (Exception ex)
        {
            CoreLog.Warn("agent request failed: " + request.Type, ex);
            // Yakalayıcı bozulduysa bir sonraki istekte yeniden oluşturulur.
            if (request.Type is AgentMessage.CaptureNext or AgentMessage.GetMonitors or AgentMessage.CaptureOpen)
            {
                try { _capturer?.Dispose(); }
                catch (Exception dex) { CoreLog.Warn("capturer dispose failed", dex); }
                _capturer = null;
                _forceFull = true;
            }
            _channel.Reply(request, AgentMessage.Error, AgentCodec.EncodeError("failed"));
        }
    }

    private static void Empty(byte[] p)
    {
        if (p.Length != 0)
            throw new AgentProtocolException("Boş yük bekleniyordu.");
    }

    private static void Safe(Action a)
    {
        try { a(); }
        catch (Exception ex) { CoreLog.Warn("agent platform call failed", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        await _channel.DisposeAsync().ConfigureAwait(false);
        _capture.Dispose();
        _input.Dispose();
    }

    /// <summary>Tek, adanmış arka plan iş parçacığında sıralı iş kuyruğu.</summary>
    private sealed class Worker : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new(boundedCapacity: 4096);
        private readonly Thread _thread;

        public Worker(string name, Action? init)
        {
            _thread = new Thread(() =>
            {
                if (init is not null)
                    Safe(init);
                foreach (var a in _queue.GetConsumingEnumerable())
                    Safe(a);
            })
            { IsBackground = true, Name = name };
            _thread.Start();
        }

        public void Post(Action a)
        {
            try
            {
                if (!_queue.TryAdd(a))
                    CoreLog.Warn("agent worker queue full; dropped");
            }
            catch (InvalidOperationException)
            {
                // Kapanıyor.
            }
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(2));
            _queue.Dispose();
        }
    }
}
