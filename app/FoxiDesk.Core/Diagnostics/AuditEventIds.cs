using System.Globalization;
using System.Text;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Core.Diagnostics;

/// <summary>S6-4: Olay Günlüğü düzeyi (platformdan bağımsız).</summary>
public enum AuditLevel { Information, Warning }

/// <summary>
/// S6-4: denetim olaylarının Windows Olay Günlüğü kimlikleri. KARARLI: SIEM kuralları bu numaralara yazılır; bir numara
/// asla başka anlama verilmez (yeni olay = yeni numara). Liste: docs/kurumsal-dagitim.md "Olay kimlikleri".
/// İleti yalnızca meta veridir (anahtar=değer satırları); ekran/tuş/pano/dosya içeriği, şifre, belirteç asla yoktur.
/// </summary>
public static class AuditEventIds
{
    public const int ServiceStarted = 1000;
    public const int ServiceStopped = 1001;
    public const int Other = 1199;

    private static readonly Dictionary<string, (int Id, AuditLevel Level)> Map = new(StringComparer.Ordinal)
    {
        ["request"] = (1100, AuditLevel.Information),
        ["accept"] = (1101, AuditLevel.Information),
        ["reject"] = (1102, AuditLevel.Information),
        ["start"] = (1103, AuditLevel.Information),
        ["end"] = (1104, AuditLevel.Information),
        ["permissions"] = (1105, AuditLevel.Information),
        ["unattended_request"] = (1110, AuditLevel.Information),
        ["unattended_ok"] = (1111, AuditLevel.Information),
        ["unattended_fail"] = (1112, AuditLevel.Warning),
        ["unattended_allow"] = (1113, AuditLevel.Information),
        ["file_received"] = (1120, AuditLevel.Information),
        ["file_rejected"] = (1121, AuditLevel.Warning),
        ["file_sent"] = (1122, AuditLevel.Information),
        ["file_send_failed"] = (1123, AuditLevel.Warning),
        ["file_browse"] = (1124, AuditLevel.Information),
        ["restart_request"] = (1130, AuditLevel.Information),
        ["restart"] = (1131, AuditLevel.Information),
        ["restart_denied"] = (1132, AuditLevel.Information),
        ["lock"] = (1133, AuditLevel.Information),
        ["sas"] = (1134, AuditLevel.Information),
        ["sysinfo"] = (1135, AuditLevel.Information),
        ["error"] = (1190, AuditLevel.Warning),
    };

    /// <summary>Tüm eşlemeler (belge/test için).</summary>
    public static IReadOnlyDictionary<string, (int Id, AuditLevel Level)> All => Map;

    public static (int Id, AuditLevel Level) For(string eventName) =>
        Map.TryGetValue(eventName ?? "", out var v) ? v : (Other, AuditLevel.Information);

    /// <summary>Olay Günlüğü iletisi: ilk satır Türkçe özet, ardından <c>anahtar=değer</c> satırları (SIEM ayrıştırır).</summary>
    public static string Format(AuditEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var sb = new StringBuilder();
        sb.Append(Brand.ProductName).Append(" denetim olayı: ").Append(Clean(e.Event)).Append('\n');
        Line(sb, "event", e.Event);
        Line(sb, "time", e.Time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Line(sb, "session", e.SessionId);
        Line(sb, "peer", e.PeerName);
        if (e.PeerFingerprintHex is { Length: 64 } fp)
        {
            Line(sb, "peerId", PeerId(fp));
            Line(sb, "fingerprint", fp);
        }
        Line(sb, "user", e.User);
        Line(sb, "userSid", e.UserSid);
        if (e.Permissions is { } p)
        {
            var perms = new List<string>();
            if (p.View) perms.Add("view");
            if (p.Control) perms.Add("control");
            if (p.Clipboard) perms.Add("clipboard");
            if (p.FileTransfer) perms.Add("file");
            if (p.FileRead) perms.Add("fileRead");
            Line(sb, "perms", perms.Count == 0 ? "none" : string.Join(',', perms));
        }
        if (e.Duration is { } d)
            Line(sb, "durationMs", ((long)d.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));
        Line(sb, "detail", e.Detail);
        return sb.ToString();
    }

    private static string PeerId(string fp)
    {
        try { return LanId.FromSpkiSha256(Convert.FromHexString(fp)); }
        catch (FormatException) { return ""; }
    }

    private static void Line(StringBuilder sb, string key, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        sb.Append(key).Append('=').Append(Clean(value)).Append('\n');
    }

    /// <summary>Satır sonu/denetim karakterleri atılır (sahte satır eklenemez), en fazla 512 karakter.</summary>
    private static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        var sb = new StringBuilder(Math.Min(s.Length, 512));
        foreach (char c in s)
        {
            if (sb.Length >= 512)
                break;
            var cat = char.GetUnicodeCategory(c);
            if (char.IsControl(c) || cat is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                continue;
            sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>S6-4: birden fazla denetim hedefine yazar (JSON satırları + Olay Günlüğü). Bir hedefin hatası diğerini durdurmaz.</summary>
public sealed class CompositeAuditLog(params IAuditLog[] targets) : IAuditLog
{
    public void Write(AuditEvent e)
    {
        foreach (var t in targets)
        {
            try { t.Write(e); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                CoreLog.Warn("audit target failed: " + t.GetType().Name, ex);
            }
        }
    }
}
