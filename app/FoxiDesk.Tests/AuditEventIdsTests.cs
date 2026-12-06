using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S6-4: Olay Günlüğü kimlikleri kararlı, ileti yalnızca meta veri ve satır enjeksiyonuna kapalı.</summary>
public sealed class AuditEventIdsTests
{
    [Theory]
    [InlineData("request", 1100)]
    [InlineData("accept", 1101)]
    [InlineData("reject", 1102)]
    [InlineData("start", 1103)]
    [InlineData("end", 1104)]
    [InlineData("unattended_ok", 1111)]
    [InlineData("unattended_fail", 1112)]
    [InlineData("file_received", 1120)]
    [InlineData("restart", 1131)]
    [InlineData("error", 1190)]
    [InlineData("bilinmeyen_olay", 1199)]
    public void Ids_are_stable(string name, int id) => Assert.Equal(id, AuditEventIds.For(name).Id);

    [Fact]
    public void Ids_are_unique_and_in_range()
    {
        var ids = AuditEventIds.All.Values.Select(v => v.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, i => Assert.InRange(i, 1100, 1198));
        Assert.Equal(1000, AuditEventIds.ServiceStarted);
        Assert.Equal(1001, AuditEventIds.ServiceStopped);
        Assert.Equal(AuditLevel.Warning, AuditEventIds.For("unattended_fail").Level);
    }

    [Fact]
    public void Format_is_key_value_metadata_without_injected_lines()
    {
        var e = new AuditEvent(DateTimeOffset.Parse("2026-12-06T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            "unattended_ok", "Ali\r\nevent=sahte", new string('a', 64), new Permissions(true, true, false), TimeSpan.FromSeconds(2), "domain")
        {
            SessionId = "s1", User = "CORP\\ali", UserSid = "S-1-5-21-1-2-3-1105",
        };
        string m = AuditEventIds.Format(e);
        var lines = m.TrimEnd('\n').Split('\n');
        Assert.Single(lines, l => l.StartsWith("event=", StringComparison.Ordinal));
        Assert.Contains("event=unattended_ok", lines);
        Assert.Contains("peer=Alievent=sahte", lines);
        Assert.Contains("user=CORP\\ali", lines);
        Assert.Contains("userSid=S-1-5-21-1-2-3-1105", lines);
        Assert.Contains("perms=view,control", lines);
        Assert.Contains("durationMs=2000", lines);
        Assert.Contains("detail=domain", lines);
        Assert.Contains(lines, l => l.StartsWith("peerId=", StringComparison.Ordinal));
        Assert.True(AuditEventIds.Format(e with { PeerName = new string('x', 5000) }).Length < 2000);
    }

    [Fact]
    public void Composite_writes_all_targets_even_if_one_throws()
    {
        var a = new MemoryAuditLog();
        var b = new MemoryAuditLog();
        var log = new CompositeAuditLog(a, new ThrowingLog(), b);
        log.Write(new AuditEvent(DateTimeOffset.UtcNow, "start", null, null, null, null, null));
        Assert.Single(a.Events);
        Assert.Single(b.Events);
    }

    private sealed class ThrowingLog : IAuditLog
    {
        public void Write(AuditEvent e) => throw new IOException("disk dolu");
    }
}
