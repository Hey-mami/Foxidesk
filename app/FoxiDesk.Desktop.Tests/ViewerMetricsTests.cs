using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Viewer.Logic;
using static FoxiDesk.Desktop.Viewer.Logic.KeyTranslator;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S7 (P1): viewer ölçüm toplayıcı, panel satırları, CSV ve Ctrl+Shift+D.</summary>
public class ViewerMetricsTests
{
    private sealed class NoLookahead : IKeyLookahead
    {
        public bool NextIsSameTimeRightAltDown() => false;
        public PeekedChar PeekChar() => PeekedChar.None;
    }

    private static readonly VideoStats Host = new(true, true, 60, 4200, 8900, 6_400_000, 8_000_000, 2, 1, 5, 4, 31, 13_300);

    [Fact]
    public void Take_averages_and_resets()
    {
        var m = new ViewerMetrics();
        _ = m.Take(TimeSpan.FromSeconds(1), null, null, "h264"); // pencere başlar
        m.OnArrived(1000);
        m.OnArrived(3000);
        m.OnDecoded(1, 2);
        m.OnDecoded(3, 6);
        m.OnRendered(1);
        m.OnRendered(3);
        m.OnDropped();
        m.OnHostStats(Host);
        var s = m.Take(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(40), false, "h264");
        Assert.Equal(2, s.QueueAvgMs);
        Assert.Equal(4, s.DecodeAvgMs);
        Assert.Equal(6, s.DecodeMaxMs);
        Assert.Equal(2, s.RenderAvgMs);
        Assert.Equal(2, s.FramesShown);
        Assert.Equal(2, s.FramesArrived);
        Assert.Equal(1, s.Dropped);
        Assert.Equal(32_000, s.ReceivedBps);
        Assert.Same(Host, s.Host);
        var next = m.Take(TimeSpan.FromSeconds(3), null, false, "h264");
        Assert.Equal((0, 0, 0.0), (next.FramesShown, next.Dropped, next.DecodeAvgMs));
        Assert.Same(Host, next.Host); // son host ölçümü korunur
    }

    [Fact]
    public void Rows_are_turkish_and_cover_all_fields()
    {
        var rows = new MetricsSnapshot(12, Host, 38, 0.6, 3.4, 7.9, 1.8, 58, 60, 1, 6_200_000, false, "h264").Rows();
        var map = rows.ToDictionary(r => r.Label, r => r.Value);
        Assert.Equal("H.264 · donanım", map["Kodlayıcı"]);
        Assert.Equal("4,2 ms ort · 8,9 ms en çok", map["Kodlama (karşı taraf)"]);
        Assert.Equal("38 ms · taban 31 ms", map["Ağ (gidiş-dönüş)"]);
        Assert.Equal("3,4 ms ort · 7,9 ms en çok · yazılım", map["Çözme"]);
        Assert.Equal("58 gösterilen · 60 gönderilen", map["Kare hızı"]);
        Assert.Equal("6,2 Mbit/sn · hedef 8,0 Mbit/sn", map["Veri hızı"]);
        Assert.Equal("1 viewer · 2 bekleyen (host)", map["Düşen kare"]);
        Assert.Equal("en çok 4 / pencere 5", map["Uçuştaki kare"]);
        var old = new MetricsSnapshot(1, null, null, 0, 0, 0, 0, 0, 0, 0, 0, null, "jpeg-tiles").Rows();
        Assert.Contains(old, r => r.Value == "Bilinmiyor (eski sürüm)");
    }

    [Fact]
    public void Csv_line_has_only_numbers_and_matches_header()
    {
        var line = new MetricsSnapshot(12.5, Host, 38, 0.6, 3.4, 7.9, 1.8, 58, 60, 1, 6_250_000, false, "h264").CsvLine();
        var cols = line.Split(',');
        Assert.Equal(MetricsSnapshot.CsvHeader.Split(',').Length, cols.Length);
        Assert.Equal("12.5", cols[0]);
        Assert.Equal("4.2", cols[1]);
        Assert.Equal("h264", cols[^1]);
        Assert.All(cols[..^1], c => Assert.True(c.Length == 0 || double.TryParse(c, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out _), c));
    }

    [Fact]
    public void Ctrl_shift_d_toggles_stats_and_is_not_sent_remote()
    {
        var t = new KeyTranslator { InputEnabled = true };
        var keys = new List<(ushort, bool, bool)>();
        int toggles = 0;
        t.Key += (s, u, e) => keys.Add((s, u, e));
        t.StatsToggle += () => toggles++;
        var q = new NoLookahead();
        t.HandleKey(WM_KEYDOWN, 0x11, MakeLParam(ScanCtrl, false, false), q);
        t.HandleKey(WM_KEYDOWN, 0x10, MakeLParam(ScanLShift, false, false), q);
        Assert.True(t.HandleKey(WM_KEYDOWN, VK_D, MakeLParam(0x20, false, false), q));
        Assert.True(t.HandleKey(WM_KEYUP, VK_D, MakeLParam(0x20, false, true), q));
        t.HandleKey(WM_KEYUP, 0x10, MakeLParam(ScanLShift, false, true), q);
        t.HandleKey(WM_KEYUP, 0x11, MakeLParam(ScanCtrl, false, true), q);
        Assert.Equal(1, toggles);
        Assert.DoesNotContain(keys, k => k.Item1 == 0x20);
        Assert.Equal(4, keys.Count); // Ctrl ve Shift bas/bırak gider

        // Yalnız D: uzağa gider.
        t.HandleKey(WM_KEYDOWN, VK_D, MakeLParam(0x20, false, false), q);
        t.HandleKey(WM_KEYUP, VK_D, MakeLParam(0x20, false, true), q);
        Assert.Equal(1, toggles);
        Assert.Equal(2, keys.Count(k => k.Item1 == 0x20));
    }
}
