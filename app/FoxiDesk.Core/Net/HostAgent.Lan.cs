using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;

namespace FoxiDesk.Core.Net;

/// <summary>
/// HostAgent'ın yerel ağ (sunucusuz) taşıması (docs/protocol.md §5). Kabul edilen TCP soketi doğrudan iç TLS'in
/// sunucu tarafına verilir; TLS kurulunca relay modundaki oturum yolu (oturum sınırı, "busy", oturum başına onay) aynen kullanılır.
/// Sınırlar: TLS el sıkışması zaman aşımı, en fazla 4 eşzamanlı el sıkışması, IP başına dakikada 10 bağlantı.
/// </summary>
public sealed partial class HostAgent
{
    private readonly LanHostOptions? _lan;
    private readonly Dictionary<IPAddress, (long WindowStart, int Count)> _lanRate = [];
    private readonly HashSet<Task> _lanHandshakes = [];
    private int _lanPending;
    private int? _lanPort;

    /// <summary>IP başına dakikada en fazla bu kadar yeni TCP bağlantısı (aşan sessizce kapatılır).</summary>
    internal int LanRateLimitPerMinute { get; init; } = 10;
    /// <summary>Aynı anda en fazla bu kadar TLS el sıkışması (aşan sessizce kapatılır).</summary>
    internal int LanMaxPendingHandshakes { get; init; } = 4;

    /// <summary>Test kancası: şu an kabul edilmiş, TLS el sıkışması süren bağlantı sayısı.</summary>
    internal int LanPendingHandshakes
    {
        get { lock (_lock) return _lanPending; }
    }

    /// <summary>Yerel ağ modunda dinlenen TCP portu (dinlemiyorsa veya relay modunda null).</summary>
    public int? LanPort
    {
        get { lock (_lock) return _lanPort; }
    }

    /// <summary>Yerel ağ modunda mı (<see cref="HostAgent(LanHostOptions, IDeviceIdentity, Platform.IHostPlatform, IAuditLog)"/>).</summary>
    public bool IsLanMode => _lan is not null;

    private async Task RunLanCoreAsync(CancellationToken ct)
    {
        var lan = _lan!;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        var token = cts.Token;
        UpdateStatus();
        CoreLog.Raise(IdAssigned, _id!, nameof(IdAssigned));
        _serverContext ??= SecureChannel.CreateServerContext(_identity);
        int attempt = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                TcpListener? listener = null;
                try
                {
                    listener = BindLanListener(lan);
                    attempt = 0;
                    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    lock (_lock)
                    {
                        _lanPort = port;
                        _registered = true;
                        _everRegistered = true;
                        _lastError = null;
                        _lastRaisedCode = null;
                    }
                    UpdateStatus();
                    await AcceptLoopAsync(listener, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (SocketException ex) when (listener is null && ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                {
                    ReportRegisterError(LanErrorCodes.PortInUse, "Yerel ağ portları kullanımda.");
                    CoreLog.Warn("lan listen failed: " + LanErrorCodes.PortInUse, ex);
                }
                catch (Exception ex)
                {
                    ReportRegisterError(LanErrorCodes.Listen, ex.GetType().Name);
                    CoreLog.Warn("lan listener failed", ex);
                }
                finally
                {
                    listener?.Stop();
                    lock (_lock)
                    {
                        _registered = false;
                        _lanPort = null;
                    }
                    UpdateStatus();
                }

                await Task.Delay(BackoffDelay(attempt++), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // normal durdurma
        }
        finally
        {
            Task[] pending;
            lock (_lock)
                pending = [.. _lanHandshakes];
            try { await Task.WhenAll(pending).ConfigureAwait(false); }
            catch (Exception ex) { CoreLog.Warn("lan handshake task failed", ex); }
            await StopSessionsAsync().ConfigureAwait(false);
            lock (_lock)
                _running = false;
            UpdateStatus();
        }
    }

    /// <summary>Port, Port+1 … sırayla dener; hepsi doluysa son SocketException fırlar.</summary>
    private static TcpListener BindLanListener(LanHostOptions lan)
    {
        var address = lan.BindAddress ?? IPAddress.Any;
        int attempts = lan.Port == 0 ? 1 : lan.PortAttempts;
        SocketException? last = null;
        for (int i = 0; i < attempts; i++)
        {
            int port = lan.Port == 0 ? 0 : lan.Port + i;
            if (port > 65535)
                break;
            var l = new TcpListener(address, port);
            // Windows: başka bir sürecin aynı portu (SO_REUSEADDR ile) ele geçirmesini engelle.
            if (OperatingSystem.IsWindows())
                l.ExclusiveAddressUse = true;
            try
            {
                l.Start(backlog: 16);
                return l;
            }
            catch (SocketException ex)
            {
                l.Stop();
                last = ex;
                if (ex.SocketErrorCode is not (SocketError.AddressAlreadyInUse or SocketError.AccessDenied))
                    throw;
            }
        }
        throw last ?? new SocketException((int)SocketError.AddressAlreadyInUse);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        int consecutiveErrors = 0;
        while (true)
        {
            Socket socket;
            try
            {
                socket = await listener.AcceptSocketAsync(token).ConfigureAwait(false);
                consecutiveErrors = 0;
            }
            catch (SocketException ex) when (++consecutiveErrors < 20)
            {
                // Ör. ConnectionReset: istemci kabulden önce vazgeçti. Dinleyici çalışmayı sürdürür.
                CoreLog.Warn("lan accept failed", ex);
                await Task.Delay(50, token).ConfigureAwait(false);
                continue;
            }
            OnLanAccepted(socket, token);
        }
    }

    private void OnLanAccepted(Socket socket, CancellationToken token)
    {
        var remote = (socket.RemoteEndPoint as IPEndPoint)?.Address;
        if (remote is null || !TryAdmitLan(remote))
        {
            // Hız sınırı / eşzamanlılık: TLS'ten önce sessizce kapat (saldırgana ucuz cevap).
            socket.Dispose();
            return;
        }
        socket.NoDelay = true;
        lock (_lock)
        {
            var t = Task.Run(() => LanHandshakeAsync(socket, token), CancellationToken.None);
            _lanHandshakes.Add(t);
            _ = t.ContinueWith(done =>
            {
                lock (_lock)
                    _lanHandshakes.Remove(done);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>IP başına hız sınırı + eşzamanlı el sıkışması sınırı. true ise bekleyen sayaç artırılmıştır.</summary>
    private bool TryAdmitLan(IPAddress remote)
    {
        if (remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_lanRate.Count > 256)
            {
                foreach (var stale in _lanRate.Where(kv => now - kv.Value.WindowStart >= 60_000).Select(kv => kv.Key).ToList())
                    _lanRate.Remove(stale);
                if (_lanRate.Count > 256)
                    return false; // çok sayıda farklı kaynak: yeni gelenleri reddet (bellek sınırı)
            }
            (long WindowStart, int Count) entry =
                _lanRate.TryGetValue(remote, out var e) && now - e.WindowStart < 60_000 ? e : (now, 0);
            if (entry.Count >= LanRateLimitPerMinute)
            {
                if (entry.Count == LanRateLimitPerMinute)
                    CoreLog.Warn("lan incoming rejected: rate_limited"); // pencere başına bir kez (log taşmasın)
                _lanRate[remote] = (entry.WindowStart, LanRateLimitPerMinute + 1);
                return false;
            }
            if (_lanPending >= LanMaxPendingHandshakes)
            {
                CoreLog.Warn("lan incoming rejected: too_many_pending");
                return false;
            }
            _lanRate[remote] = (entry.WindowStart, entry.Count + 1);
            _lanPending++;
            return true;
        }
    }

    private async Task LanHandshakeAsync(Socket socket, CancellationToken token)
    {
        var stream = new NetworkStream(socket, ownsSocket: true);
        SecureChannelResult? channel = null;
        try
        {
            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            tlsCts.CancelAfter(Timings.TlsHandshakeTimeout);
            channel = await SecureChannel.AuthenticateAsHostAsync(stream, _identity, _serverContext!, tlsCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            string code = ex is RelayException re ? re.Code : ex is OperationCanceledException ? "timeout" : "error";
            CoreLog.Warn("lan incoming handshake failed: " + code, ex);
        }
        finally
        {
            lock (_lock)
                _lanPending--;
        }

        if (channel is null)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            return;
        }
        string sid = "lan-" + Hex.Lower(RandomNumberGenerator.GetBytes(8));
        if (!OnIncoming(sid, token, channel))
            await channel.Stream.DisposeAsync().ConfigureAwait(false);
    }
}
