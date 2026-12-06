using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Tests.TestSupport;

/// <summary>
/// docs/protocol.md §2'yi testler için yeterince uygulayan küçük relay: TLS (kendinden imzalı), register/challenge/proof
/// doğrulaması, connect/incoming/join/paired ve ham bayt aktarımı.
/// </summary>
internal sealed class FakeRelay : IAsyncDisposable
{
    private static readonly byte[] RegisterContext = Encoding.ASCII.GetBytes("foxidesk-register-v1");

    private readonly TcpListener _listener;
    private readonly X509Certificate2 _cert;
    private readonly byte[] _pin;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, HostControl> _hosts = new();
    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private readonly ConcurrentBag<Stream> _open = [];
    private Task _acceptLoop = Task.CompletedTask;

    /// <param name="port">0 = boş bir port.</param>
    /// <param name="start">false ise <see cref="Start"/> çağrılana kadar port dinlenmez (relay kapalı).</param>
    public FakeRelay(int port = 0, bool start = true)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=fake-relay", ec, HashAlgorithmName.SHA256);
        using var tmp = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        _cert = X509CertificateLoader.LoadPkcs12(tmp.Export(X509ContentType.Pkcs12), null);
        _pin = SHA256.HashData(_cert.PublicKey.ExportSubjectPublicKeyInfo());
        if (start)
            Start();
    }

    public void Start()
    {
        _listener.Start();
        _acceptLoop = AcceptLoopAsync();
    }

    /// <summary>Şu an kimsenin dinlemediği bir loopback portu.</summary>
    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public RelayEndpoint Endpoint => new("127.0.0.1", Port, Convert.ToHexStringLower(_pin));
    public RelayEndpoint WrongPinEndpoint => new("127.0.0.1", Port, new string('a', 64));

    /// <summary>connect isteklerine bu hata kodu döner (null = normal).</summary>
    public string? ForceConnectError { get; set; }
    public TimeSpan PairTimeout { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>S7 (P5): eşleşmiş oturumlarda her yönde eklenen gecikme (RTT ≈ 2 ×). Sıra korunur.</summary>
    public TimeSpan ForwardDelay { get; set; }
    public int Registrations;
    public ConcurrentQueue<string> Errors { get; } = new();

    public static string IdFor(byte[] spkiDer)
    {
        var h = SHA256.HashData(spkiDer);
        ulong v = BinaryPrimitives.ReadUInt64BigEndian(h) % 900_000_000UL + 100_000_000UL;
        return v.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Tüm host kontrol bağlantılarını keser (yeniden bağlanmayı sınamak için).</summary>
    public void DropHosts()
    {
        foreach (var h in _hosts.Values)
            h.Stream.Dispose();
        _hosts.Clear();
    }

    public bool IsHostOnline(string id) => _hosts.ContainsKey(id);

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch (Exception) { return; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        var ssl = new SslStream(client.GetStream(), false);
        _open.Add(ssl);
        bool keep = false;
        try
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _cert }, _cts.Token);
            var first = await ReadLineAsync(ssl);
            if (first is null) return;
            switch ((string?)first["t"])
            {
                case "register":
                    await HandleRegisterAsync(ssl, first);
                    break;
                case "connect":
                    await HandleConnectAsync(ssl, first);
                    break;
                case "join":
                    keep = await HandleJoinAsync(ssl, first);
                    break;
                default:
                    await WriteLineAsync(ssl, new JsonObject { ["t"] = "error", ["code"] = "bad_request" });
                    break;
            }
        }
        catch (Exception ex)
        {
            Errors.Enqueue(ex.GetType().Name);
        }
        finally
        {
            if (!keep)
            {
                ssl.Dispose();
                client.Dispose();
            }
        }
    }

    private async Task HandleRegisterAsync(SslStream ssl, JsonNode first)
    {
        byte[] spki = Convert.FromBase64String((string)first["pub"]!);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        var nonce = RandomNumberGenerator.GetBytes(32);
        await WriteLineAsync(ssl, new JsonObject { ["t"] = "challenge", ["n"] = Convert.ToBase64String(nonce) });
        var proof = await ReadLineAsync(ssl);
        if (proof is null || (string?)proof["t"] != "proof") return;
        byte[] sig = Convert.FromBase64String((string)proof["sig"]!);
        byte[] signedData = [.. RegisterContext, .. nonce, .. _pin];
        if (!key.VerifyData(signedData, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
        {
            await WriteLineAsync(ssl, new JsonObject { ["t"] = "error", ["code"] = "bad_request" });
            return;
        }
        string id = IdFor(spki);
        var control = new HostControl(ssl);
        if (_hosts.TryGetValue(id, out var old))
            old.Stream.Dispose();
        _hosts[id] = control;
        Interlocked.Increment(ref Registrations);
        await control.WriteAsync(new JsonObject { ["t"] = "registered", ["id"] = id });
        try
        {
            while (true)
            {
                var line = await ReadLineAsync(ssl);
                if (line is null) break;
                if ((string?)line["t"] == "ping")
                    await control.WriteAsync(new JsonObject { ["t"] = "pong" });
            }
        }
        finally
        {
            _hosts.TryRemove(new KeyValuePair<string, HostControl>(id, control));
        }
    }

    private async Task HandleConnectAsync(SslStream viewer, JsonNode first)
    {
        string id = (string?)first["id"] ?? "";
        if (ForceConnectError is { } forced)
        {
            await WriteLineAsync(viewer, new JsonObject { ["t"] = "error", ["code"] = forced });
            return;
        }
        if (!_hosts.TryGetValue(id, out var host))
        {
            await WriteLineAsync(viewer, new JsonObject { ["t"] = "error", ["code"] = "offline" });
            return;
        }
        string sid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var pending = new Pending();
        _pending[sid] = pending;
        try
        {
            await host.WriteAsync(new JsonObject { ["t"] = "incoming", ["sid"] = sid });
            Stream hostData;
            try { hostData = await pending.Host.Task.WaitAsync(PairTimeout); }
            catch (TimeoutException)
            {
                await WriteLineAsync(viewer, new JsonObject { ["t"] = "error", ["code"] = "timeout" });
                return;
            }
            await WriteLineAsync(hostData, new JsonObject { ["t"] = "paired" });
            await WriteLineAsync(viewer, new JsonObject { ["t"] = "paired" });
            var delay = ForwardDelay;
            var a = delay > TimeSpan.Zero ? DelayedCopyAsync(viewer, hostData, delay) : viewer.CopyToAsync(hostData);
            var b = delay > TimeSpan.Zero ? DelayedCopyAsync(hostData, viewer, delay) : hostData.CopyToAsync(viewer);
            await Task.WhenAny(a, b);
            hostData.Dispose();
            viewer.Dispose();
            try { await Task.WhenAll(a, b); } catch (Exception) { }
        }
        finally
        {
            _pending.TryRemove(sid, out _);
            pending.Done.TrySetResult();
        }
    }

    private async Task<bool> HandleJoinAsync(SslStream hostData, JsonNode first)
    {
        string sid = (string?)first["sid"] ?? "";
        if (!_pending.TryGetValue(sid, out var pending) || !pending.Host.TrySetResult(hostData))
        {
            await WriteLineAsync(hostData, new JsonObject { ["t"] = "error", ["code"] = "bad_request" });
            return false;
        }
        await pending.Done.Task;
        return false;
    }

    /// <summary>Gecikmeli aktarım: okunan her parça <paramref name="delay"/> sonra (sırayla) yazılır.</summary>
    private static async Task DelayedCopyAsync(Stream src, Stream dst, TimeSpan delay)
    {
        var queue = Channel.CreateUnbounded<(long Due, byte[] Data)>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var writer = Task.Run(async () =>
        {
            await foreach (var (due, data) in queue.Reader.ReadAllAsync())
            {
                long wait = due - Environment.TickCount64;
                if (wait > 0)
                    await Task.Delay((int)wait);
                await dst.WriteAsync(data);
                await dst.FlushAsync();
            }
        });
        try
        {
            var buf = new byte[64 * 1024];
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
                queue.Writer.TryWrite((Environment.TickCount64 + (long)delay.TotalMilliseconds, buf.AsSpan(0, n).ToArray()));
        }
        finally
        {
            queue.Writer.TryComplete();
        }
        try { await writer; }
        catch (Exception) { }
    }

    private static async Task<JsonNode?> ReadLineAsync(Stream s)
    {
        var buf = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            int n = await s.ReadAsync(one);
            if (n == 0) return null;
            if (one[0] == '\n') break;
            buf.Add(one[0]);
            if (buf.Count > 4096) throw new InvalidDataException("line too long");
        }
        return JsonNode.Parse(buf.ToArray());
    }

    private static async Task WriteLineAsync(Stream s, JsonObject o)
    {
        var bytes = Encoding.UTF8.GetBytes(o.ToJsonString() + "\n");
        await s.WriteAsync(bytes);
        await s.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener.Stop();
        try { await _acceptLoop; } catch (Exception) { }
        foreach (var s in _open)
        {
            try { s.Dispose(); } catch (Exception) { }
        }
        _cert.Dispose();
        _cts.Dispose();
    }

    private sealed class HostControl(SslStream stream)
    {
        private readonly SemaphoreSlim _lock = new(1, 1);
        public SslStream Stream { get; } = stream;

        public async Task WriteAsync(JsonObject o)
        {
            await _lock.WaitAsync();
            try { await WriteLineAsync(Stream, o); }
            finally { _lock.Release(); }
        }
    }

    private sealed class Pending
    {
        public TaskCompletionSource<Stream> Host { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
