using System.Collections.Concurrent;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Service;

/// <summary>S4-4: arayüz ajanının (oturum açmış kullanıcı) yerel hizmetleri.</summary>
public sealed class UiAgentServices
{
    public required IClipboard Clipboard { get; init; }
    public required IConsentPrompt Consent { get; init; }
    public required ISessionIndicator Indicator { get; init; }
    /// <summary>S5-3: yeniden başlatma onayı ve kilitleme (null: onay hep "Hayır", kilit yok sayılır).</summary>
    public IHostToolsUi? Tools { get; init; }
}

/// <summary>
/// S4-4 (arayüz ajanı tarafı): kullanıcının belirteciyle çalışan süreçte onay paneli, bant ve pano. Servisten yalnızca
/// arayüz rolünün mesajlarını kabul eder (yakalama/girdi mesajı → protokol ihlali, kanal kapanır). Kanal kapanınca bant
/// kapanır, bekleyen onay istekleri iptal edilir ve <see cref="RunAsync"/> biter; süreç çıkar.
/// </summary>
public sealed class UiAgentServer : IAsyncDisposable
{
    private readonly AgentChannel _channel;
    private readonly UiAgentServices _s;
    private readonly int _pid;
    private readonly int _session;
    private readonly ConcurrentDictionary<uint, CancellationTokenSource> _consents = new();
    private int _clipboardWatch;
    private int _welcomed;
    private int _sessionShown;

    public UiAgentServer(Stream stream, UiAgentServices services, int processId, int sessionId)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(services);
        _s = services;
        _pid = processId;
        _session = sessionId;
        _channel = new AgentChannel(stream, t => t == AgentMessage.Welcome || AgentCodec.ServiceMaySend(AgentRole.Ui, t))
        {
            OnMessage = OnMessageAsync,
        };
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _s.Clipboard.TextChanged += OnLocalClipboard;
        _s.Indicator.DisconnectRequested += OnDisconnect;
        try
        {
            _channel.Notify(AgentMessage.Hello, AgentCodec.EncodeHello(_pid, _session, AgentRole.Ui));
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
            if (Interlocked.Exchange(ref _sessionShown, 0) == 1)
                CaptureAgentServer.Safe(() => _s.Indicator.Hide(Session.CloseReasons.Stopped));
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
            case AgentMessage.ClipboardSet:
                string clip = AgentCodec.DecodeText(p, ProtocolLimits.MaxClipboardBytes);
                CaptureAgentServer.Safe(() => _s.Clipboard.SetText(clip));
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
            case AgentMessage.RestartAsk:
                string peer = AgentCodec.DecodeText(p, ProtocolLimits.MaxInputTextBytes);
                _ = ConfirmRestartAsync(f, TextSanitizer.DisplayName(peer));
                break;
            case AgentMessage.LockWorkstation:
                if (p.Length != 0)
                    throw new AgentProtocolException("LockWorkstation yükü boş olmalı.");
                if (_s.Tools is { } lockTools)
                    CaptureAgentServer.Safe(lockTools.LockWorkstation);
                break;
            case AgentMessage.ConsentCancel:
            case AgentMessage.RestartCancel:
                uint seq = AgentCodec.DecodeU32(p);
                if (_consents.TryGetValue(seq, out var cts))
                {
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                }
                break;
            case AgentMessage.SessionStarted:
                var info = AgentCodec.DecodeSessionStarted(p);
                Volatile.Write(ref _sessionShown, 1);
                CaptureAgentServer.Safe(() => _s.Indicator.Show(info));
                break;
            case AgentMessage.SessionEnded:
                string reason = AgentCodec.DecodeSessionEnded(p);
                Volatile.Write(ref _sessionShown, 0);
                CaptureAgentServer.Safe(() => _s.Indicator.Hide(reason));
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

    /// <summary>S5-3: yeniden başlatma onayı (iptal: ConsentCancel ile aynı sıra tablosu). Hata/iptal = Hayır.</summary>
    private async Task ConfirmRestartAsync(AgentFrame f, string peerName)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_channel.Lifetime);
        if (!_consents.TryAdd(f.Seq, cts))
        {
            _channel.Reply(f, AgentMessage.Error, AgentCodec.EncodeError("busy"));
            return;
        }
        var answer = RestartConfirmation.Unavailable; // arayüz yok / hata: soran yok (hata avı 2)
        try
        {
            if (_s.Tools is { } tools)
                answer = await tools.ConfirmRestartAsync(peerName, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            answer = RestartConfirmation.No;
        }
        catch (Exception ex)
        {
            CoreLog.Warn("agent restart prompt failed", ex);
        }
        finally
        {
            _consents.TryRemove(f.Seq, out _);
        }
        _channel.Reply(f, AgentMessage.RestartAnswer, [(byte)answer]);
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
