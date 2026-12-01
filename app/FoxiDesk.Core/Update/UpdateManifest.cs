using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoxiDesk.Core.Update;

/// <summary>Manifest'teki bir dosya. <see cref="Url"/> her zaman https'tir.</summary>
public sealed record UpdateFile(string Name, Uri Url, long Size, string Sha256);

/// <summary>
/// İmzası doğrulanmış ve alanları denetlenmiş güncelleme manifest'i (biçim: docs/release.md).
/// Yalnızca <see cref="UpdateChecker"/> üretir.
/// </summary>
public sealed record UpdateManifest(
    string Product,
    string Channel,
    SemVer Version,
    SemVer? MinVersion,
    DateTimeOffset Released,
    string Notes,
    IReadOnlyList<UpdateFile> Files)
{
    public const int Schema = 1;
    internal const int MaxNotesChars = 4000;
    internal const int MaxFiles = 16;
    /// <summary>Tek dosya için üst sınır (indirme bu boyutla sınırlanır).</summary>
    internal const long MaxFileSize = 1L << 30;

    // Ağdan gelen JSON için ara model; tüm alanlar null olabilir, sonra tek tek denetlenir.
    private sealed class Dto
    {
        [JsonPropertyName("schema")] public int? Schema { get; set; }
        [JsonPropertyName("product")] public string? Product { get; set; }
        [JsonPropertyName("channel")] public string? Channel { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("minVersion")] public string? MinVersion { get; set; }
        [JsonPropertyName("released")] public string? Released { get; set; }
        [JsonPropertyName("notes")] public string? Notes { get; set; }
        [JsonPropertyName("files")] public List<FileDto?>? Files { get; set; }
    }

    private sealed class FileDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
        [JsonPropertyName("size")] public long? Size { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 8,
    };

    /// <summary>Ham baytları ayrıştırır ve biçimi denetler. Ürün/kanal/sürüm kararları çağırana aittir.</summary>
    internal static UpdateManifest Parse(ReadOnlySpan<byte> utf8, bool allowHttpForTesting)
    {
        Dto? d;
        try
        {
            d = JsonSerializer.Deserialize<Dto>(utf8, JsonOptions);
        }
        catch (JsonException)
        {
            throw Bad("JSON ayrıştırılamadı");
        }
        if (d is null) throw Bad("boş");
        if (d.Schema != Schema) throw Bad("desteklenmeyen schema");
        if (string.IsNullOrEmpty(d.Product)) throw Bad("product yok");
        if (d.Channel is not (UpdateChannels.Stable or UpdateChannels.Beta)) throw Bad("channel geçersiz");
        if (!SemVer.TryParse(d.Version, out var version)) throw Bad("version geçersiz");
        SemVer? min = null;
        if (!string.IsNullOrEmpty(d.MinVersion))
        {
            if (!SemVer.TryParse(d.MinVersion, out min)) throw Bad("minVersion geçersiz");
            if (min > version) throw Bad("minVersion > version");
        }
        if (d.Released is null
            || !DateTimeOffset.TryParse(d.Released, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var released))
            throw Bad("released geçersiz");
        if (d.Files is not { Count: > 0 and <= MaxFiles }) throw Bad("files sayısı geçersiz");

        var files = new List<UpdateFile>(d.Files.Count);
        foreach (var f in d.Files)
        {
            if (f is null || !IsSafeFileName(f.Name)) throw Bad("dosya adı geçersiz");
            if (!Uri.TryCreate(f.Url, UriKind.Absolute, out var url)
                || !(url.Scheme == Uri.UriSchemeHttps || (allowHttpForTesting && url.Scheme == Uri.UriSchemeHttp)))
                throw Bad("dosya adresi https değil");
            if (f.Size is not (> 0 and <= MaxFileSize)) throw Bad("dosya boyutu geçersiz");
            if (f.Sha256 is not { Length: 64 } h || !h.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
                throw Bad("sha256 geçersiz");
            files.Add(new UpdateFile(f.Name!, url, f.Size.Value, h));
        }
        return new UpdateManifest(d.Product, d.Channel, version, min, released, CleanNotes(d.Notes), files);
    }

    /// <summary>Yalnızca düz dosya adı: dizin ayırıcı, "..", sürücü harfi, ayrılmış ad yok.</summary>
    internal static bool IsSafeFileName(string? name) =>
        name is { Length: > 0 and <= 128 }
        && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
        && !name.Contains("..", StringComparison.Ordinal)
        && !name.EndsWith('.');

    /// <summary>Notlar imzalıdır ama yine de: satır sonu dışındaki kontrol/biçim karakterleri atılır, kısaltılır.</summary>
    private static string CleanNotes(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, MaxNotesChars));
        foreach (var r in s.EnumerateRunes())
        {
            if (sb.Length >= MaxNotesChars) break;
            if (r.Value == '\n') { sb.Append('\n'); continue; }
            var cat = Rune.GetUnicodeCategory(r);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                continue;
            sb.Append(r.ToString());
        }
        return sb.ToString().Trim();
    }

    private static UpdateException Bad(string what) => new(UpdateErrorCodes.BadManifest, "Manifest geçersiz: " + what);
}

public static class UpdateChannels
{
    public const string Stable = "stable";
    public const string Beta = "beta";
}
