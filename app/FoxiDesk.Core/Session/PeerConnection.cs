using System.Net.Security;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

/// <summary>Oturum kapanma nedenleri (Closed / SessionEnded olaylarında görünür).</summary>
internal static class CloseReasons
{
    /// <summary>Yerel kullanıcı kapattı (CLOSE yükünde de bu gönderilir).</summary>
    public const string User = "user";
    public const string Timeout = "timeout";
    public const string ConnectionLost = "connection_lost";
    public const string Protocol = "protocol";
    public const string Error = "error";
    public const string Rejected = "rejected";
    public const string Busy = "busy";
    public const string Unsupported = "unsupported";
    /// <summary>Host ajanı durduruldu.</summary>
    public const string Stopped = "stopped";
    /// <summary>S4-2: katılımsız erişim reddedildi (kapalı, cihaz izinli değil, şifre yanlış veya kilitli — ayrım yapılmaz).</summary>
    public const string UnattendedDenied = "unattended_denied";
    /// <summary>S6-3 (yalnızca viewer, yerel): Windows hesabıyla Kerberos belirteci üretilemedi veya host'u doğrulayamadı.</summary>
    public const string DomainAuthFailed = "domain_auth_failed";
    /// <summary>
    /// Hata avı 2 (yalnızca viewer, yerel): host'un istediği Kerberos hizmet adı bağlanılan adla eşleşmiyor veya bu cihaz
    /// için sabitlenenden farklı; bilet üretilmedi.
    /// </summary>
    public const string DomainSpnMismatch = "domain_spn_mismatch";

    /// <summary>Taşıma hatası nedeni (connection_lost/timeout), karşı tarafın açıkça bildirdiği nedene yenilir.</summary>
    public static string PreferPeer(string local, string? peer) =>
        peer is not null && local is ConnectionLost or Timeout ? peer : local;
}

/// <summary>Sessizlik (30 sn çerçeve yok) nedeniyle kapanma.</summary>
internal sealed class SilenceTimeoutException() : TimeoutException("Karşı taraf yanıt vermiyor.");

/// <summary>
/// İç TLS üzerindeki çerçeveli bağlantı: tek okuyucu, çok yazıcı, PING/PONG, sessizlik denetimi,
/// yazma zaman aşımı ve nazik kapatma (CLOSE → TLS close_notify → karşı tarafın kapatmasını bekle).
/// </summary>
internal sealed class PeerConnection : IAsyncDisposable
{
    private readonly FrameStream _frames;
    private readonly Timings _t;
    private readonly CancellationTokenSource _lifetime = new();
    private long _lastReceived = Environment.TickCount64;
    private int _closeSent;
    private int _disposed;

    public PeerConnection(SslStream stream, Timings timings)
    {
        _frames = new FrameStream(stream);
        _t = timings;
    }

    /// <summary>Bağlantı kapatılınca iptal edilir.</summary>
    public CancellationToken Lifetime => _lifetime.Token;

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Faz 7: bizim PING'lerimizin RTT ölçümü (PONG gelince güncellenir).</summary>
    public RttTracker Rtt { get; } = new();

    /// <summary>Faz 7: bir RTT ölçüldüğünde (okuma iş parçacığından) çağrılır.</summary>
    public Action<TimeSpan>? RoundTripMeasured { get; set; }

    /// <summary>Bir çerçeve okur (EOF → null). Her başarılı okuma sessizlik sayacını sıfırlar.</summary>
    public async ValueTask<Frame?> ReadAsync(CancellationToken ct)
    {
        var f = await _frames.ReadAsync(ct).ConfigureAwait(false);
        if (f is not null)
            Volatile.Write(ref _lastReceived, Environment.TickCount64);
        return f;
    }

    /// <summary>Belirli bir süre içinde tek çerçeve okur (HELLO gibi). Süre dolarsa <see cref="TimeoutException"/>.</summary>
    public async ValueTask<Frame> ReadWithTimeoutAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        cts.CancelAfter(timeout);
        try
        {
            return await ReadAsync(cts.Token).ConfigureAwait(false)
                ?? throw new EndOfStreamException("Bağlantı kapandı.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Karşı taraf zamanında yanıt vermedi.");
        }
    }

    /// <summary>
    /// Çerçeve gönderir; <see cref="Timings.WriteTimeout"/> içinde bitmezse bağlantı bozuk sayılır.
    /// <paramref name="ct"/> iptal edilirse henüz başlamamış çerçeve gönderilmez; başlamış bir çerçeveye ise
    /// bitmesi için <see cref="Timings.LingerTimeout"/> kadar süre tanınır. (Yarım kalan bir çerçeve akışı bozar,
    /// ardından CLOSE gönderilemez ve karşı taraf kapanış nedenini "connection_lost" görür.)
    /// </summary>
    public ValueTask SendAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct = default) =>
        SendCoreAsync(type, payload, lowPriority: false, ct);

    /// <summary>Düşük öncelikli gönderim (FILE_CHUNK): bekleyen normal mesajlara yol verir (<see cref="FrameStream.WriteLowPriorityAsync"/>).</summary>
    public ValueTask SendLowPriorityAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct = default) =>
        SendCoreAsync(type, payload, lowPriority: true, ct);

    private async ValueTask SendCoreAsync(MessageType type, ReadOnlyMemory<byte> payload, bool lowPriority, CancellationToken ct)
    {
        using var io = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        io.CancelAfter(_t.WriteTimeout);
        var grace = _t.LingerTimeout < _t.WriteTimeout ? _t.LingerTimeout : _t.WriteTimeout;
        using var reg = ct.UnsafeRegister(static s =>
        {
            var (src, g) = ((CancellationTokenSource, TimeSpan))s!;
            try { src.CancelAfter(g); }
            catch (ObjectDisposedException) { }
        }, (io, grace));
        if (lowPriority)
            await _frames.WriteLowPriorityAsync(type, payload, ct, io.Token).ConfigureAwait(false);
        else
            await _frames.WriteAsync(type, payload, ct, io.Token).ConfigureAwait(false);
    }

    /// <summary>PING/PONG çerçevelerini işler. İşlendiyse true döner.</summary>
    public async ValueTask<bool> HandleKeepAliveAsync(Frame f)
    {
        switch (f.Type)
        {
            case MessageType.Ping:
                ulong v = Messages.DecodeU64(f.Payload);
                await SendAsync(MessageType.Pong, Messages.EncodeU64(v)).ConfigureAwait(false);
                return true;
            case MessageType.Pong:
                if (Rtt.TryOnPong(Messages.DecodeU64(f.Payload), out var rtt))
                    CoreLog.Raise(RoundTripMeasured, rtt, nameof(RoundTripMeasured));
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Her <see cref="Timings.PingInterval"/>'da (veya daha sık: <paramref name="interval"/>, RTT ölçümü için)
    /// PING gönderir; <see cref="Timings.SilenceTimeout"/> boyunca çerçeve gelmezse <see cref="SilenceTimeoutException"/> fırlatır.
    /// </summary>
    public async Task PingLoopAsync(CancellationToken ct, TimeSpan? interval = null)
    {
        Volatile.Write(ref _lastReceived, Environment.TickCount64);
        var pingInterval = interval is { } iv && iv > TimeSpan.Zero && iv < _t.PingInterval ? iv : _t.PingInterval;
        var tick = pingInterval < _t.SilenceTimeout / 3 ? pingInterval : _t.SilenceTimeout / 3;
        using var timer = new PeriodicTimer(tick);
        long lastPing = 0;
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref _lastReceived) > (long)_t.SilenceTimeout.TotalMilliseconds)
                throw new SilenceTimeoutException();
            if (now - lastPing >= (long)pingInterval.TotalMilliseconds - 5)
            {
                lastPing = now;
                ulong stamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Rtt.OnPingSent(stamp);
                await SendAsync(MessageType.Ping, Messages.EncodeU64(stamp), ct)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Nazik kapatma: (gerekirse) CLOSE gönderir, TLS close_notify yollar, <paramref name="reader"/>'ın
    /// karşı tarafın kapatmasıyla bitmesini <see cref="Timings.LingerTimeout"/> kadar bekler, sonra kapatır.
    /// Okuyucu, kapanış sırasında gelen çerçeveleri atmalıdır. Hiçbir istisna fırlatmaz.
    /// </summary>
    public async Task CloseAsync(string? closeReason, Task? reader)
    {
        if (!IsDisposed)
        {
            if (closeReason is not null && Interlocked.Exchange(ref _closeSent, 1) == 0)
            {
                try
                {
                    using var cts = new CancellationTokenSource(_t.LingerTimeout);
                    await _frames.WriteAsync(MessageType.Close, Messages.EncodeClose(closeReason), cts.Token).ConfigureAwait(false);
                    await _frames.ShutdownWriteAsync(cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Bağlantı zaten kopmuş olabilir. S3-10: Linux'ta SslStream.ShutdownAsync, karşı taraf aynı anda
                    // kapatırken OpenSSL hatası (Interop.OpenSsl.SslException, IOException değil) fırlatabiliyor.
                    // Bu metot istisna fırlatmamalı: aksi hâlde HostSession'ın son temizliği (kısmi dosyanın silinmesi,
                    // "end" denetim kaydı, Ended olayı) hiç çalışmıyordu.
                    if (ex is not (IOException or OperationCanceledException or ObjectDisposedException
                                   or InvalidOperationException or NotSupportedException))
                        CoreLog.Warn("close/shutdown failed", ex);
                }
            }
            if (reader is not null && !reader.IsCompleted)
            {
                try { await reader.WaitAsync(_t.LingerTimeout).ConfigureAwait(false); }
                catch (Exception) { /* okuyucunun sonucu çağıranda gözlemlenir */ }
            }
        }
        await DisposeAsync().ConfigureAwait(false);
        if (reader is not null)
        {
            try { await reader.ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* kapanırken beklenen */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try { await _lifetime.CancelAsync().ConfigureAwait(false); }
        catch (Exception ex) { CoreLog.Warn("lifetime cancel callback failed", ex); }
        await _frames.DisposeAsync().ConfigureAwait(false);
        // _lifetime bilerek dispose edilmez: zamanlayıcısı yok ve Lifetime belirteci kapanıştan sonra da
        // (iptal edilmiş olarak) okunabilmeli.
    }
}
