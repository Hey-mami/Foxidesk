using System.Text;
using FoxiDesk.Core.Diagnostics;

namespace FoxiDesk.Tests;

/// <summary>S5-3: oturum geçmişi (JSON Lines) — yalnızca meta veri, düşman dosya, CSV formül enjeksiyonu.</summary>
public sealed class SessionHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fd-hist-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private string FilePath => Path.Combine(_dir, "sub", "session-history.jsonl");

    private static SessionRecord Sample(string name = "Ayşe", SessionDirection dir = SessionDirection.Outgoing) => new(
        new DateTimeOffset(2026, 11, 12, 14, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 12, 14, 18, 30, TimeSpan.Zero),
        dir, "482913075", name, [SessionFeatures.Control, SessionFeatures.View, "keylogger", SessionFeatures.Control], "closed");

    [Fact]
    public void Roundtrip_keeps_metadata_and_drops_unknown_features()
    {
        var store = new SessionHistoryStore(FilePath);
        store.Append(Sample());
        store.Append(Sample("Mehmet", SessionDirection.Incoming));
        var all = store.ReadAll();
        Assert.Equal(2, all.Count);
        Assert.Equal("Mehmet", all[0].PeerName); // en yenisi başta
        Assert.Equal(SessionDirection.Incoming, all[0].Direction);
        var r = all[1];
        Assert.Equal("482913075", r.PeerId);
        Assert.Equal([SessionFeatures.View, SessionFeatures.Control], r.Features);
        Assert.Equal(TimeSpan.FromSeconds(18 * 60 + 30), r.Duration);
        Assert.Equal("closed", r.EndReason);
    }

    [Fact]
    public void Line_contains_no_unexpected_fields()
    {
        var line = SessionHistoryStore.Serialize(Sample());
        Assert.DoesNotContain("keylogger", line, StringComparison.Ordinal);
        foreach (var key in new[] { "\"v\"", "\"start\"", "\"end\"", "\"dir\"", "\"peerId\"", "\"peerName\"", "\"features\"", "\"reason\"" })
            Assert.Contains(key, line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"v\":2,\"start\":\"2026-01-01T00:00:00Z\",\"end\":\"2026-01-01T00:00:00Z\",\"dir\":\"in\"}")]
    [InlineData("{\"v\":1,\"start\":\"2026-01-01T00:00:00Z\",\"end\":\"2026-01-01T00:00:00Z\",\"dir\":\"sideways\"}")]
    [InlineData("{\"v\":1,\"end\":\"2026-01-01T00:00:00Z\",\"dir\":\"in\"}")]
    [InlineData("{\"v\":\"1\",\"start\":\"2026-01-01T00:00:00Z\",\"end\":\"2026-01-01T00:00:00Z\",\"dir\":\"in\"}")]
    public void Bad_lines_are_skipped(string line) => Assert.False(SessionHistoryStore.TryParse(line, out _));

    [Fact]
    public void Hostile_text_in_file_is_sanitized()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath,
            "{\"v\":1,\"start\":\"2026-01-01T10:00:00Z\",\"end\":\"2026-01-01T09:00:00Z\",\"dir\":\"in\",\"peerId\":\"12<script>\\u0000\"," +
            "\"peerName\":\"a\\u202Eb\\nc\",\"features\":[\"view\",\"x\"],\"reason\":\"Bad Reason!\"}\n garbage \n", Encoding.UTF8);
        var r = Assert.Single(new SessionHistoryStore(FilePath).ReadAll());
        Assert.Equal("12script", r.PeerId);
        Assert.DoesNotContain('‮', r.PeerName);
        Assert.DoesNotContain('\n', r.PeerName);
        Assert.Equal(TimeSpan.Zero, r.Duration); // bitiş < başlangıç → 0
        Assert.Equal([SessionFeatures.View], r.Features);
        Assert.Matches("^[a-z0-9_]+$", r.EndReason);
    }

    [Fact]
    public void Store_is_compacted_when_too_large()
    {
        var store = new SessionHistoryStore(FilePath);
        var big = Sample(new string('x', 60));
        var lineBytes = Encoding.UTF8.GetByteCount(SessionHistoryStore.Serialize(big)) + 1;
        var count = (int)(SessionHistoryStore.MaxFileBytes / lineBytes) + 5;
        for (int i = 0; i < count; i++) store.Append(big);
        Assert.True(new FileInfo(FilePath).Length <= SessionHistoryStore.MaxFileBytes);
        Assert.InRange(store.ReadAll().Count, 1, SessionHistoryStore.MaxRecords);
    }

    [Fact]
    public void Clear_removes_file()
    {
        var store = new SessionHistoryStore(FilePath);
        store.Append(Sample());
        store.Clear();
        Assert.Empty(store.ReadAll());
    }

    [Theory]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-2+3", "\"'-2+3\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("\tx", "\"'\tx\"")]
    [InlineData("Ayşe", "\"Ayşe\"")]
    [InlineData("a;b", "\"a;b\"")]
    public void Csv_cells_are_quoted_and_formula_prefixed(string value, string expected) =>
        Assert.Equal(expected, SessionHistoryStore.CsvCell(value));

    [Fact]
    public void Csv_has_header_and_one_row_per_record()
    {
        var csv = SessionHistoryStore.ToCsv([Sample("=cmd"), Sample()]);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("Başlangıç;", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"'=cmd\"", lines[1], StringComparison.Ordinal);
        Assert.Contains("\"1110\"", lines[1], StringComparison.Ordinal); // 18 dk 30 sn
        Assert.Contains("kontrol", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void Recorder_writes_once()
    {
        var store = new SessionHistoryStore(FilePath);
        var rec = new SessionHistoryRecorder(store, SessionDirection.Incoming, "ab12", "Ali", DateTimeOffset.Now.AddMinutes(-1));
        rec.Use(SessionFeatures.Restart);
        rec.Use("nonsense");
        Assert.NotNull(rec.Finish(DateTimeOffset.Now, "restart"));
        Assert.Null(rec.Finish(DateTimeOffset.Now, "closed"));
        var r = Assert.Single(store.ReadAll());
        Assert.Equal([SessionFeatures.Restart], r.Features);
        Assert.Equal("restart", r.EndReason);
    }

    [Fact]
    public void Recorder_without_store_does_not_throw()
    {
        var rec = new SessionHistoryRecorder(null, SessionDirection.Outgoing, "1", "x", DateTimeOffset.Now);
        Assert.NotNull(rec.Finish(DateTimeOffset.Now, "closed"));
    }
}
