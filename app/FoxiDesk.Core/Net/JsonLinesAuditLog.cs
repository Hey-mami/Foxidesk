using System.Globalization;
using System.Text.Json;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

/// <summary>
/// Yerel denetim logu: her olay bir JSON satırı olarak dosyanın sonuna eklenir. İş parçacığı güvenli.
/// Yalnızca meta veri yazılır (zaman, olay, ad, parmak izi, izinler, süre, kısa ayrıntı kodu).
/// </summary>
public sealed class JsonLinesAuditLog : IAuditLog
{
    private readonly string _path;
    private readonly Lock _lock = new();

    public JsonLinesAuditLog(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    public void Write(AuditEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var dto = new AuditLineDto
        {
            Time = e.Time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            Event = e.Event,
            PeerName = e.PeerName,
            PeerFingerprint = e.PeerFingerprintHex,
            Permissions = e.Permissions is { } p
                ? new PermsDto { View = p.View, Control = p.Control, Clipboard = p.Clipboard, File = p.FileTransfer, FileRead = p.FileRead }
                : null,
            DurationMs = e.Duration is { } d ? (long)d.TotalMilliseconds : null,
            Detail = e.Detail,
            Session = e.SessionId,
            User = e.User,
            UserSid = e.UserSid,
        };
        // Serileştirici satır sonlarını kaçışlar; tek satır garanti.
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(dto, CoreJsonContext.Default.AuditLineDto);

        lock (_lock)
        {
            var opts = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read };
            if (!OperatingSystem.IsWindows())
                opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var fs = new FileStream(_path, opts);
            fs.Write(json);
            fs.WriteByte((byte)'\n');
        }
    }
}
