using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>S5-3: oturum araçları (docs/protocol.md §4.4) — viewer tarafı.</summary>
public sealed partial class ViewerSession
{
    private volatile HostToolsInfo? _hostTools;
    private volatile QualityState? _qualityState;
    private TaskCompletionSource<RemoteSystemInfo>? _sysInfoWait;
    private TaskCompletionSource<RestartResult>? _restartWait;
    private readonly Lock _toolsLock = new();
    private long _bytesReceived;
    private volatile bool _restartAccepted;

    /// <summary>Host'un onaydan sonra bildirdiği araçlar; eski host veya henüz gelmediyse null.</summary>
    public HostToolsInfo? HostTools => _hostTools;

    /// <summary>Host'un son bildirdiği hız/kalite durumu (tercih değişince gelir); yoksa null.</summary>
    public QualityState? HostQuality => _qualityState;

    /// <summary>Oturumda alınan toplam çerçeve baytı (bit hızı göstergesi için; içerik değil, yalnızca sayı).</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>Host yeniden başlatmayı kabul etti (oturum birazdan "restart" nedeniyle kapanır).</summary>
    public bool RestartAccepted => _restartAccepted;

    /// <summary>TOOLS_INFO geldi (okuma iş parçacığından).</summary>
    public event Action<HostToolsInfo>? HostToolsReceived;

    /// <summary>QUALITY_STATE geldi (okuma iş parçacığından).</summary>
    public event Action<QualityState>? QualityStateReceived;

    /// <summary>
    /// Sistem bilgisini ister (SYSINFO_REQ). Yanıt gelmezse (eski host, oturum kapandı) <paramref name="timeout"/> sonunda
    /// null döner; istisna fırlatmaz (iptal hariç).
    /// </summary>
    public async Task<RemoteSystemInfo?> RequestSystemInfoAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (!Allowed(_ => true))
            return null;
        TaskCompletionSource<RemoteSystemInfo> wait;
        lock (_toolsLock)
            wait = _sysInfoWait ??= new TaskCompletionSource<RemoteSystemInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendAsync(MessageType.SysInfoRequest, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        try
        {
            return await wait.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // oturum kapandı
        }
        finally
        {
            lock (_toolsLock)
            {
                if (_sysInfoWait == wait)
                    _sysInfoWait = null;
            }
        }
    }

    /// <summary>Hız/kalite tercihini gönderir (QUALITY_PREF). Görüntü izni gerekir.</summary>
    public ValueTask SetQualityAsync(QualityPreset preset) =>
        Allowed(p => p.View) ? SendAsync(MessageType.QualityPref, ToolMessages.EncodeQualityPref(preset)) : ValueTask.CompletedTask;

    /// <summary>Uzaktan kilitleme (LOCK_REQ; Win+L karşılığı). Kontrol izni gerekir; host da ayrıca denetler.</summary>
    public ValueTask LockAsync() =>
        Allowed(p => p.Control) ? SendAsync(MessageType.LockRequest, ReadOnlyMemory<byte>.Empty) : ValueTask.CompletedTask;

    /// <summary>
    /// Uzaktan yeniden başlatma ister (RESTART_REQ) ve sonucu bekler. Onaylı oturumda host kullanıcısı onaylamalıdır
    /// (en fazla ~60 sn). Kontrol izni yoksa ağa bir şey gitmez (<see cref="RestartReasons.NoPermission"/>).
    /// </summary>
    public async Task<RestartResult> RequestRestartAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (!Allowed(p => p.Control))
            return new RestartResult(false, _closing ? RestartReasons.ConnectionLost : RestartReasons.NoPermission);
        TaskCompletionSource<RestartResult> wait;
        lock (_toolsLock)
        {
            if (_restartWait is not null)
                return new RestartResult(false, RestartReasons.Busy);
            wait = _restartWait = new TaskCompletionSource<RestartResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            await SendAsync(MessageType.RestartRequest, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
            return await wait.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new RestartResult(false, RestartReasons.Timeout);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new RestartResult(false, RestartReasons.ConnectionLost);
        }
        finally
        {
            lock (_toolsLock)
            {
                if (_restartWait == wait)
                    _restartWait = null;
            }
        }
    }

    private void CountReceived(int bytes) => Interlocked.Add(ref _bytesReceived, bytes);

    /// <summary>Okuma döngüsünden: 0x70–0x7C aralığındaki mesaj (onaydan sonra).</summary>
    private void HandleToolMessage(Frame f)
    {
        RequireAccepted();
        var p = f.Payload;
        switch (f.Type)
        {
            case MessageType.ToolsInfo:
                var info = ToolMessages.DecodeToolsInfo(p);
                _hostTools = info;
                CoreLog.Raise(HostToolsReceived, info, nameof(HostToolsReceived));
                break;
            case MessageType.SysInfo:
                var si = ToolMessages.DecodeSysInfo(p);
                lock (_toolsLock)
                    _sysInfoWait?.TrySetResult(si); // istenmemiş yanıt yok sayılır
                break;
            case MessageType.QualityState:
                var qs = ToolMessages.DecodeQualityState(p);
                _qualityState = qs;
                CoreLog.Raise(QualityStateReceived, qs, nameof(QualityStateReceived));
                break;
            case MessageType.RestartResult:
                var rr = ToolMessages.DecodeRestartResult(p);
                lock (_toolsLock)
                {
                    if (_restartWait is { } w)
                    {
                        if (rr.Ok)
                            _restartAccepted = true;
                        w.TrySetResult(rr);
                    }
                }
                break;
            case MessageType.SysInfoRequest:
            case MessageType.QualityPref:
            case MessageType.RestartRequest:
            case MessageType.LockRequest:
                throw new ProtocolException("Host'tan beklenmeyen araç mesajı.");
            default:
                break;
        }
    }

    /// <summary>Oturum kapanınca bekleyen araç istekleri iptal edilir.</summary>
    private void FailToolWaits()
    {
        lock (_toolsLock)
        {
            _sysInfoWait?.TrySetCanceled();
            _restartWait?.TrySetResult(new RestartResult(false, RestartReasons.ConnectionLost));
        }
    }
}
