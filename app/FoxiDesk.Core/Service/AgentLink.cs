using System.Text;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S4-2/S4-4 (servis tarafı): bağlı bir yardımcı süreçle (yakalama: SYSTEM; arayüz: oturum açmış kullanıcı) konuşma.
/// Kanal açıldıktan sonra <see cref="RunAsync"/> HELLO'yu bekler (10 sn), rolün bu kanalın rolü olduğunu ve kimliği
/// (<c>validateHello</c>: süreç kimliği başlatılan süreçinki mi, oturum doğru mu) doğrular ve okuma döngüsünü yürütür.
/// Karşı taraf yalnızca kendi rolünün mesajlarını gönderebilir; arayüz kanalında büyük kare yanıtı kabul edilmez
/// (kullanıcı süreci servise büyük bellek ayırtamaz).
/// </summary>
public sealed class AgentLink : IAsyncDisposable
{
    private static readonly TimeSpan ControlTimeout = TimeSpan.FromSeconds(10);
    private readonly AgentChannel _channel;
    private readonly Func<int, int, bool> _validateHello;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _helloSeen;

    /// <param name="stream">Bağlanmış kanal (Windows: yakalama → ACL yalnızca SYSTEM; arayüz → SYSTEM + o kullanıcının SID'i).</param>
    /// <param name="role">Bu kanalda beklenen rol; HELLO'daki rol farklıysa bağlantı kapatılır.</param>
    /// <param name="validateHello">(pid, oturum) → kabul. false: bağlantı kapatılır.</param>
    public AgentLink(Stream stream, AgentRole role, Func<int, int, bool> validateHello)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(validateHello);
        Role = role;
        _channel = new AgentChannel(stream,
            t => t == AgentMessage.Hello || AgentCodec.AgentMaySend(role, t) || AgentCodec.AgentMayReply(role, t),
            allowFrames: role == AgentRole.Capture)
        {
            OnMessage = OnMessageAsync,
        };
        _validateHello = validateHello;
    }

    /// <summary>Bu kanalın rolü.</summary>
    public AgentRole Role { get; }

    /// <summary>Ajanın bildirdiği Windows oturum kimliği (HELLO'dan sonra).</summary>
    public int SessionId { get; private set; } = -1;

    public bool IsOpen => !_channel.Lifetime.IsCancellationRequested;

    /// <summary>HELLO doğrulandı; istekler gönderilebilir.</summary>
    public Task Ready => _ready.Task;

    /// <summary>Ajanın yerel panosu değişti (okuma iş parçacığından).</summary>
    public event Action<string>? ClipboardChanged;

    /// <summary>Kullanıcı ajanın bandında "Bağlantıyı kes"e bastı.</summary>
    public event Action? DisconnectRequested;

    public async Task RunAsync(CancellationToken ct)
    {
        var run = _channel.RunAsync(ct);
        var timeout = Task.Delay(ControlTimeout, ct);
        var first = await Task.WhenAny(_ready.Task, run, timeout).ConfigureAwait(false);
        if (first != _ready.Task)
        {
            if (first == timeout && !timeout.IsCanceled)
                CoreLog.Warn("agent hello timeout");
            await _channel.DisposeAsync().ConfigureAwait(false);
        }
        try
        {
            await run.ConfigureAwait(false);
        }
        finally
        {
            _ready.TrySetException(new IOException("Ajan kanalı kapandı."));
            CoreLog.Observe(_ready.Task, "agent ready");
        }
    }

    private ValueTask OnMessageAsync(AgentFrame f)
    {
        if (Volatile.Read(ref _helloSeen) == 0)
        {
            if (f.Type != AgentMessage.Hello)
                throw new AgentProtocolException("Ajan HELLO bekleniyordu.");
            var (pid, session, role) = AgentCodec.DecodeHello(f.Payload);
            if (role != Role || !_validateHello(pid, session))
                throw new AgentProtocolException("Ajan doğrulanamadı.");
            SessionId = session;
            Volatile.Write(ref _helloSeen, 1);
            _channel.Notify(AgentMessage.Welcome, Encoding.UTF8.GetBytes("{\"v\":" + AgentLimits.Version + "}"));
            _ready.TrySetResult();
            return ValueTask.CompletedTask;
        }
        if (!AgentCodec.AgentMaySend(Role, f.Type))
            throw new AgentProtocolException("Ajandan beklenmeyen mesaj.");
        switch (f.Type)
        {
            case AgentMessage.ClipboardChanged:
                string text = AgentCodec.DecodeText(f.Payload, ProtocolLimits.MaxClipboardBytes);
                CoreLog.Raise(ClipboardChanged, text, nameof(ClipboardChanged));
                break;
            case AgentMessage.DisconnectRequest:
                CoreLog.Raise(DisconnectRequested, nameof(DisconnectRequested));
                break;
            default:
                throw new AgentProtocolException("Ajandan beklenmeyen mesaj.");
        }
        return ValueTask.CompletedTask;
    }

    // ── Yakalama ─────────────────────────────────────────────────────────────
    internal async Task<(List<MonitorInfo> Monitors, int Active)> GetMonitorsAsync(CancellationToken ct)
    {
        var r = await _channel.RequestAsync(AgentMessage.GetMonitors, [], ControlTimeout, ct).ConfigureAwait(false);
        if (r.Type != AgentMessage.Monitors)
            throw new AgentProtocolException("Monitör yanıtı bekleniyordu.");
        try
        {
            var si = Messages.DecodeScreenInfo(r.Payload);
            return ([.. si.Monitors], si.Active);
        }
        catch (ProtocolException)
        {
            throw new AgentProtocolException("Monitör listesi geçersiz.");
        }
    }

    internal async Task SelectMonitorAsync(int index, CancellationToken ct) =>
        ExpectOk(await _channel.RequestAsync(AgentMessage.SelectMonitor, AgentCodec.EncodeU32((uint)index), ControlTimeout, ct)
            .ConfigureAwait(false));

    internal async Task CaptureOpenAsync(CancellationToken ct) =>
        ExpectOk(await _channel.RequestAsync(AgentMessage.CaptureOpen, [], ControlTimeout, ct).ConfigureAwait(false));

    internal void CaptureClose() => _channel.Notify(AgentMessage.CaptureClose, []);

    /// <summary>Bir sonraki kareyi ister. null: süre içinde değişiklik yok.</summary>
    internal async Task<byte[]?> CaptureNextAsync(TimeSpan timeout, CancellationToken ct)
    {
        uint ms = (uint)Math.Clamp(timeout.TotalMilliseconds, 0, 5000);
        var r = await _channel.RequestAsync(AgentMessage.CaptureNext, AgentCodec.EncodeU32(ms), timeout + ControlTimeout, ct)
            .ConfigureAwait(false);
        return r.Type switch
        {
            AgentMessage.Frame => r.Payload,
            AgentMessage.NoFrame => null,
            _ => throw new AgentProtocolException("Kare yanıtı bekleniyordu."),
        };
    }

    // ── Girdi ve pano (bildirim; sıra korunur) ───────────────────────────────
    internal void Key(ushort scanCode, bool up, bool extended) =>
        _channel.Notify(AgentMessage.Key, Messages.EncodeKey(new KeyMessage(scanCode, up, extended)));

    internal void Mouse(MouseInput input, MonitorInfo monitor) => _channel.Notify(AgentMessage.Mouse, AgentCodec.EncodeMouse(input, monitor));

    internal void Text(string text) => _channel.Notify(AgentMessage.Text, Messages.EncodeText(text, ProtocolLimits.MaxInputTextBytes));

    internal void ReleaseAll() => _channel.Notify(AgentMessage.ReleaseAll, []);

    internal void SetClipboard(string text) =>
        _channel.Notify(AgentMessage.ClipboardSet, Messages.EncodeText(text, ProtocolLimits.MaxClipboardBytes));

    internal void WatchClipboard(bool on) => _channel.Notify(AgentMessage.ClipboardWatch, [on ? (byte)1 : (byte)0]);

    // ── Onay ve bant ─────────────────────────────────────────────────────────
    /// <summary>Onay panelini ajanın oturumunda gösterir. İptal edilirse ajana ConsentCancel gider.</summary>
    internal async Task<ConsentResult> AskConsentAsync(ConsentRequest request, CancellationToken ct)
    {
        uint seq = 0;
        AgentFrame r;
        try
        {
            // Onay paneli kendi 30 sn zaman aşımını uygular; burada yalnızca güvenlik payı.
            r = await _channel.RequestAsync(AgentMessage.ConsentAsk, AgentCodec.EncodeConsentAsk(request),
                TimeSpan.FromSeconds(120), ct, s => seq = s).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            // S5-3: ct.Register yerine burada — WaitAsync iptali kaydı geri çağrı çalışmadan serbest bırakabiliyordu
            // (panel ajanda açık kalıyordu).
            if (seq != 0)
                _channel.Notify(AgentMessage.ConsentCancel, AgentCodec.EncodeU32(seq));
            throw;
        }
        if (r.Type != AgentMessage.ConsentAnswer)
            throw new AgentProtocolException("Onay yanıtı bekleniyordu.");
        return AgentCodec.DecodeConsentAnswer(r.Payload);
    }

    /// <summary>S5-3: yeniden başlatma onayını ajanın oturumunda sorar (varsayılan Hayır). İptal → ajana RestartCancel.</summary>
    internal async Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct)
    {
        uint seq = 0;
        AgentFrame r;
        try
        {
            r = await _channel.RequestAsync(AgentMessage.RestartAsk,
                Messages.EncodeText(TextSanitizer.DisplayName(peerName), ProtocolLimits.MaxInputTextBytes),
                TimeSpan.FromSeconds(120), ct, s => seq = s).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            // İptal bildirimi burada (ct.Register değil): WaitAsync iptali eşzamanlı tamamlayıp kaydı serbest
            // bırakabildiği için kayıt geri çağrısı hiç çalışmayabilir.
            if (seq != 0)
                _channel.Notify(AgentMessage.RestartCancel, AgentCodec.EncodeU32(seq));
            throw;
        }
        // Yük: 0 = Hayır, 1 = Evet, 2 = meşgul, 3 = arayüz yok (hata avı 2; RestartConfirmation).
        if (r.Type != AgentMessage.RestartAnswer || r.Payload.Length != 1 || r.Payload[0] > (byte)RestartConfirmation.Unavailable)
            throw new AgentProtocolException("Yeniden başlatma yanıtı bekleniyordu.");
        return (RestartConfirmation)r.Payload[0];
    }

    /// <summary>S5-3: kullanıcının oturumunu kilitler.</summary>
    internal void LockWorkstation() => _channel.Notify(AgentMessage.LockWorkstation, []);

    /// <summary>Oturum başladı: ajan her monitörde her zaman üstte bandı gösterir (PLAN.md §5 kural 1).</summary>
    public void SessionStarted(SessionInfo info) => _channel.Notify(AgentMessage.SessionStarted, AgentCodec.EncodeSessionStarted(info));

    public void SessionEnded(string reason) => _channel.Notify(AgentMessage.SessionEnded, AgentCodec.EncodeSessionEnded(reason));

    private static void ExpectOk(AgentFrame r)
    {
        if (r.Type != AgentMessage.Ok)
            throw new AgentProtocolException("Ok bekleniyordu.");
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
