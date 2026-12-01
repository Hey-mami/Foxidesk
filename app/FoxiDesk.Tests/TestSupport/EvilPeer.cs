using System.Diagnostics;
using System.Net;
using System.Threading.Channels;

namespace FoxiDesk.Tests.TestSupport;

/// <summary>
/// Saldırgan TLS ucu olarak Go (crypto/tls) süreci: TestSupport/evilpeer/main.go.
/// Neden ayrı süreç ve neden Go: Windows'ta saldırganı .NET SslStream ile oynatınca SChannel (lsass),
/// saldırganın KENDİ sertifika zincirini gönderebilmek için AIA adresine istek atar (CI teşhisi: istek
/// lsass'tan gelir ve bekletildiğinde saldırgan taraf gecikir). Bu istek kurbanın davranışı değildir ama
/// aynı makinede ayırt edilemez. Go'nun TLS'i hiçbir koşulda AIA indirmez: ölçülen her istek kurbanındır.
/// `go` PATH'te yoksa <see cref="BuildAsync"/> null döner.
/// </summary>
internal sealed class EvilPeer : IAsyncDisposable
{
    private static readonly Lazy<Task<string?>> s_binary = new(BuildCoreAsync);
    private readonly Process _proc;
    private readonly string _dir;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

    private EvilPeer(Process proc, string dir)
    {
        _proc = proc;
        _dir = dir;
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) _lines.Writer.TryWrite(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) _lines.Writer.TryWrite("stderr: " + e.Data); };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
    }

    public int Port { get; private set; }

    /// <summary>evilpeer'i bir kez derler; `go` yoksa null.</summary>
    public static Task<string?> BuildAsync() => s_binary.Value;

    private static async Task<string?> BuildCoreAsync()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "relay", "go.mod"))) d = d.Parent;
        string src = Path.Combine(d?.FullName ?? throw new DirectoryNotFoundException("repo kökü bulunamadı"),
            "app", "FoxiDesk.Tests", "TestSupport", "evilpeer");
        string outDir = Directory.CreateTempSubdirectory("foxievil").FullName;
        string bin = Path.Combine(outDir, OperatingSystem.IsWindows() ? "evilpeer.exe" : "evilpeer");
        Process? build;
        try
        {
            build = Process.Start(new ProcessStartInfo("go", ["build", "-o", bin, "main.go"])
            {
                WorkingDirectory = src, RedirectStandardError = true, UseShellExecute = false,
            });
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // go kurulu değil
        if (build is null) return null;
        string err = await build.StandardError.ReadToEndAsync();
        await build.WaitForExitAsync();
        Assert.True(build.ExitCode == 0, "evilpeer derlenemedi: " + err);
        return bin;
    }

    /// <summary>Tek bağlantı kabul eden saldırgan TLS sunucusu.</summary>
    public static Task<EvilPeer> StartServerAsync(string bin, string certPem, string keyPem) => StartAsync(bin, certPem, keyPem, "server", null);

    /// <summary>Verilen porta bağlanan saldırgan TLS istemcisi (istemci sertifikası olarak verilen PEM).</summary>
    public static Task<EvilPeer> StartClientAsync(string bin, string certPem, string keyPem, int port) =>
        StartAsync(bin, certPem, keyPem, "client", $"127.0.0.1:{port}");

    private static async Task<EvilPeer> StartAsync(string bin, string certPem, string keyPem, string mode, string? addr)
    {
        string dir = Directory.CreateTempSubdirectory("foxievilrun").FullName;
        string cert = Path.Combine(dir, "cert.pem"), key = Path.Combine(dir, "key.pem");
        await File.WriteAllTextAsync(cert, certPem);
        await File.WriteAllTextAsync(key, keyPem);
        List<string> args = ["-mode", mode, "-cert", cert, "-key", key];
        if (addr is not null) args.AddRange(["-addr", addr]);
        var p = Process.Start(new ProcessStartInfo(bin, args)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false,
        })!;
        var peer = new EvilPeer(p, dir);
        if (mode == "server")
        {
            string line = await peer.NextLineAsync();
            Assert.StartsWith("port ", line);
            peer.Port = int.Parse(line[5..], System.Globalization.CultureInfo.InvariantCulture);
        }
        return peer;
    }

    /// <summary>Saldırganın el sıkışması sonucu: "handshake ok" ya da "handshake error: ...".</summary>
    public Task<string> NextLineAsync() => _lines.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));

    public IPEndPoint EndPoint => new(IPAddress.Loopback, Port);

    public async ValueTask DisposeAsync()
    {
        try { if (!_proc.HasExited) _proc.Kill(entireProcessTree: true); await _proc.WaitForExitAsync(); }
        catch (InvalidOperationException) { }
        _proc.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
