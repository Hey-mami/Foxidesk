using System.Text.Json;
using System.Text.Json.Serialization;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Protocol;

// S5-3: oturum araçları mesajları (docs/protocol.md §4.5). Decode* yükü düşman kabul eder: biçim hatası
// ProtocolException; metinler temizlenir/kısaltılır, diziler sınırlanır. Sayılar negatifse 0'a çekilir.

internal sealed class ToolsInfoDto
{
    public bool? Restart { get; set; }
    public bool? Lock { get; set; }
    public bool? Sysinfo { get; set; }
    public string? Mac { get; set; }
}

internal sealed class SysInfoDto
{
    public string? Os { get; set; }
    public string? Machine { get; set; }
    public string? User { get; set; }
    public string? Cpu { get; set; }
    public int? Cores { get; set; }
    public long? RamTotal { get; set; }
    public long? RamFree { get; set; }
    public List<DiskDto>? Disks { get; set; }
    public List<DisplayDto>? Displays { get; set; }
    public long? Uptime { get; set; }
    public List<string>? Ips { get; set; }
}

internal sealed class DiskDto
{
    public string? Name { get; set; }
    public long? Total { get; set; }
    public long? Free { get; set; }
}

internal sealed class DisplayDto
{
    public string? Name { get; set; }
    public int? W { get; set; }
    public int? H { get; set; }
    public bool? Primary { get; set; }
}

internal sealed class QualityDto
{
    public string? Preset { get; set; }
    public int? Fps { get; set; }
    public int? Bitrate { get; set; }
    public int? Jpeg { get; set; }
}

internal sealed class RestartResultDto
{
    public bool? Ok { get; set; }
    public string? Reason { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    MaxDepth = 8,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(ToolsInfoDto))]
[JsonSerializable(typeof(SysInfoDto))]
[JsonSerializable(typeof(QualityDto))]
[JsonSerializable(typeof(RestartResultDto))]
internal sealed partial class ToolsJsonContext : JsonSerializerContext;

internal static class ToolMessages
{
    public const byte FirstCode = 0x70;
    public const byte LastCode = 0x7C;
    public const int MaxDisks = 26;
    public const int MaxDisplays = ProtocolLimits.MaxMonitors;
    public const int MaxIps = 16;
    public const int MaxTextChars = 128;

    /// <summary>S5-3'e ayrılmış aralık (0x70–0x7C). Bu aralıktaki bilinmeyen kodlar yok sayılır (ileri uyumluluk).</summary>
    public static bool IsToolMessage(MessageType t) => (byte)t is >= FirstCode and <= LastCode;

    // ── TOOLS_INFO ───────────────────────────────────────────────────────────
    public static byte[] EncodeToolsInfo(HostToolsInfo m) => JsonSerializer.SerializeToUtf8Bytes(new ToolsInfoDto
    {
        Restart = m.CanRestart,
        Lock = m.CanLock,
        Sysinfo = m.SystemInfo,
        Mac = m.MacAddress is { } mac && MacAddress.TryNormalize(mac, out var n) ? n : null,
    }, ToolsJsonContext.Default.ToolsInfoDto);

    public static HostToolsInfo DecodeToolsInfo(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, ToolsJsonContext.Default.ToolsInfoDto);
        // Bozuk MAC protokol ihlali değildir: yalnızca kullanılmaz.
        string? mac = d.Mac is { } m && MacAddress.TryNormalize(m, out var n) ? n : null;
        return new HostToolsInfo(d.Restart == true, d.Lock == true, d.Sysinfo == true, mac);
    }

    // ── SYSINFO ──────────────────────────────────────────────────────────────
    public static byte[] EncodeSysInfo(RemoteSystemInfo i) => JsonSerializer.SerializeToUtf8Bytes(new SysInfoDto
    {
        Os = Clip(i.Os),
        Machine = Clip(i.MachineName),
        User = i.UserName is null ? null : Clip(i.UserName),
        Cpu = Clip(i.Cpu),
        Cores = Math.Max(0, i.Cores),
        RamTotal = Math.Max(0, i.RamTotalBytes),
        RamFree = Math.Max(0, i.RamFreeBytes),
        Disks = [.. i.Disks.Take(MaxDisks).Select(x => new DiskDto { Name = Clip(x.Name), Total = Math.Max(0, x.TotalBytes), Free = Math.Max(0, x.FreeBytes) })],
        Displays = [.. i.Displays.Take(MaxDisplays).Select(x => new DisplayDto { Name = Clip(x.Name), W = Math.Max(0, x.Width), H = Math.Max(0, x.Height), Primary = x.Primary })],
        Uptime = (long)Math.Max(0, i.Uptime.TotalSeconds),
        Ips = [.. i.IpAddresses.Take(MaxIps).Select(Clip)],
    }, ToolsJsonContext.Default.SysInfoDto);

    public static RemoteSystemInfo DecodeSysInfo(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, ToolsJsonContext.Default.SysInfoDto);
        if (d.Os is null || d.Machine is null)
            throw new ProtocolException("SYSINFO alanları eksik.");
        if (d.Disks is { Count: > MaxDisks } || d.Displays is { Count: > MaxDisplays } || d.Ips is { Count: > MaxIps })
            throw new ProtocolException("SYSINFO dizisi çok uzun.");
        return new RemoteSystemInfo(
            Text(d.Os),
            Text(d.Machine),
            d.User is null ? null : Text(d.User),
            Text(d.Cpu),
            Math.Clamp(d.Cores ?? 0, 0, 4096),
            NonNegative(d.RamTotal),
            NonNegative(d.RamFree),
            [.. (d.Disks ?? []).Select(x => new RemoteDisk(Text(x?.Name), NonNegative(x?.Total), NonNegative(x?.Free)))],
            [.. (d.Displays ?? []).Select(x => new RemoteDisplay(Text(x?.Name), Math.Clamp(x?.W ?? 0, 0, 99999), Math.Clamp(x?.H ?? 0, 0, 99999), x?.Primary == true))],
            TimeSpan.FromSeconds(Math.Clamp(d.Uptime ?? 0, 0, 100L * 365 * 24 * 3600)),
            [.. (d.Ips ?? []).Select(x => Text(x))]);
    }

    // ── QUALITY_PREF / QUALITY_STATE ─────────────────────────────────────────
    public static string PresetName(QualityPreset p) => p switch
    {
        QualityPreset.BestQuality => "quality",
        QualityPreset.Fastest => "speed",
        _ => "balanced",
    };

    /// <summary>Bilinmeyen ad → Dengeli (ileri uyumluluk; protokol ihlali değil).</summary>
    public static QualityPreset ParsePreset(string? s) => s switch
    {
        "quality" => QualityPreset.BestQuality,
        "speed" => QualityPreset.Fastest,
        _ => QualityPreset.Balanced,
    };

    public static byte[] EncodeQualityPref(QualityPreset p) =>
        JsonSerializer.SerializeToUtf8Bytes(new QualityDto { Preset = PresetName(p) }, ToolsJsonContext.Default.QualityDto);

    public static QualityPreset DecodeQualityPref(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, ToolsJsonContext.Default.QualityDto);
        if (d.Preset is null)
            throw new ProtocolException("QUALITY_PREF alanı eksik.");
        return ParsePreset(d.Preset);
    }

    public static byte[] EncodeQualityState(QualityState s) => JsonSerializer.SerializeToUtf8Bytes(new QualityDto
    {
        Preset = PresetName(s.Preset), Fps = s.Fps, Bitrate = s.BitrateBps, Jpeg = s.JpegQuality,
    }, ToolsJsonContext.Default.QualityDto);

    public static QualityState DecodeQualityState(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, ToolsJsonContext.Default.QualityDto);
        if (d.Preset is null)
            throw new ProtocolException("QUALITY_STATE alanı eksik.");
        return new QualityState(ParsePreset(d.Preset), Math.Clamp(d.Fps ?? 0, 0, 1000),
            Math.Clamp(d.Bitrate ?? 0, 0, ProtocolLimits.MaxVideoBitrate), Math.Clamp(d.Jpeg ?? 0, 0, 100));
    }

    // ── RESTART_RESULT ───────────────────────────────────────────────────────
    public static byte[] EncodeRestartResult(RestartResult r) => JsonSerializer.SerializeToUtf8Bytes(new RestartResultDto
    {
        Ok = r.Ok, Reason = r.Ok ? null : r.Reason,
    }, ToolsJsonContext.Default.RestartResultDto);

    public static RestartResult DecodeRestartResult(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, ToolsJsonContext.Default.RestartResultDto);
        if (d.Ok is not bool ok)
            throw new ProtocolException("RESTART_RESULT alanı eksik.");
        return new RestartResult(ok, ok ? null : TextSanitizer.ReasonCode(d.Reason));
    }

    private static string Clip(string s) => s.Length <= MaxTextChars ? s : s[..MaxTextChars];

    private static string Text(string? s) => TextSanitizer.DisplayName(s, MaxTextChars);

    private static long NonNegative(long? v) => Math.Max(0, v ?? 0);
}
