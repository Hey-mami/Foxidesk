using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>
/// Gerçek Go relay (relay/) + gerçek C# host/viewer. `go` PATH'te yoksa test atlanır (geçer).
/// İki dilin protokol uyumunu doğrular: kayıt imzası, pin, eşleştirme, iç TLS, oturum.
/// </summary>
public sealed partial class GoRelayIntegrationTests
{
    [Fact]
    public async Task Csharp_host_and_viewer_work_through_real_go_relay()
    {
        await using var relay = await GoRelay.StartAsync();
        if (relay is null) return; // go yok: atla

        var platform = new FakePlatform(FakeConsent.Accept(new Permissions(true, true, true)));
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var audit = new MemoryAuditLog();
        await using var agent = new HostAgent(relay.Endpoint, hostId, platform, audit) { Timings = TestTimings.Fast };
        using var cts = new CancellationTokenSource();
        var assigned = Wait.ForEventAsync<string>(a => agent.IdAssigned += a, 20_000);
        var run = agent.RunAsync(cts.Token);
        var id = await assigned;
        Assert.Matches("^[1-9][0-9]{8}$", id);

        await using var v = await ViewerConnector.ConnectAsync(relay.Endpoint, viewerId, id, "Ali",
            new MemoryKnownHosts(), TestTimings.Fast, CancellationToken.None);
        var rec = new ViewerRecorder(v).Start();

        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(consent.Accepted);
        Assert.Equal(SecurityCode.Compute(hostId.SpkiSha256, viewerId.SpkiSha256), v.SecurityCode);
        await Wait.UntilAsync(() => rec.Tiles.Count >= 3, "tiles via go relay", 15_000);

        await v.SendKeyAsync(0x1E, up: false, extended: false);
        await v.SendKeyAsync(0x1E, up: true, extended: false);
        await Wait.UntilAsync(() => platform.RecordingInput.Events.Contains("key:30:True:False"), "key via go relay", 15_000);

        await cts.CancelAsync();
        try { await run.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }

        // Relay logları yalnızca meta veri içermeli: viewer adı ("Ali") iç TLS içinde gitti, logda olmamalı.
        Assert.DoesNotContain("\"Ali\"", relay.Output);
    }

    private sealed partial class GoRelay : IAsyncDisposable
    {
        private readonly Process _proc;
        private readonly string _dir;
        private readonly System.Text.StringBuilder _out = new();

        private GoRelay(Process proc, string dir, RelayEndpoint ep)
        {
            _proc = proc; _dir = dir; Endpoint = ep;
        }

        public RelayEndpoint Endpoint { get; private set; }
        public string Output { get { lock (_out) return _out.ToString(); } }

        public static async Task<GoRelay?> StartAsync()
        {
            string relayDir = FindRelayDir();
            string dir = Directory.CreateTempSubdirectory("foxirelay").FullName;
            string bin = Path.Combine(dir, OperatingSystem.IsWindows() ? "relay.exe" : "relay");

            Process? build;
            try
            {
                build = Process.Start(new ProcessStartInfo("go", ["build", "-o", bin, "."])
                {
                    WorkingDirectory = relayDir, RedirectStandardError = true, UseShellExecute = false,
                });
            }
            catch (System.ComponentModel.Win32Exception) { return null; } // go kurulu değil
            if (build is null) return null;
            string err = await build.StandardError.ReadToEndAsync();
            await build.WaitForExitAsync();
            Assert.True(build.ExitCode == 0, "go build başarısız: " + err);

            int port;
            using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; }

            var p = Process.Start(new ProcessStartInfo(bin, ["-addr", $"127.0.0.1:{port}", "-state", Path.Combine(dir, "state")])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            })!;
            var pinTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var relay = new GoRelay(p, dir, new RelayEndpoint("127.0.0.1", port, ""));
            void OnLine(string? line)
            {
                if (line is null) return;
                lock (relay._out) relay._out.AppendLine(line);
                var m = PinRegex().Match(line);
                if (m.Success) pinTcs.TrySetResult(m.Groups[1].Value);
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            string pin = await pinTcs.Task.WaitAsync(TimeSpan.FromSeconds(20));
            relay.Endpoint = new RelayEndpoint("127.0.0.1", port, pin);
            await WaitForPortAsync(port);
            return relay;
        }

        private static async Task WaitForPortAsync(int port)
        {
            for (int i = 0; i < 50; i++)
            {
                try { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, port); return; }
                catch (SocketException) { await Task.Delay(100); }
            }
            throw new TimeoutException("relay portu açılmadı");
        }

        private static string FindRelayDir()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "relay", "go.mod"))) d = d.Parent;
            return Path.Combine(d?.FullName ?? throw new DirectoryNotFoundException("relay/ bulunamadı"), "relay");
        }

        [GeneratedRegex("pin: ([0-9a-f]{64})")]
        private static partial Regex PinRegex();

        public async ValueTask DisposeAsync()
        {
            try { if (!_proc.HasExited) _proc.Kill(entireProcessTree: true); await _proc.WaitForExitAsync(); }
            catch (InvalidOperationException) { }
            _proc.Dispose();
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }
    }
}
