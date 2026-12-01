using System.Text;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>Relay handshake akışları (docs/protocol.md §2.1–2.3).</summary>
internal static class RelayClient
{
    private static readonly byte[] RegisterContext = Encoding.ASCII.GetBytes("foxidesk-register-v1");

    /// <summary>Kontrol bağlantısı: register → challenge → proof → registered.</summary>
    public static Task<RelayControl> RegisterAsync(RelayEndpoint ep, IDeviceIdentity identity, Timings t, CancellationToken ct) =>
        WithTimeoutAsync(t.RelayHandshakeTimeout, async token =>
        {
            var conn = await RelayConnection.OpenAsync(ep, token).ConfigureAwait(false);
            try
            {
                await conn.WriteLineAsync(new RelayLine
                {
                    T = "register",
                    V = ProtocolLimits.Version,
                    Pub = Convert.ToBase64String(identity.SubjectPublicKeyInfo),
                }, token).ConfigureAwait(false);

                var challenge = await conn.ReadLineAsync(token).ConfigureAwait(false);
                if (challenge.T != "challenge" || !TryBase64(challenge.N, 32, out var nonce))
                    throw new RelayException("io", "Relay'den beklenmeyen yanıt (challenge).");

                byte[] signed = [.. RegisterContext, .. nonce, .. conn.PinRaw];
                await conn.WriteLineAsync(new RelayLine
                {
                    T = "proof",
                    Sig = Convert.ToBase64String(identity.Sign(signed)),
                }, token).ConfigureAwait(false);

                var registered = await conn.ReadLineAsync(token).ConfigureAwait(false);
                if (registered.T != "registered" || !IsValidId(registered.Id))
                    throw new RelayException("io", "Relay'den beklenmeyen yanıt (registered).");
                return new RelayControl(conn, registered.Id!, t);
            }
            catch
            {
                await conn.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }, ct);

    /// <summary>Host veri bağlantısı: join → paired. Dönen akış artık ham bayt taşır.</summary>
    public static Task<Stream> JoinAsync(RelayEndpoint ep, string sid, Timings t, CancellationToken ct) =>
        WithTimeoutAsync(t.RelayHandshakeTimeout, token =>
            PairAsync(ep, new RelayLine { T = "join", V = ProtocolLimits.Version, Sid = sid }, token), ct);

    /// <summary>Viewer bağlantısı: connect → (host join edene kadar) paired.</summary>
    public static Task<Stream> ConnectAsync(RelayEndpoint ep, string targetId, Timings t, CancellationToken ct) =>
        WithTimeoutAsync(t.ViewerPairTimeout, token =>
            PairAsync(ep, new RelayLine { T = "connect", V = ProtocolLimits.Version, Id = targetId }, token), ct);

    private static async Task<Stream> PairAsync(RelayEndpoint ep, RelayLine first, CancellationToken ct)
    {
        var conn = await RelayConnection.OpenAsync(ep, ct).ConfigureAwait(false);
        try
        {
            await conn.WriteLineAsync(first, ct).ConfigureAwait(false);
            var reply = await conn.ReadLineAsync(ct).ConfigureAwait(false);
            if (reply.T != "paired")
                throw new RelayException("io", "Relay'den beklenmeyen yanıt (paired).");
            return conn.Detach();
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>9 haneli ID, ilk hane 1–9.</summary>
    public static bool IsValidId(string? id) =>
        id is { Length: 9 } && id[0] is >= '1' and <= '9' && id.All(char.IsAsciiDigit);

    /// <summary>32 küçük harf hex.</summary>
    public static bool IsValidSid(string? sid) =>
        sid is { Length: 32 } && sid.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static bool TryBase64(string? s, int expectedLength, out byte[] bytes)
    {
        bytes = [];
        if (s is null || s.Length > 128)
            return false;
        try { bytes = Convert.FromBase64String(s); }
        catch (FormatException) { return false; }
        return bytes.Length == expectedLength;
    }

    /// <summary>
    /// İşlemi zaman aşımıyla çalıştırır. Zaman aşımı TCP bağlantısı kurulmadan dolarsa RelayException("unreachable"),
    /// kurulduktan sonra (relay yanıt vermedi) "timeout" olur; G/Ç hataları "io".
    /// </summary>
    private static async Task<T> WithTimeoutAsync<T>(TimeSpan timeout, Func<CancellationToken, Task<T>> op, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await op(cts.Token).ConfigureAwait(false);
        }
        catch (RelayConnectCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RelayException(RelayErrorCodes.Unreachable, "Relay'e ulaşılamadı (TCP bağlantısı kurulamadı).");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RelayException(RelayErrorCodes.Timeout, "Relay yanıt vermedi.");
        }
        catch (IOException)
        {
            throw new RelayException("io", "Relay bağlantısı koptu.");
        }
    }
}

/// <summary>Kayıtlı host kontrol bağlantısı: ping/pong ve incoming bildirimleri.</summary>
internal sealed class RelayControl(RelayConnection conn, string id, Timings timings) : IAsyncDisposable
{
    private long _lastReceived = Environment.TickCount64;

    public string Id { get; } = id;

    /// <summary>Bağlantı kopana kadar çalışır; her zaman bir istisna ile biter (iptal dahil).</summary>
    public async Task RunAsync(Action<string> onIncoming, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reader = ReadLoopAsync(onIncoming, cts.Token);
        var pinger = PingLoopAsync(cts.Token);
        var first = await Task.WhenAny(reader, pinger).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        await conn.DisposeAsync().ConfigureAwait(false);
        try { await Task.WhenAll(reader, pinger).ConfigureAwait(false); }
        catch (Exception) when (first.IsFaulted || first.IsCanceled) { /* ilk hatayı aşağıda bildir */ }
        await first.ConfigureAwait(false);
        throw new RelayException("io", "Relay kontrol bağlantısı kapandı.");
    }

    private async Task ReadLoopAsync(Action<string> onIncoming, CancellationToken ct)
    {
        while (true)
        {
            var line = await conn.ReadLineAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref _lastReceived, Environment.TickCount64);
            switch (line.T)
            {
                case "pong":
                    break;
                case "incoming":
                    if (!RelayClient.IsValidSid(line.Sid))
                        throw new RelayException("io", "Relay'den geçersiz sid.");
                    try { onIncoming(line.Sid!); }
                    catch (Exception ex) { CoreLog.Warn("incoming handler failed", ex); }
                    break;
                default:
                    // İleriye dönük uyumluluk: bilinmeyen satır türleri yok sayılır.
                    break;
            }
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        var period = timings.RelayPingInterval < timings.RelaySilenceTimeout / 3
            ? timings.RelayPingInterval
            : timings.RelaySilenceTimeout / 3;
        using var timer = new PeriodicTimer(period);
        long lastPing = Environment.TickCount64;
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref _lastReceived) > (long)timings.RelaySilenceTimeout.TotalMilliseconds)
                throw new RelayException("timeout", "Relay kontrol bağlantısı yanıt vermiyor.");
            if (now - lastPing >= (long)timings.RelayPingInterval.TotalMilliseconds - 5)
            {
                lastPing = now;
                await conn.WriteLineAsync(new RelayLine { T = "ping" }, ct).ConfigureAwait(false);
            }
        }
    }

    public ValueTask DisposeAsync() => conn.DisposeAsync();
}
