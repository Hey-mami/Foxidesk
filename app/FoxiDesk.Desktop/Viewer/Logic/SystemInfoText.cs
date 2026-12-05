using System.Globalization;
using System.Text;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>Sistem bilgisi penceresinde bir satır.</summary>
public sealed record SystemInfoRow(string Label, string Value);

/// <summary>
/// S5-3: uzak sistem bilgisinin Türkçe gösterimi ve panoya kopyalanacak düz metni. Değerler Core'da temizlenmiştir
/// (denetim karakteri yok, uzunluk sınırlı); burada yalnızca biçimlenir. Seri numarası ve kullanıcı listesi YOKTUR.
/// </summary>
public static class SystemInfoText
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static IReadOnlyList<SystemInfoRow> Rows(RemoteSystemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var rows = new List<SystemInfoRow>
        {
            new("Bilgisayar adı", Or(info.MachineName)),
            new("Oturumdaki kullanıcı", Or(info.UserName)),
            new("İşletim sistemi", Or(info.Os)),
            new("İşlemci", info.Cores > 0 ? $"{Or(info.Cpu)} ({info.Cores} çekirdek)" : Or(info.Cpu)),
            new("Bellek", info.RamTotalBytes > 0
                ? $"{FormatSize(info.RamTotalBytes)} ({FormatSize(info.RamFreeBytes)} boş)" : "—"),
        };
        foreach (var d in info.Disks)
            rows.Add(new($"Disk {d.Name}", $"{FormatSize(d.TotalBytes)} ({FormatSize(d.FreeBytes)} boş)"));
        for (int i = 0; i < info.Displays.Count; i++)
        {
            var m = info.Displays[i];
            rows.Add(new($"Ekran {i + 1}", $"{m.Width}×{m.Height}{(m.Primary ? " · birincil" : "")}"));
        }
        rows.Add(new("Açık kalma süresi", FormatUptime(info.Uptime)));
        rows.Add(new("IP adresleri", info.IpAddresses.Count == 0 ? "—" : string.Join(", ", info.IpAddresses)));
        return rows;
    }

    /// <summary>Panoya kopyalanacak metin ("Etiket: değer" satırları).</summary>
    public static string PlainText(RemoteSystemInfo info, string peerLabel)
    {
        var sb = new StringBuilder();
        sb.Append("Sistem bilgisi — ").Append(peerLabel).Append("\r\n");
        foreach (var r in Rows(info))
            sb.Append(r.Label).Append(": ").Append(r.Value).Append("\r\n");
        return sb.ToString();
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 GB";
        const double gb = 1024.0 * 1024 * 1024;
        var v = bytes / gb;
        return v >= 1000 ? string.Format(Tr, "{0:0.##} TB", v / 1024)
            : v >= 10 ? string.Format(Tr, "{0:0} GB", v)
            : string.Format(Tr, "{0:0.#} GB", v);
    }

    public static string FormatUptime(TimeSpan t)
    {
        if (t <= TimeSpan.Zero) return "—";
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} gün {t.Hours} sa";
        if (t.TotalHours >= 1) return $"{t.Hours} sa {t.Minutes} dk";
        return $"{Math.Max(1, t.Minutes)} dk";
    }

    private static string Or(string? s) => string.IsNullOrWhiteSpace(s) || s == "?" ? "—" : s;

    /// <summary>Ekran görüntüleri ve testler için örnek veri.</summary>
    public static RemoteSystemInfo Sample() => new(
        "Windows 11 Pro 23H2 (22631)", "MUHASEBE-PC", "ayse", "Intel(R) Core(TM) i5-1235U", 10,
        16L * 1024 * 1024 * 1024, 6_650_000_000,
        [new RemoteDisk(@"C:\", 512_110_190_592, 128_849_018_880), new RemoteDisk(@"D:\", 1_000_204_886_016, 702_000_000_000)],
        [new RemoteDisplay("Monitör 1", 1920, 1080, true), new RemoteDisplay("Monitör 2", 1280, 1024, false)],
        TimeSpan.FromHours(76.4), ["192.168.1.20"]);
}
