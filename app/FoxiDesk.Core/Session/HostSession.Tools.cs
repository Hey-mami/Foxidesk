using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

/// <summary>
/// S5-3: oturum araçları (docs/protocol.md §4.5) — host tarafı. Yalnızca onaylı oturumda (CONSENT sonrası) yanıt verilir;
/// onaydan önce gelen istekler yok sayılır. Uzun işler (sistem bilgisi toplama, yeniden başlatma onayı) okuma
/// döngüsünü bekletmez: ayrı görevde çalışır (okuma döngüsü durursa PING'ler işlenmez ve oturum düşer).
/// Yeniden başlatma ayrı bir onaydır: onaylı oturumda host kullanıcısına her seferinde sorulur (varsayılan Hayır);
/// katılımsız oturumda yalnızca makine sahibi servis ayarında izin verdiyse. Hepsi denetim kaydına yazılır.
/// </summary>
internal sealed partial class HostSession
{
    private volatile IReadOnlyList<MonitorInfo> _toolsMonitors = [];
    private long _lastSysInfoTicks = long.MinValue / 2;
    private long _lastLockTicks = long.MinValue / 2;
    private int _sysInfoBusy;
    private int _restartBusy;

    /// <summary>S5-3: oturum araçları (null: araç mesajları yok sayılır, TOOLS_INFO gönderilmez — eski davranış).</summary>
    public IHostSessionTools? Tools { get; init; }

    /// <summary>Yeniden başlatma için host kullanıcısının yanıt süresi (varsayılan 60 sn; sonra "timeout").</summary>
    internal TimeSpan RestartConfirmTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Yeniden başlatma onaylandıktan sonra RESTART_RESULT'ın viewer'a ulaşması için bekleme.</summary>
    internal TimeSpan RestartFlushDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Sistem bilgisi en fazla bu aralıkla toplanır (daha sık istekler yok sayılır).</summary>
    internal static readonly TimeSpan SysInfoMinInterval = TimeSpan.FromSeconds(2);

    /// <summary>CONSENT kabulünden hemen sonra: hangi araçların kullanılabildiğini ve WoL için MAC'i bildirir.</summary>
    private async Task SendToolsInfoAsync(Permissions perms, CancellationToken ct)
    {
        if (Tools is not { } tools)
            return;
        HostToolsInfo info;
        try
        {
            info = await Task.Run(() => new HostToolsInfo(
                CanRestart: perms.Control && Policy.RemoteRestartAllowed && tools.CanRestart && (!_unattendedGranted || tools.UnattendedRestartAllowed),
                CanLock: perms.Control && tools.CanLock,
                SystemInfo: true,
                MacAddress: tools.GetMacAddress()), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            CoreLog.Warn("session tools info failed", ex);
            info = new HostToolsInfo(false, false, true, null);
        }
        await _conn.SendAsync(MessageType.ToolsInfo, ToolMessages.EncodeToolsInfo(info), ct).ConfigureAwait(false);
    }

    /// <summary>Okuma döngüsünden: 0x70–0x7C aralığındaki mesaj. Engellemez.</summary>
    private void HandleToolMessage(Frame f)
    {
        var perms = _perms; // onaydan önce null
        var p = f.Payload;
        switch (f.Type)
        {
            case MessageType.SysInfoRequest:
                Messages.DecodeEmpty(p);
                if (perms is not null && Tools is not null)
                    StartSysInfo();
                break;
            case MessageType.QualityPref:
                var preset = ToolMessages.DecodeQualityPref(p);
                if (perms?.View == true)
                    ApplyQualityPreset(preset);
                break;
            case MessageType.RestartRequest:
                Messages.DecodeEmpty(p);
                if (perms is not null)
                    StartRestart(perms);
                break;
            case MessageType.LockRequest:
                Messages.DecodeEmpty(p);
                HandleLock(perms);
                break;
            case MessageType.ToolsInfo:
            case MessageType.SysInfo:
            case MessageType.QualityState:
            case MessageType.RestartResult:
                throw new ProtocolException("Viewer'dan beklenmeyen araç mesajı.");
            default:
                break; // aralıktaki bilinmeyen kodlar yok sayılır
        }
    }

    // ── Sistem bilgisi ───────────────────────────────────────────────────────
    private void StartSysInfo()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastSysInfoTicks) < (long)SysInfoMinInterval.TotalMilliseconds)
            return;
        if (Interlocked.Exchange(ref _sysInfoBusy, 1) != 0)
            return;
        Interlocked.Exchange(ref _lastSysInfoTicks, now);
        var ct = _cts.Token;
        var tools = Tools!;
        _ = Task.Run(async () =>
        {
            try
            {
                var info = tools.GetSystemInfo(_toolsMonitors);
                Audit("sysinfo");
                await _conn.SendAsync(MessageType.SysInfo, ToolMessages.EncodeSysInfo(info), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                CoreLog.Warn("system info failed", ex);
            }
            finally
            {
                Volatile.Write(ref _sysInfoBusy, 0);
            }
        }, CancellationToken.None);
    }

    // ── Hız/kalite ───────────────────────────────────────────────────────────
    private void ApplyQualityPreset(QualityPreset preset)
    {
        _adaptive.SetPreset(preset);
        var state = new QualityState(_adaptive.Preset, _adaptive.Fps, _adaptive.BitrateBps, _adaptive.JpegQuality);
        _ = SendQuietlyAsync(MessageType.QualityState, ToolMessages.EncodeQualityState(state));
    }

    // ── Kilitleme ────────────────────────────────────────────────────────────
    private void HandleLock(Permissions? perms)
    {
        if (perms?.Control != true || Tools is not { CanLock: true } tools)
            return; // izinsiz/desteklenmeyen: girdi gibi yok sayılır
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastLockTicks) < 1000)
            return;
        Interlocked.Exchange(ref _lastLockTicks, now);
        Audit("lock");
        _ = Task.Run(() => Inject(tools.LockWorkstation), CancellationToken.None);
    }

    // ── Yeniden başlatma ─────────────────────────────────────────────────────
    private void StartRestart(Permissions perms)
    {
        if (Interlocked.Exchange(ref _restartBusy, 1) != 0)
        {
            _ = SendQuietlyAsync(MessageType.RestartResult, ToolMessages.EncodeRestartResult(new RestartResult(false, RestartReasons.Busy)));
            return;
        }
        _ = Task.Run(() => RestartAsync(perms, _cts.Token), CancellationToken.None);
    }

    private async Task RestartAsync(Permissions perms, CancellationToken ct)
    {
        bool restarting = false;
        try
        {
            string? deny = await DecideRestartAsync(perms, ct).ConfigureAwait(false);
            if (deny is not null)
            {
                Audit("restart_denied", detail: deny);
                // Yanıttan ÖNCE serbest bırak: viewer yanıtı alır almaz yeniden isteyebilir (yoksa yarış → "busy").
                Volatile.Write(ref _restartBusy, 0);
                await _conn.SendAsync(MessageType.RestartResult, ToolMessages.EncodeRestartResult(new RestartResult(false, deny)), ct).ConfigureAwait(false);
                return;
            }
            Audit("restart", detail: _unattendedGranted ? "unattended" : "confirmed");
            await _conn.SendAsync(MessageType.RestartResult, ToolMessages.EncodeRestartResult(new RestartResult(true, null)), ct).ConfigureAwait(false);
            await Task.Delay(RestartFlushDelay, ct).ConfigureAwait(false);
            try
            {
                Tools!.Restart();
                restarting = true;
            }
            catch (Exception ex)
            {
                CoreLog.Warn("restart failed", ex);
                Audit("error", detail: "restart");
                Volatile.Write(ref _restartBusy, 0);
                await _conn.SendAsync(MessageType.RestartResult, ToolMessages.EncodeRestartResult(new RestartResult(false, RestartReasons.Error)), ct).ConfigureAwait(false);
                return;
            }
            RequestClose(SessionToolReasons.Restart);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            CoreLog.Warn("restart request failed", ex);
        }
        finally
        {
            if (!restarting)
                Volatile.Write(ref _restartBusy, 0);
        }
    }

    /// <summary>null = izin verildi; aksi hâlde <see cref="RestartReasons"/> kodu.</summary>
    private async Task<string?> DecideRestartAsync(Permissions perms, CancellationToken ct)
    {
        var tools = Tools;
        if (tools is null || !SafeGet(() => tools.CanRestart))
            return RestartReasons.Unavailable;
        if (!perms.Control || !Policy.RemoteRestartAllowed) // S6-2: ilke yasaklıyorsa kullanıcıya sorulmaz bile
            return RestartReasons.NoPermission;
        if (_unattendedGranted)
        {
            // Katılımsız oturum: kimse sorulmaz; yalnızca makine sahibinin servis ayarı izin veriyorsa.
            return SafeGet(() => tools.UnattendedRestartAllowed) ? null : RestartReasons.NoPermission;
        }

        Audit("restart_request");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RestartConfirmTimeout);
        try
        {
            var answer = await tools.ConfirmRestartAsync(_peerName, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            return answer switch // hata avı 2: meşgul / arayüz yok "rejected" diye bildirilmez
            {
                RestartConfirmation.Yes => null,
                RestartConfirmation.Busy => RestartReasons.Busy,
                RestartConfirmation.Unavailable => RestartReasons.Unavailable,
                _ => RestartReasons.Rejected,
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return RestartReasons.Timeout;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CoreLog.Warn("restart confirmation failed", ex);
            return RestartReasons.Unavailable;
        }
    }

    private static bool SafeGet(Func<bool> f)
    {
        try { return f(); }
        catch (Exception ex)
        {
            CoreLog.Warn("session tools check failed", ex);
            return false;
        }
    }

    private async Task SendQuietlyAsync(MessageType type, byte[] payload)
    {
        try
        {
            await _conn.SendAsync(type, payload, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }
}
