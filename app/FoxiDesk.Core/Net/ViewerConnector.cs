using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>Viewer tarafı bağlantı kurucu.</summary>
public static class ViewerConnector
{
    /// <summary>
    /// Relay üzerinden hedefe bağlanır, uçtan uca TLS'i kurar (TOFU) ve HELLO alışverişini yapar.
    /// Onay (CONSENT) <see cref="ViewerSession.RunAsync"/> içinde gelir; dönen oturumda RunAsync hemen
    /// çağrılmalıdır (PING'ler oradan gönderilir, host 30 sn sessizlikte kapatır).
    /// </summary>
    /// <param name="targetId">9 haneli host ID'si (boşluklar yok sayılır).</param>
    /// <exception cref="HostKeyChangedException">Hedefin kayıtlı anahtarı değişmiş.</exception>
    /// <exception cref="RelayException">Relay/bağlantı hatası (offline, busy, timeout, pin, io, tls, protocol …).</exception>
    public static Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, CancellationToken ct) =>
        ConnectAsync(relay, identity, targetId, localName, knownHosts, Timings.Default, ct);

    internal static async Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, Timings timings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(relay);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(targetId);
        ArgumentNullException.ThrowIfNull(knownHosts);
        string id = targetId.Replace(" ", "", StringComparison.Ordinal);
        if (!RelayClient.IsValidId(id))
            throw new RelayException("bad_request", "Geçersiz ID.");

        var stream = await RelayClient.ConnectAsync(relay, id, timings, ct).ConfigureAwait(false);

        SecureChannelResult channel;
        using (var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            tlsCts.CancelAfter(timings.TlsHandshakeTimeout);
            try
            {
                channel = await SecureChannel.AuthenticateAsViewerAsync(stream, identity, id, knownHosts, tlsCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw new RelayException("timeout", "Uçtan uca TLS zaman aşımı.");
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        var conn = new PeerConnection(channel.Stream, timings);
        bool ok = false;
        try
        {
            await conn.SendAsync(MessageType.Hello,
                Messages.EncodeHello(HelloMessage.Create(TextSanitizer.DisplayName(localName), ProtocolLimits.RoleViewer)), ct)
                .ConfigureAwait(false);
            var f = await conn.ReadWithTimeoutAsync(timings.HelloTimeout, ct).ConfigureAwait(false);
            if (f.Type != MessageType.Hello)
                throw new ProtocolException("HELLO bekleniyordu.");
            var hello = Messages.DecodeHello(f.Payload);
            if (hello.Role != ProtocolLimits.RoleHost)
                throw new ProtocolException("Karşı taraf host değil.");
            ok = true;
            return new ViewerSession(conn, id, channel, hello.Name, timings);
        }
        catch (ProtocolException)
        {
            throw new RelayException("protocol", "Karşı taraf protokolü ihlal etti.");
        }
        catch (TimeoutException)
        {
            throw new RelayException("timeout", "Karşı taraf HELLO göndermedi.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException
                                   || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new RelayException("io", "Bağlantı koptu.");
        }
        finally
        {
            if (!ok)
                await conn.DisposeAsync().ConfigureAwait(false);
        }
    }
}
