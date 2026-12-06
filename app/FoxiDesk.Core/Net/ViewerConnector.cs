using System.Net;
using System.Net.Sockets;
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
        ConnectAsync(relay, identity, targetId, localName, knownHosts, ViewerOptions.Default, Timings.Default, ct);

    /// <summary>Faz 7: <paramref name="options"/> ile (ör. H.264 çözebiliyorsa <c>Codecs = ["h264","jpeg-tiles"]</c>).</summary>
    public static Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, ViewerOptions options, CancellationToken ct) =>
        ConnectAsync(relay, identity, targetId, localName, knownHosts, options, Timings.Default, ct);

    /// <summary>S4-2: katılımsız erişim şifresiyle (bkz. <see cref="ViewerOptions.UnattendedPassword"/>).</summary>
    public static Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, string? unattendedPassword, CancellationToken ct) =>
        ConnectAsync(relay, identity, targetId, localName, knownHosts,
            ViewerOptions.Default with { UnattendedPassword = unattendedPassword }, Timings.Default, ct);

    internal static Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, Timings timings, CancellationToken ct) =>
        ConnectAsync(relay, identity, targetId, localName, knownHosts, ViewerOptions.Default, timings, ct);

    internal static async Task<ViewerSession> ConnectAsync(
        RelayEndpoint relay, IDeviceIdentity identity, string targetId, string localName,
        IKnownHosts knownHosts, ViewerOptions options, Timings timings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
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

        return await HelloAsync(channel, id, localName, options, timings,
            new DomainSpnExpectation(null, id, knownHosts as IDomainSpnPins), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Yerel ağ modu (docs/protocol.md §5): relay olmadan doğrudan <paramref name="endpoint"/>'e TCP bağlanır, iç TLS'i
    /// kurar ve HELLO alışverişini yapar. Host sertifikasından türetilen ID (<see cref="LanId"/>),
    /// <paramref name="expectedId"/> verildiyse ona eşit olmalıdır; değilse <see cref="LanIdMismatchException"/>.
    /// TOFU anahtarı "lan:&lt;türetilen ID&gt;"; dönen oturumun <see cref="ViewerSession.TargetId"/>'si türetilen ID'dir.
    /// </summary>
    /// <param name="expectedId">Duyurudan/kullanıcıdan bilinen ID; IP ile bağlanırken bilinmiyorsa null.</param>
    /// <exception cref="LanIdMismatchException">Host'un anahtarı aranan ID'ye ait değil.</exception>
    /// <exception cref="HostKeyChangedException">Bu ID için kayıtlı anahtar farklı.</exception>
    /// <exception cref="RelayException">"unreachable", "timeout", "io", "tls", "protocol", "bad_request".</exception>
    public static Task<ViewerSession> ConnectLanAsync(
        IPEndPoint endpoint, string? expectedId, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, CancellationToken ct) =>
        ConnectLanAsync(endpoint, expectedId, identity, localName, knownHosts, ViewerOptions.Default, Timings.Default, ct);

    /// <summary>Faz 7: <paramref name="options"/> ile (kodek listesi).</summary>
    public static Task<ViewerSession> ConnectLanAsync(
        IPEndPoint endpoint, string? expectedId, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, ViewerOptions options, CancellationToken ct) =>
        ConnectLanAsync(endpoint, expectedId, identity, localName, knownHosts, options, Timings.Default, ct);

    /// <summary>S4-2: yerel ağ + katılımsız erişim şifresi (bkz. <see cref="ViewerOptions.UnattendedPassword"/>).</summary>
    public static Task<ViewerSession> ConnectLanAsync(
        IPEndPoint endpoint, string? expectedId, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, string? unattendedPassword, CancellationToken ct) =>
        ConnectLanAsync(endpoint, expectedId, identity, localName, knownHosts,
            ViewerOptions.Default with { UnattendedPassword = unattendedPassword }, Timings.Default, ct);

    internal static Task<ViewerSession> ConnectLanAsync(
        IPEndPoint endpoint, string? expectedId, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, Timings timings, CancellationToken ct) =>
        ConnectLanAsync(endpoint, expectedId, identity, localName, knownHosts, ViewerOptions.Default, timings, ct);

    internal static async Task<ViewerSession> ConnectLanAsync(
        IPEndPoint endpoint, string? expectedId, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, ViewerOptions options, Timings timings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(knownHosts);
        string? want = expectedId?.Replace(" ", "", StringComparison.Ordinal);
        if (want is not null && !LanId.IsValid(want))
            throw new RelayException("bad_request", "Geçersiz ID.");

        var socket = await TryConnectTcpAsync(endpoint, timings.RelayHandshakeTimeout, ct).ConfigureAwait(false)
            ?? throw new RelayException(RelayErrorCodes.Unreachable, "Cihaza TCP bağlantısı kurulamadı.");
        return await CompleteLanAsync(socket, want, null, identity, localName, knownHosts, options, timings, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// S6-4: bilgisayar adı / DNS adıyla yerel ağ bağlantısı. Ad DNS'te (yalnızca IPv4) çözülür, her adreste 45000–45009
    /// portları sırayla denenir; ilk açık porta iç TLS kurulur. Ad kimlik kanıtı DEĞİLDİR: <paramref name="expectedId"/>
    /// biliniyorsa (ör. listede bu adı duyuran tek cihaz) TLS'te türetilen ID ona eşit olmalıdır; bilinmiyorsa koruma
    /// TOFU + güvenlik kodudur ve türetilen ID <see cref="ViewerSession.TargetId"/>'de gösterilir.
    /// </summary>
    /// <exception cref="RelayException">"bad_request" (geçersiz ad), "lan_name_not_found" (DNS), "unreachable".</exception>
    public static Task<ViewerSession> ConnectLanByNameAsync(
        string hostName, string? expectedId, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, ViewerOptions options, CancellationToken ct) =>
        ConnectLanByNameAsync(hostName, expectedId, identity, localName, knownHosts, options, Timings.Default,
            name => Dns.GetHostAddressesAsync(name, AddressFamily.InterNetwork, ct), ct);

    internal static async Task<ViewerSession> ConnectLanByNameAsync(
        string hostName, string? expectedId, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, ViewerOptions options, Timings timings, Func<string, Task<IPAddress[]>> resolve,
        CancellationToken ct, int firstPort = LanHostOptions.DefaultPort, int portAttempts = 10)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(knownHosts);
        string name = (hostName ?? "").Trim();
        if (!HostNames.IsValidDnsName(name))
            throw new RelayException("bad_request", "Geçersiz bilgisayar adı.");
        string? want = expectedId?.Replace(" ", "", StringComparison.Ordinal);
        if (want is not null && !LanId.IsValid(want))
            throw new RelayException("bad_request", "Geçersiz ID.");

        IPAddress[] addresses;
        try
        {
            addresses = await resolve(name).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            throw new RelayException(LanErrorCodes.NameNotFound, "Bilgisayar adı çözülemedi.");
        }
        var v4 = addresses.Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork).Distinct().Take(4).ToList();
        if (v4.Count == 0)
            throw new RelayException(LanErrorCodes.NameNotFound, "Bilgisayar adı çözülemedi.");
        // Hata avı 2: domain doğrulamasında host'un SPN'i bu adla eşleşmeli. IP yazıldıysa ad yok: SPN TOFU ile sabitlenir.
        string? spnName = IPAddress.TryParse(name, out _) ? null : name;
        var probe = TimeSpan.FromMilliseconds(Math.Min(1500, timings.RelayHandshakeTimeout.TotalMilliseconds));
        LanIdMismatchException? mismatch = null;
        foreach (var address in v4)
        {
            for (int i = 0; i < Math.Clamp(portAttempts, 1, 10); i++)
            {
                int port = firstPort + i;
                if (port > 65535) break;
                var socket = await TryConnectTcpAsync(new IPEndPoint(address, port), probe, ct).ConfigureAwait(false);
                if (socket is null)
                    continue;
                try
                {
                    return await CompleteLanAsync(socket, want, spnName, identity, localName, knownHosts, options, timings, ct).ConfigureAwait(false);
                }
                catch (LanIdMismatchException ex) when (want is not null)
                {
                    // Aynı bilgisayarda birden fazla örnek olabilir (ör. servis 45000, uygulama 45001): beklenen ID'yi
                    // taşıyan portu aramaya devam et. Hiçbiri değilse en son uyuşmazlık bildirilir (TLS'te doğrulandı).
                    mismatch = ex;
                }
            }
        }
        if (mismatch is not null)
            throw mismatch;
        throw new RelayException(RelayErrorCodes.Unreachable, "Cihaza TCP bağlantısı kurulamadı.");
    }

    /// <summary>TCP bağlantısı; kurulamazsa (ret, zaman aşımı) null.</summary>
    private static async Task<Socket?> TryConnectTcpAsync(IPEndPoint endpoint, TimeSpan timeout, CancellationToken ct)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(timeout);
            await socket.ConnectAsync(endpoint, connectCts.Token).ConfigureAwait(false);
            return socket;
        }
        catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<ViewerSession> CompleteLanAsync(Socket socket, string? want, string? connectedName, IDeviceIdentity identity, string localName,
        IKnownHosts knownHosts, ViewerOptions options, Timings timings, CancellationToken ct)
    {
        var stream = new NetworkStream(socket, ownsSocket: true);
        SecureChannelResult lanChannel;
        using (var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            tlsCts.CancelAfter(timings.TlsHandshakeTimeout);
            try
            {
                lanChannel = await SecureChannel.AuthenticateAsViewerAsync(stream, identity, hash =>
                    {
                        string derived = LanId.FromSpkiSha256(hash);
                        return want is not null && derived != want
                            ? (LanId.KnownHostsKey(derived), new LanIdMismatchException(want, derived))
                            : (LanId.KnownHostsKey(derived), null);
                    }, knownHosts, tlsCts.Token)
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

        // Kesin değer: el sıkışmasında gerçekten kullanılan sertifikadan (SecureChannel bunu geri çağırmadakiyle karşılaştırdı).
        string actualId = LanId.FromSpkiSha256(lanChannel.PeerSpkiSha256);
        if (want is not null && actualId != want)
        {
            await lanChannel.Stream.DisposeAsync().ConfigureAwait(false);
            throw new LanIdMismatchException(want, actualId);
        }
        return await HelloAsync(lanChannel, actualId, localName, options, timings,
            new DomainSpnExpectation(connectedName, LanId.KnownHostsKey(actualId), knownHosts as IDomainSpnPins), ct).ConfigureAwait(false);
    }

    private static void ValidateOptions(ViewerOptions options)
    {
        ValidatePassword(options.UnattendedPassword);
        if (options.UnattendedPassword is not null && options.DomainAuth is not null)
            throw new ArgumentException("Katılımsız şifre ve Windows hesabı birlikte kullanılamaz.", nameof(options));
    }

    private static void ValidatePassword(string? password)
    {
        if (password is not null && (password.Length == 0 || password.Length > ProtocolLimits.MaxUnattendedPasswordChars))
            throw new ArgumentOutOfRangeException(nameof(password), "Katılımsız erişim şifresi 1–256 karakter olmalı.");
    }

    private static async Task<ViewerSession> HelloAsync(
        SecureChannelResult channel, string id, string localName, ViewerOptions options, Timings timings,
        DomainSpnExpectation domainSpn, CancellationToken ct)
    {
        var conn = new PeerConnection(channel.Stream, timings);
        bool ok = false;
        try
        {
            var codecs = VideoMessages.AdvertisedCodecs(options.Codecs);
            await conn.SendAsync(MessageType.Hello,
                Messages.EncodeHello(HelloMessage.Create(TextSanitizer.DisplayName(localName), ProtocolLimits.RoleViewer, codecs)
                    with
                    {
                        Unattended = options.UnattendedPassword is not null || options.DomainAuth is not null,
                        DomainAuth = options.DomainAuth is not null, // S6-3
                        DomainNtlm = options.DomainAuth?.AcceptsNtlm == true, // hata avı 2
                        Chat = true,
                        Annotate = true,
                        Stats = true, // S7
                    }), ct)
                .ConfigureAwait(false);
            var f = await conn.ReadWithTimeoutAsync(timings.HelloTimeout, ct).ConfigureAwait(false);
            if (f.Type != MessageType.Hello)
                throw new ProtocolException("HELLO bekleniyordu.");
            var hello = Messages.DecodeHello(f.Payload);
            if (hello.Role != ProtocolLimits.RoleHost)
                throw new ProtocolException("Karşı taraf host değil.");
            if (options.UnattendedPassword is { } pw)
            {
                // Yalnızca iç TLS kurulup host'un HELLO'su alındıktan sonra (doğru cihaz, TOFU denetlendi).
                await conn.SendAsync(MessageType.UnattendedAuth, Messages.EncodeUnattendedAuth(pw), ct).ConfigureAwait(false);
            }
            ok = true;
            return new ViewerSession(conn, id, channel, hello.Name, timings)
            {
                LocalCodecs = codecs,
                PeerCodecs = hello.Codecs,
                HostSupportsSas = hello.Sas,
                PeerSupportsChat = hello.Chat,
                PeerSupportsAnnotation = hello.Annotate,
                UnattendedRequested = options.UnattendedPassword is not null || options.DomainAuth is not null,
                DomainAuthClient = options.DomainAuth,
                DomainSpn = domainSpn, // hata avı 2
            };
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
