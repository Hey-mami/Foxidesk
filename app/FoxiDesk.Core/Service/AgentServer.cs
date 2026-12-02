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

/// <summary>S4-4: yakalama ajanının (SYSTEM, arayüzsüz) yerel hizmetleri: giriş masaüstünü izleyen yakalayıcı ve girdi.</summary>
public sealed class CaptureAgentServices
{
    /// <summary>Yakalayıcı; YALNIZCA ajanın yakalama iş parçacığında oluşturulur ve kullanılır.</summary>
    public required Func<IScreenCapturer> CreateCapturer { get; init; }
    /// <summary>Girdi; yalnızca ajanın girdi iş parçacığında çağrılır.</summary>
    public required IInputInjector Input { get; init; }
    /// <summary>Yakalama/girdi iş parçacıkları başlarken bir kez çalışır (ör. giriş masaüstüne geçiş). İsteğe bağlı.</summary>
    public Action? WorkerThreadInit { get; init; }
}

/// <summary>
/// S4-2/S4-4 (yakalama ajanı tarafı, SYSTEM): servisten gelen yakalama ve girdi isteklerini yerel hizmetlere uygular.
/// Yakalama ve girdi ayrı, adanmış iş parçacıklarında sırayla işlenir (SetThreadDesktop iş parçacığına özgüdür).
/// Servisten gelen her mesaj doğrulanır; onay, bant ve pano mesajları bu rolde protokol ihlalidir (arayüz kullanıcı
/// sürecindedir). Kanal kapanınca (servis durdu) <see cref="RunAsync"/> biter; süreç çıkar.
/// </summary>
public sealed class CaptureAgentServer : IAsyncDisposable
{
    private readonly AgentChannel _channel;
    private readonly CaptureAgentServices _s;
    private readonly int _pid;
    private readonly int _session;
    private readonly Worker _capture;
    private readonly Worker _input;
    private IScreenCapturer? _capturer; // yalnızca yakalama iş parçacığında
    private bool _forceFull = true;     // yalnızca yakalama iş parçacığında
    private int _lastW, _lastH;         // yalnızca yakalama iş parçacığında
    private int _welcomed;

    public CaptureAgentServer(Stream stream, CaptureAgentServices services, int processId, int sessionId)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(services);
        _s = services;
        _pid = processId;
        _session = sessionId;
        _channel = new AgentChannel(stream, t => t == AgentMessage.Welcome || AgentCodec.ServiceMaySend(AgentRole.Capture, t))
        {
            OnMessage = OnMessageAsync,
        };
        _capture = new Worker("Agent capture", services.WorkerThreadInit);
        _input = new Worker("Agent input", services.WorkerThreadInit);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            _channel.Notify(AgentMessage.Hello, AgentCodec.EncodeHello(_pid, _session, AgentRole.Capture));
            await _channel.RunAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _capture.Post(() =>
            {
                _capturer?.Dispose();
                _capturer = null;
            });
            _input.Post(() => Safe(_s.Input.ReleaseAll));
        }
    }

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
            default:
                throw new AgentProtocolException("Servisten beklenmeyen mesaj.");
        }
        return ValueTask.CompletedTask;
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

    internal static void Safe(Action a)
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
    internal sealed class Worker : IDisposable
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
