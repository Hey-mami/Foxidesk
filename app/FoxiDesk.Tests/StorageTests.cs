using System.Text.Json;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fd-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static byte[] Hash(byte b) => Enumerable.Repeat(b, 32).ToArray();

    [Fact]
    public void KnownHosts_tofu_flow_and_persistence()
    {
        string path = Path.Combine(_dir, "known_hosts.json");
        var kh = new FileKnownHosts(path);
        Assert.Equal(KnownHostResult.Unknown, kh.Check("482913075", Hash(1), out var e0));
        Assert.Null(e0);

        kh.Trust("482913075", Hash(1));
        Assert.Equal(KnownHostResult.Match, kh.Check("482913075", Hash(1), out _));
        Assert.Equal(KnownHostResult.Mismatch, kh.Check("482913075", Hash(2), out var expected));
        Assert.Equal(Hash(1), expected);

        var reloaded = new FileKnownHosts(path);
        Assert.Equal(KnownHostResult.Match, reloaded.Check("482913075", Hash(1), out _));
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(string.Concat(Enumerable.Repeat("01", 32)), doc.RootElement.GetProperty("hosts").GetProperty("482913075").GetString());
        Assert.Single(Directory.GetFiles(_dir)); // geçici dosya kalmadı
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void KnownHosts_is_thread_safe()
    {
        string path = Path.Combine(_dir, "kh.json");
        var kh = new FileKnownHosts(path);
        Parallel.For(0, 40, i => kh.Trust((100_000_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), Hash((byte)i)));
        var reloaded = new FileKnownHosts(path);
        for (int i = 0; i < 40; i++)
            Assert.Equal(KnownHostResult.Match, reloaded.Check((100_000_000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), Hash((byte)i), out _));
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("""{"version":1}""")]
    [InlineData("""{"version":1,"hosts":{"1":"zz"}}""")]
    public void KnownHosts_corrupt_file_throws_instead_of_trusting_everything(string content)
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, content);
        Assert.Throws<InvalidDataException>(() => new FileKnownHosts(path));
    }

    [Fact]
    public void AuditLog_appends_one_json_object_per_line()
    {
        string path = Path.Combine(_dir, "logs", "audit.jsonl");
        var log = new JsonLinesAuditLog(path);
        var t = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        log.Write(new AuditEvent(t, "request", "Ali\n\"x\"", "ab", null, null, null));
        log.Write(new AuditEvent(t, "end", "Ali", "ab", new Permissions(true, false, true), TimeSpan.FromSeconds(1.5), "user"));
        Parallel.For(0, 100, i => log.Write(new AuditEvent(t, "error", null, null, null, null, "e" + i)));

        var lines = File.ReadAllLines(path);
        Assert.Equal(102, lines.Length);
        foreach (var line in lines)
            JsonDocument.Parse(line).Dispose();
        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("request", first.RootElement.GetProperty("event").GetString());
        Assert.Equal("Ali\n\"x\"", first.RootElement.GetProperty("peerName").GetString());
        Assert.Equal("2026-01-02T03:04:05.0000000+00:00", first.RootElement.GetProperty("time").GetString());
        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal(1500, second.RootElement.GetProperty("durationMs").GetInt64());
        Assert.True(second.RootElement.GetProperty("permissions").GetProperty("clipboard").GetBoolean());
        Assert.False(second.RootElement.GetProperty("permissions").GetProperty("control").GetBoolean());
    }
}
