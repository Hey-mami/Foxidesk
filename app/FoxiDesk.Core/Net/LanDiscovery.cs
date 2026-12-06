using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;

namespace FoxiDesk.Core.Net;

/// <summary>UDP taşıması (testlerde bellek içi sahtesi kullanılır).</summary>
internal interface ILanTransport : IDisposable
{
    /// <summary>false: paylaşılan keşif portu bağlanamadı; yalnızca sorgu yanıtları (unicast) alınabilir.</summary>
    bool ReceivesBroadcast { get; }
    /// <summary>255.255.255.255 ve her arayüzün yönlendirilmiş yayın adresine gönderir. Hiçbirine gidemezse false.</summary>
    ValueTask<bool> BroadcastAsync(ReadOnlyMemory<byte> data, CancellationToken ct);
    ValueTask SendAsync(ReadOnlyMemory<byte> data, IPEndPoint to, CancellationToken ct);
    /// <summary>Bir datagram bekler; <paramref name="buffer"/>'a yazar, uzunluk ve kaynak döner.</summary>
    ValueTask<(int Length, IPEndPoint From)> ReceiveAsync(Memory<byte> buffer, CancellationToken ct);
}

/// <summary>
/// Yerel ağ keşfi (docs/protocol.md §5.3). Tek nesne hem duyurur (host dinliyorsa) hem dinler (ağdaki cihazlar):
/// <list type="bullet">
/// <item>Duyuru: 2 sn'de bir IPv4 yayını, <c>{"p":"foxidesk-lan","v":1,"id":…,"port":…}</c> — ad yok (W-6).</item>
/// <item>Sorgu: başlangıçta ve <see cref="Refresh"/>'te yayın; duyuru yapan cihazlar kaynağa unicast yanıt verir.</item>
/// <item>Kayıtlar 8 sn duyuru gelmezse silinir. Kendi ID'miz yok sayılır. En fazla 64 cihaz tutulur.</item>
/// </list>
/// Duyurunun içeriği doğrulanmaz (herkes her ID'yi duyurabilir); güvenlik, bağlanırken TLS sertifikasından
/// türetilen ID'nin karşılaştırılmasından gelir (<see cref="ViewerConnector.ConnectLanAsync(IPEndPoint, string?, IDeviceIdentity, string, IKnownHosts, CancellationToken)"/>).
/// Olaylar arka plan iş parçacığından tetiklenir.
/// </summary>
public sealed class LanDiscovery : IAsyncDisposable
{
    public const int DefaultPort = 45100;
    private const int MaxDevices = 64;
    private const int MaxRepliesPerSecond = 20;

    private readonly string _ownId;
    private readonly Func<ILanTransport> _transportFactory;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LanDevice> _devices = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private ILanTransport? _transport;
    private Task? _receiveTask, _tickTask;
    private int? _announcePort;
    private string? _announceName;
    private long _replyWindow;
    private int _replyCount;
    private bool _started, _disposed;

    /// <param name="ownId">Kendi yerel ağ ID'miz (<see cref="LanId.For"/>); bu ID'li duyurular listelenmez.</param>
    public LanDiscovery(string ownId) : this(ownId, () => UdpLanTransport.Open(DefaultPort), TimeProvider.System)
    {
    }

    internal LanDiscovery(string ownId, Func<ILanTransport> transportFactory, TimeProvider time)
    {
        if (!LanId.IsValid(ownId))
            throw new ArgumentException("Geçersiz ID.", nameof(ownId));
        _ownId = ownId;
        _transportFactory = transportFactory;
        _time = time;
    }

    internal TimeSpan AnnounceInterval { get; init; } = TimeSpan.FromSeconds(2);
    internal TimeSpan ExpireAfter { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Cihaz eklendi, silindi veya adresi değişti. Göreli "x sn önce" için arayüz kendi zamanlayıcısını kullanır.</summary>
    public event Action<IReadOnlyList<LanDevice>>? DevicesChanged;

    /// <summary>Keşif sorunu (<see cref="LanErrorCodes.DiscoveryPortInUse"/>, <see cref="LanErrorCodes.DiscoveryBlocked"/>).</summary>
    public event Action<string>? Error;

    /// <summary>false: UDP 45100 başka bir süreçte; duyurular alınamıyor, yalnızca sorgu yanıtları.</summary>
    public bool ReceivesBroadcast => _transport?.ReceivesBroadcast ?? false;

    /// <summary>Görülen cihazlar (en son görülen önce).</summary>
    public IReadOnlyList<LanDevice> Devices
    {
        get
        {
            lock (_lock)
                return Snapshot();
        }
    }

    /// <summary>Soketi açar, dinlemeye ve (port verildiyse) duyurmaya başlar. Soket açılamazsa <see cref="Error"/> tetiklenir.</summary>
    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
                return;
            _started = true;
        }
        try
        {
            _transport = _transportFactory();
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException)
        {
            CoreLog.Warn("lan discovery: socket failed: " + LanErrorCodes.DiscoveryBlocked, ex);
            CoreLog.Raise(Error, LanErrorCodes.DiscoveryBlocked, nameof(Error));
            return;
        }
        if (!_transport.ReceivesBroadcast)
        {
            CoreLog.Warn("lan discovery: " + LanErrorCodes.DiscoveryPortInUse);
            CoreLog.Raise(Error, LanErrorCodes.DiscoveryPortInUse, nameof(Error));
        }
        var token = _cts.Token;
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_transport, token), CancellationToken.None);
        _tickTask = Task.Run(() => TickLoopAsync(_transport, token), CancellationToken.None);
    }

    /// <summary>Duyurulacak TCP portu; null = duyurma (ör. host dinlemiyor). Değişince hemen bir duyuru gönderilir.</summary>
    public void SetAnnounce(int? tcpPort)
    {
        if (tcpPort is { } p && p is < LanPacket.MinPort or > 65535)
            throw new ArgumentOutOfRangeException(nameof(tcpPort));
        lock (_lock)
        {
            if (_announcePort == tcpPort)
                return;
            _announcePort = tcpPort;
        }
        if (tcpPort is { } port && _transport is { } t)
            _ = SendSafeAsync(() => t.BroadcastAsync(AnnouncePacket(port), _cts.Token));
    }

    /// <summary>
    /// S6-4: duyuruya eklenecek bilgisayar adı (null = ad yok, varsayılan; W-6). Yalnızca Grup İlkesi
    /// <c>LanAnnounceComputerName</c> açıkken verilir. Geçersiz ad <see cref="ArgumentException"/>.
    /// </summary>
    public void SetAnnounceName(string? computerName)
    {
        if (computerName is not null && !Protocol.HostNames.IsValidComputerName(computerName))
            throw new ArgumentException("Geçersiz bilgisayar adı.", nameof(computerName));
        lock (_lock)
            _announceName = computerName;
    }

    private byte[] AnnouncePacket(int port)
    {
        string? name;
        lock (_lock)
            name = _announceName;
        return LanPacket.Announce(_ownId, port, name);
    }

    /// <summary>Ağa sorgu yayınlar (duyuru aralığını beklemeden liste dolsun).</summary>
    public void Refresh()
    {
        if (_transport is { } t)
            _ = SendSafeAsync(() => t.BroadcastAsync(LanPacket.Query(), _cts.Token));
    }

    private async Task SendSafeAsync(Func<ValueTask<bool>> send)
    {
        try
        {
            if (!await send().ConfigureAwait(false))
                CoreLog.Warn("lan discovery: broadcast failed");
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // Kapanıyor veya ağ yok; bir sonraki tıkta yeniden denenir.
        }
    }

    private async Task TickLoopAsync(ILanTransport transport, CancellationToken ct)
    {
        bool reportedBlocked = false;
        bool first = true;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int? port;
                lock (_lock)
                    port = _announcePort;
                bool ok = true;
                try
                {
                    if (port is { } p)
                        ok &= await transport.BroadcastAsync(AnnouncePacket(p), ct).ConfigureAwait(false);
                    // İlk turda ve paylaşılan port alınamadıysa her turda sorgu: yanıtlar unicast gelir.
                    if (first || !transport.ReceivesBroadcast)
                        ok &= await transport.BroadcastAsync(LanPacket.Query(), ct).ConfigureAwait(false);
                }
                catch (SocketException ex)
                {
                    ok = false;
                    CoreLog.Warn("lan discovery send failed", ex);
                }
                first = false;
                if (!ok && !reportedBlocked)
                {
                    reportedBlocked = true;
                    CoreLog.Raise(Error, LanErrorCodes.DiscoveryBlocked, nameof(Error));
                }
                Prune();
                await Task.Delay(AnnounceInterval, _time, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ReceiveLoopAsync(ILanTransport transport, CancellationToken ct)
    {
        var buffer = new byte[2048];
        int errors = 0;
        while (!ct.IsCancellationRequested)
        {
            int length;
            IPEndPoint from;
            try
            {
                (length, from) = await transport.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                errors = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                // Windows: ICMP "port unreachable" sonrası ConnectionReset, aşırı büyük datagram vb. Döngü sürer.
                if (++errors % 50 == 1)
                    CoreLog.Warn("lan discovery receive failed", ex);
                try { await Task.Delay(errors > 10 ? 200 : 10, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            await HandlePacketAsync(buffer.AsMemory(0, length), from, transport, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Tek paketi işler (testler doğrudan çağırabilir).</summary>
    internal async ValueTask HandlePacketAsync(ReadOnlyMemory<byte> data, IPEndPoint from, ILanTransport transport, CancellationToken ct)
    {
        if (!LanPacket.TryParse(data.Span, out var msg))
            return;
        var address = from.Address.IsIPv4MappedToIPv6 ? from.Address.MapToIPv4() : from.Address;
        if (address.AddressFamily != AddressFamily.InterNetwork || from.Port == 0)
            return;
        if (msg.IsQuery)
        {
            int? port;
            lock (_lock)
            {
                port = _announcePort;
                if (port is null || !TakeReplyBudget())
                    return;
            }
            try
            {
                await transport.SendAsync(AnnouncePacket(port.Value), new IPEndPoint(address, from.Port), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
            {
            }
            return;
        }
        if (msg.Id == _ownId)
            return;
        var endpoint = new IPEndPoint(address, msg.Port);
        IReadOnlyList<LanDevice>? changed = null;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            bool exists = _devices.TryGetValue(msg.Id!, out var old);
            if (!exists && _devices.Count >= MaxDevices)
                return;
            _devices[msg.Id!] = new LanDevice(msg.Id!, endpoint, now) { Name = msg.Name };
            if (!exists || !old!.Endpoint.Equals(endpoint) || old.Name != msg.Name)
                changed = Snapshot();
        }
        if (changed is not null)
            CoreLog.Raise(DevicesChanged, changed, nameof(DevicesChanged));
    }

    /// <summary>Sorgu yanıtı sınırı: saniyede en fazla 20 (yansıtma/taşkın için ucuz hedef olmayalım). _lock altında.</summary>
    private bool TakeReplyBudget()
    {
        long second = _time.GetTimestamp() / _time.TimestampFrequency;
        if (second != _replyWindow)
        {
            _replyWindow = second;
            _replyCount = 0;
        }
        return ++_replyCount <= MaxRepliesPerSecond;
    }

    /// <summary>Süresi dolan kayıtları siler (testler doğrudan çağırabilir).</summary>
    internal void Prune()
    {
        IReadOnlyList<LanDevice>? changed = null;
        lock (_lock)
        {
            var cutoff = _time.GetUtcNow() - ExpireAfter;
            var stale = _devices.Values.Where(d => d.LastSeen < cutoff).Select(d => d.Id).ToList();
            foreach (var id in stale)
                _devices.Remove(id);
            if (stale.Count > 0)
                changed = Snapshot();
        }
        if (changed is not null)
            CoreLog.Raise(DevicesChanged, changed, nameof(DevicesChanged));
    }

    private List<LanDevice> Snapshot() => [.. _devices.Values.OrderByDescending(d => d.LastSeen).ThenBy(d => d.Id, StringComparer.Ordinal)];

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        await _cts.CancelAsync().ConfigureAwait(false);
        _transport?.Dispose();
        foreach (var t in new[] { _receiveTask, _tickTask })
        {
            if (t is null) continue;
            try { await t.ConfigureAwait(false); }
            catch (Exception ex) { CoreLog.Warn("lan discovery task failed", ex); }
        }
        _cts.Dispose();
    }
}

/// <summary>Gerçek UDP soketi: 0.0.0.0:45100 (paylaşımlı), olmazsa rastgele port (yalnızca unicast yanıtlar).</summary>
internal sealed class UdpLanTransport : ILanTransport
{
    private readonly Socket _socket;
    private readonly int _port;

    private UdpLanTransport(Socket socket, int port, bool receivesBroadcast)
    {
        _socket = socket;
        _port = port;
        ReceivesBroadcast = receivesBroadcast;
    }

    public bool ReceivesBroadcast { get; }

    public static UdpLanTransport Open(int port)
    {
        var s = NewSocket();
        try
        {
            // Aynı bilgisayarda iki örnek: SO_REUSEADDR ile ikisi de yayınları alabilir (platform izin verirse).
            if (OperatingSystem.IsWindows())
                s.ExclusiveAddressUse = false;
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            s.Bind(new IPEndPoint(IPAddress.Any, port));
            return new UdpLanTransport(s, port, receivesBroadcast: true);
        }
        catch (SocketException)
        {
            s.Dispose();
        }
        var fallback = NewSocket();
        try
        {
            fallback.Bind(new IPEndPoint(IPAddress.Any, 0));
            return new UdpLanTransport(fallback, port, receivesBroadcast: false);
        }
        catch
        {
            fallback.Dispose();
            throw;
        }
    }

    private static Socket NewSocket()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        if (OperatingSystem.IsWindows())
        {
            // SIO_UDP_CONNRESET kapalı: ICMP "port unreachable" sonraki ReceiveFrom'u ConnectionReset ile bozmasın.
            const int SioUdpConnReset = -1744830452;
            try { s.IOControl(SioUdpConnReset, [0, 0, 0, 0], null); }
            catch (SocketException) { }
        }
        return s;
    }

    public async ValueTask<bool> BroadcastAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        bool any = false;
        foreach (var address in BroadcastAddresses())
        {
            try
            {
                await _socket.SendToAsync(data, SocketFlags.None, new IPEndPoint(address, _port), ct).ConfigureAwait(false);
                any = true;
            }
            catch (SocketException)
            {
                // Ör. ağ yok veya bu arayüzde yayın yasak; diğer adresler denenir.
            }
        }
        return any;
    }

    /// <summary>255.255.255.255 + her etkin IPv4 arayüzünün yönlendirilmiş yayın adresi (adres | ~maske).</summary>
    internal static List<IPAddress> BroadcastAddresses()
    {
        var list = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null)
                        continue;
                    var addr = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    if (mask.All(b => b == 0) || mask.All(b => b == 255))
                        continue;
                    var bc = new byte[4];
                    for (int i = 0; i < 4; i++)
                        bc[i] = (byte)(addr[i] | ~mask[i]);
                    var ip = new IPAddress(bc);
                    if (!list.Contains(ip))
                        list.Add(ip);
                }
            }
        }
        catch (NetworkInformationException ex)
        {
            CoreLog.Warn("lan discovery: interface list failed", ex);
        }
        return list;
    }

    public async ValueTask SendAsync(ReadOnlyMemory<byte> data, IPEndPoint to, CancellationToken ct) =>
        await _socket.SendToAsync(data, SocketFlags.None, to, ct).ConfigureAwait(false);

    public async ValueTask<(int Length, IPEndPoint From)> ReceiveAsync(Memory<byte> buffer, CancellationToken ct)
    {
        var r = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct).ConfigureAwait(false);
        return (r.ReceivedBytes, (IPEndPoint)r.RemoteEndPoint);
    }

    public void Dispose() => _socket.Dispose();
}
