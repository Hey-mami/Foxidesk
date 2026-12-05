using System.Text.Json;
using FoxiDesk.Core.Identity;

namespace FoxiDesk.Core.Protocol;

/// <summary>S5-2: FS_LIST'teki bir öğe (kök listesinde <see cref="Label"/> dolu, <see cref="Dir"/> true).</summary>
internal sealed record FsEntry(string Name, bool Dir, ulong Size, long? Mtime, bool Link, string? Label);

internal sealed record FsListMessage(uint Req, bool Ok, string Path, IReadOnlyList<FsEntry> Entries, bool More, string? Reason);

internal sealed record FsFileMessage(uint Id, string Name, ulong Size);

internal sealed record FsEndMessage(uint Id, bool Ok, string? Sha256Hex, string? Reason);

/// <summary>
/// S5-2 mesajları (docs/protocol.md §4.2.1, kodlar 0x47–0x4F). Decode* yöntemleri yükü düşman kabul eder: biçim hatası
/// <see cref="ProtocolException"/>. Yol/ad doğrulaması ayrı (<see cref="RemotePathRules"/>, <see cref="FileNameRules"/>):
/// kötü yol protokol ihlali değil, "bad_path" sonucudur. FS_CHUNK, FILE_CHUNK ile aynı ikili düzeni kullanır
/// (<see cref="FileMessages.EncodeChunk"/>), FS_ACK FILE_ACK ile aynı JSON'u (<see cref="FileMessages.EncodeOffset"/>).
/// </summary>
internal static class FsMessages
{
    // ── FS_LIST_REQ ──────────────────────────────────────────────────────────
    public static byte[] EncodeListRequest(uint req, string path) =>
        JsonSerializer.SerializeToUtf8Bytes(new FsListRequestDto { Req = req, Path = path }, CoreJsonContext.Default.FsListRequestDto);

    public static (uint Req, string Path) DecodeListRequest(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FsListRequestDto);
        if (d.Req is not uint req || d.Path is not { } path)
            throw new ProtocolException("FS_LIST_REQ alanları eksik.");
        return (req, path);
    }

    // ── FS_LIST ──────────────────────────────────────────────────────────────
    public static byte[] EncodeList(FsListMessage m) => JsonSerializer.SerializeToUtf8Bytes(new FsListDto
    {
        Req = m.Req,
        Ok = m.Ok,
        Path = m.Path,
        Entries = m.Ok ? [.. m.Entries.Select(e => new FsEntryDto
        {
            Name = e.Name,
            Dir = e.Dir,
            Size = e.Dir ? null : e.Size,
            Mtime = e.Mtime,
            Link = e.Link ? true : null,
            Label = e.Label,
        })] : null,
        More = m.Ok && m.More ? true : null,
        Reason = m.Ok ? null : m.Reason,
    }, CoreJsonContext.Default.FsListDto);

    /// <summary>
    /// FS_LIST çözer. Her ad <see cref="FileNameRules.IsSafe"/> olmalı (host yalnızca güvenli adları gönderir; aksi protokol
    /// ihlali), en fazla <see cref="ProtocolLimits.MaxFsListEntries"/> öğe, etiket gösterim için temizlenir.
    /// </summary>
    public static FsListMessage DecodeList(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FsListDto, ProtocolLimits.MaxFsListBytes);
        if (d.Req is not uint req || d.Ok is not bool ok)
            throw new ProtocolException("FS_LIST alanları eksik.");
        if (!ok)
            return new FsListMessage(req, false, d.Path ?? "", [], false, TextSanitizer.ReasonCode(d.Reason));
        if (d.Path is not { } path || d.Entries is not { } list)
            throw new ProtocolException("FS_LIST alanları eksik.");
        if (list.Count > ProtocolLimits.MaxFsListEntries)
            throw new ProtocolException("FS_LIST çok fazla öğe.");
        var entries = new List<FsEntry>(list.Count);
        foreach (var e in list)
        {
            if (e?.Name is not { } name || !FileNameRules.IsSafe(name))
                throw new ProtocolException("FS_LIST öğe adı geçersiz.");
            bool dir = e.Dir == true;
            ulong size = dir ? 0 : e.Size ?? 0;
            string? label = e.Label is null ? null : TextSanitizer.DisplayName(e.Label, ProtocolLimits.MaxRootLabelChars);
            entries.Add(new FsEntry(name, dir, size, e.Mtime, e.Link == true, label));
        }
        return new FsListMessage(req, true, path, entries, d.More == true, null);
    }

    // ── FS_GET ───────────────────────────────────────────────────────────────
    public static byte[] EncodeGet(uint id, string path) =>
        JsonSerializer.SerializeToUtf8Bytes(new FsGetDto { Id = id, Path = path }, CoreJsonContext.Default.FsGetDto);

    public static (uint Id, string Path) DecodeGet(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FsGetDto);
        if (d.Id is not uint id || d.Path is not { } path)
            throw new ProtocolException("FS_GET alanları eksik.");
        return (id, path);
    }

    // ── FS_FILE ──────────────────────────────────────────────────────────────
    public static byte[] EncodeFile(FsFileMessage m) =>
        JsonSerializer.SerializeToUtf8Bytes(new FsFileDto { Id = m.Id, Name = m.Name, Size = m.Size }, CoreJsonContext.Default.FsFileDto);

    public static FsFileMessage DecodeFile(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FsFileDto);
        if (d.Id is not uint id || d.Name is not { } name || d.Size is not ulong size)
            throw new ProtocolException("FS_FILE alanları eksik.");
        return new FsFileMessage(id, name, size);
    }

    // ── FS_END ───────────────────────────────────────────────────────────────
    public static byte[] EncodeEnd(FsEndMessage m) => JsonSerializer.SerializeToUtf8Bytes(new FsEndDto
    {
        Id = m.Id,
        Ok = m.Ok,
        Sha256 = m.Ok ? m.Sha256Hex : null,
        Reason = m.Ok ? null : m.Reason,
    }, CoreJsonContext.Default.FsEndDto);

    public static FsEndMessage DecodeEnd(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FsEndDto);
        if (d.Id is not uint id || d.Ok is not bool ok)
            throw new ProtocolException("FS_END alanları eksik.");
        if (!ok)
            return new FsEndMessage(id, false, null, TextSanitizer.ReasonCode(d.Reason));
        if (d.Sha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit))
            throw new ProtocolException("FS_END sha256 geçersiz.");
        return new FsEndMessage(id, true, hash.ToLowerInvariant(), null);
    }

    // ── FS_PERMS ─────────────────────────────────────────────────────────────
    public static byte[] EncodePerms(bool fileRead) =>
        JsonSerializer.SerializeToUtf8Bytes(new FsPermsDto { FileRead = fileRead }, CoreJsonContext.Default.FsPermsDto);

    public static bool DecodePerms(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FsPermsDto);
        return d.FileRead ?? throw new ProtocolException("FS_PERMS alanı eksik.");
    }

    /// <summary>Test/kayıt: SHA-256 küçük harf hex.</summary>
    public static string Sha256Hex(byte[] hash) => Hex.Lower(hash);
}

/// <summary>
/// S5-2: ağdaki uzak yollar ve klasör gönderimindeki alt klasörler. Biçim: "/" ile ayrılmış parçalar, baştaki/sondaki
/// "/" ve boş parça yok; her parça <see cref="FileNameRules.IsSafe"/> (".." , ":" (ADS/sürücü), "\", ayrılmış adlar,
/// denetim/bidi karakterleri yok). Uzak yolda ilk parça kök kimliğidir. "" = kök listesi / hedef klasörün kendisi.
/// Mutlak yol, UNC, sürücü harfi ("C:") ve "\\?\" önekleri bu kurallarla zaten ifade edilemez.
/// </summary>
public static class RemotePathRules
{
    /// <summary>Yolu parçalara ayırır; geçersizse false. "" → boş dizi.</summary>
    public static bool TrySplit(string? path, out string[] segments)
    {
        segments = [];
        if (path is null || path.Length > ProtocolLimits.MaxRemotePathChars)
            return false;
        if (path.Length == 0)
            return true;
        var parts = path.Split('/');
        if (parts.Length > ProtocolLimits.MaxRemotePathSegments)
            return false;
        foreach (var part in parts)
        {
            if (!FileNameRules.IsSafe(part))
                return false;
        }
        segments = parts;
        return true;
    }

    public static bool IsValid(string? path) => TrySplit(path, out _);

    /// <summary>Üst yola bir ad ekler ("" + "C" → "C", "C/Users" + "a.txt" → "C/Users/a.txt"). Geçersizse <see cref="ArgumentException"/>.</summary>
    public static string Combine(string parent, string name)
    {
        if (!IsValid(parent) || !FileNameRules.IsSafe(name))
            throw new ArgumentException("Geçersiz uzak yol veya ad.");
        var path = parent.Length == 0 ? name : parent + "/" + name;
        if (!IsValid(path))
            throw new ArgumentException("Uzak yol çok uzun.");
        return path;
    }

    /// <summary>Üst yol ("C/Users/a" → "C/Users", "C" → ""). "" için "".</summary>
    public static string Parent(string path)
    {
        int i = path.LastIndexOf('/');
        return i < 0 ? "" : path[..i];
    }

    /// <summary>Son parça ("C/Users/a" → "a").</summary>
    public static string LastSegment(string path)
    {
        int i = path.LastIndexOf('/');
        return i < 0 ? path : path[(i + 1)..];
    }
}
