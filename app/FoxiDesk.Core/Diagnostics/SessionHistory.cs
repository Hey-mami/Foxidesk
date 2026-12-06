using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Diagnostics;

/// <summary>S5-3: oturumun yönü. Gelen = bu bilgisayara bağlanıldı (host); giden = bu bilgisayar bağlandı (viewer).</summary>
public enum SessionDirection { Incoming, Outgoing }

/// <summary>
/// S5-3: oturum geçmişi kaydı (yalnızca meta veri). İçerik (ekran, yazılan metin, pano, dosya adı) YOKTUR.
/// <see cref="Features"/> yalnızca <see cref="SessionFeatures"/> sözlüğündeki kodlardır.
/// </summary>
public sealed record SessionRecord(
    DateTimeOffset Start,
    DateTimeOffset End,
    SessionDirection Direction,
    string PeerId,
    string PeerName,
    IReadOnlyList<string> Features,
    string EndReason)
{
    public TimeSpan Duration => End > Start ? End - Start : TimeSpan.Zero;
}

/// <summary>S5-3: oturum geçmişindeki özellik kodları (sabit sözlük; başka değer yazılmaz/okunmaz).</summary>
public static class SessionFeatures
{
    public const string View = "view";
    public const string Control = "control";
    public const string Clipboard = "clipboard";
    public const string File = "file";
    public const string Unattended = "unattended";
    public const string Shortcuts = "shortcuts";
    public const string Screenshot = "screenshot";
    public const string SystemInfo = "sysinfo";
    public const string Quality = "quality";
    public const string Lock = "lock";
    public const string Restart = "restart";
    public const string Sas = "sas";

    public static IReadOnlyList<string> All { get; } =
        [View, Control, Clipboard, File, Unattended, Shortcuts, Screenshot, SystemInfo, Quality, Lock, Restart, Sas];

    public static bool IsKnown(string? code) => code is not null && All.Contains(code);

    /// <summary>Kullanıcıya gösterilen Türkçe ad.</summary>
    public static string Label(string code) => code switch
    {
        View => "ekran",
        Control => "kontrol",
        Clipboard => "pano",
        File => "dosya",
        Unattended => "katılımsız",
        Shortcuts => "kısayollar",
        Screenshot => "ekran görüntüsü",
        SystemInfo => "sistem bilgisi",
        Quality => "kalite ayarı",
        Lock => "kilitleme",
        Restart => "yeniden başlatma",
        Sas => "Ctrl+Alt+Del",
        _ => code,
    };

    /// <summary>Bilinen kodlar, sözlük sırasıyla ve tekrarsız.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string?>? codes)
    {
        if (codes is null) return [];
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in codes)
        {
            if (IsKnown(c)) set.Add(c!);
        }
        return [.. All.Where(set.Contains)];
    }
}

internal sealed class SessionRecordDto
{
    public int? V { get; set; }
    public DateTimeOffset? Start { get; set; }
    public DateTimeOffset? End { get; set; }
    public string? Dir { get; set; }
    public string? PeerId { get; set; }
    public string? PeerName { get; set; }
    public List<string>? Features { get; set; }
    public string? Reason { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    MaxDepth = 4,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(SessionRecordDto))]
internal sealed partial class SessionHistoryJsonContext : JsonSerializerContext;

/// <summary>
/// S5-3: yerel oturum geçmişi (JSON Lines; %LOCALAPPDATA%\&lt;Ürün&gt;\session-history.jsonl). Her iki taraf kendi
/// bilgisayarına yazar; ağa gönderilmez. Dosya büyürse en eski kayıtlar atılır. Okurken bozuk satırlar atlanır,
/// metinler temizlenir (dosyayı aynı kullanıcı düzenleyebilir; yine de düşman kabul edilir).
/// </summary>
public sealed class SessionHistoryStore
{
    public const int MaxRecords = 1000;
    public const long MaxFileBytes = 1024 * 1024;
    private const int MaxLineChars = 4096;
    private const int MaxPeerIdChars = 64;
    private static readonly Lock FileLock = new();
    private readonly string _path;

    public SessionHistoryStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    /// <summary>%LOCALAPPDATA%\&lt;Ürün&gt;\session-history.jsonl</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), Brand.ProductName, "session-history.jsonl");

    public string FilePath => _path;

    /// <summary>Kayıt ekler. G/Ç hataları yutulmaz (çağıran günlüğe yazar).</summary>
    public void Append(SessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var line = Serialize(record);
        lock (FileLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.AppendAllText(_path, line + "\n", Encoding.UTF8);
            if (new FileInfo(_path).Length > MaxFileBytes)
                Compact();
        }
    }

    /// <summary>Kayıtlar, en yenisi başta. Dosya yoksa boş.</summary>
    public IReadOnlyList<SessionRecord> ReadAll()
    {
        string[] lines;
        lock (FileLock)
        {
            if (!File.Exists(_path)) return [];
            lines = File.ReadAllLines(_path, Encoding.UTF8);
        }
        var list = new List<SessionRecord>(Math.Min(lines.Length, MaxRecords));
        for (int i = lines.Length - 1; i >= 0 && list.Count < MaxRecords; i--)
        {
            if (TryParse(lines[i], out var r)) list.Add(r);
        }
        return list;
    }

    public void Clear()
    {
        lock (FileLock)
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
    }

    private void Compact()
    {
        var keep = File.ReadAllLines(_path, Encoding.UTF8)
            .Where(l => l.Length is > 0 and <= MaxLineChars)
            .TakeLast(MaxRecords / 2)
            .ToArray();
        var tmp = _path + ".tmp";
        File.WriteAllLines(tmp, keep, Encoding.UTF8);
        File.Move(tmp, _path, overwrite: true);
    }

    public static string Serialize(SessionRecord r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return JsonSerializer.Serialize(new SessionRecordDto
        {
            V = 1,
            Start = r.Start,
            End = r.End,
            Dir = r.Direction == SessionDirection.Incoming ? "in" : "out",
            PeerId = CleanId(r.PeerId),
            PeerName = TextSanitizer.DisplayName(r.PeerName),
            Features = [.. SessionFeatures.Normalize(r.Features)],
            Reason = TextSanitizer.ReasonCode(r.EndReason),
        }, SessionHistoryJsonContext.Default.SessionRecordDto);
    }

    public static bool TryParse(string? line, out SessionRecord record)
    {
        record = null!;
        if (string.IsNullOrWhiteSpace(line) || line.Length > MaxLineChars) return false;
        SessionRecordDto? d;
        try
        {
            d = JsonSerializer.Deserialize(line, SessionHistoryJsonContext.Default.SessionRecordDto);
        }
        catch (JsonException)
        {
            return false;
        }
        if (d is not { V: 1, Start: { } start, End: { } end, Dir: "in" or "out" }) return false;
        record = new SessionRecord(start, end < start ? start : end,
            d.Dir == "in" ? SessionDirection.Incoming : SessionDirection.Outgoing,
            CleanId(d.PeerId), TextSanitizer.DisplayName(d.PeerName), SessionFeatures.Normalize(d.Features),
            TextSanitizer.ReasonCode(d.Reason));
        return true;
    }

    private static string CleanId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var sb = new StringBuilder(Math.Min(id.Length, MaxPeerIdChars));
        foreach (var c in id)
        {
            if (sb.Length >= MaxPeerIdChars) break;
            if (char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-' or ' ') sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    // ── CSV ─────────────────────────────────────────────────────────────────
    /// <summary>
    /// CSV (UTF-8, ayraç ';' — Türkçe Excel). Formül enjeksiyonuna karşı '=', '+', '-', '@', sekme ve CR ile başlayan
    /// hücrelerin başına ' eklenir; tırnaklar ikilenir.
    /// </summary>
    public static string ToCsv(IEnumerable<SessionRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var sb = new StringBuilder();
        sb.Append("Başlangıç;Bitiş;Süre (sn);Yön;Cihaz ID;Ad;Kullanılan özellikler;Bitiş nedeni\r\n");
        foreach (var r in records)
        {
            Cell(sb, r.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)); sb.Append(';');
            Cell(sb, r.End.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)); sb.Append(';');
            Cell(sb, ((long)r.Duration.TotalSeconds).ToString(CultureInfo.InvariantCulture)); sb.Append(';');
            Cell(sb, r.Direction == SessionDirection.Incoming ? "Gelen" : "Giden"); sb.Append(';');
            Cell(sb, r.PeerId); sb.Append(';');
            Cell(sb, r.PeerName); sb.Append(';');
            Cell(sb, string.Join(", ", r.Features.Select(SessionFeatures.Label))); sb.Append(';');
            Cell(sb, r.EndReason);
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>Tek CSV hücresi (formül öneki + tırnaklama).</summary>
    public static string CsvCell(string? value)
    {
        var sb = new StringBuilder();
        Cell(sb, value);
        return sb.ToString();
    }

    private static void Cell(StringBuilder sb, string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            v = "'" + v;
        sb.Append('"').Append(v.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
    }
}

/// <summary>
/// S5-3: süren bir oturumun geçmiş kaydını toplar (iş parçacığı güvenli). <see cref="Finish"/> bir kez yazar.
/// </summary>
public sealed class SessionHistoryRecorder
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _features = new(StringComparer.Ordinal);
    private readonly SessionHistoryStore? _store;
    private readonly DateTimeOffset _start;
    private readonly SessionDirection _direction;
    private readonly string _peerId;
    private readonly string _peerName;
    private bool _done;

    public SessionHistoryRecorder(SessionHistoryStore? store, SessionDirection direction, string peerId, string peerName,
        DateTimeOffset start)
    {
        _store = store;
        _direction = direction;
        _peerId = peerId ?? "";
        _peerName = peerName ?? "";
        _start = start;
    }

    public void Use(string feature)
    {
        if (!SessionFeatures.IsKnown(feature)) return;
        lock (_lock) _features.Add(feature);
    }

    /// <summary>Kaydı oluşturur ve (depo varsa) yazar. İkinci çağrı null döner. G/Ç hatası günlüğe yazılır.</summary>
    public SessionRecord? Finish(DateTimeOffset end, string reason)
    {
        SessionRecord r;
        lock (_lock)
        {
            if (_done) return null;
            _done = true;
            r = new SessionRecord(_start, end, _direction, _peerId, _peerName, SessionFeatures.Normalize(_features), reason);
        }
        try
        {
            _store?.Append(r);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CoreLog.Warn("Oturum geçmişi yazılamadı: " + ex.GetType().Name);
        }
        return r;
    }
}
