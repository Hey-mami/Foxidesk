using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoxiDesk.Core.Update;

public static class UpdateErrorCodes
{
    public const string Insecure = "insecure";          // https olmayan adres
    public const string Http = "http";                  // HTTP hatası / bağlantı
    public const string TooLarge = "too_large";         // boyut sınırı aşıldı
    public const string BadSignature = "bad_signature"; // imza dosyası bozuk veya imza tutmuyor
    public const string UnknownKey = "unknown_key";     // imza güvenilir listede olmayan bir anahtarla
    public const string BadManifest = "bad_manifest";   // biçim hatası
    public const string Product = "product";            // başka ürünün manifest'i
    public const string Channel = "channel";            // istenmeyen kanal
    public const string SizeMismatch = "size_mismatch"; // indirilen dosyanın boyutu farklı
    public const string HashMismatch = "hash_mismatch"; // indirilen dosyanın SHA-256'sı farklı
}

/// <summary>Güncelleme denetimi/indirmesi reddedildi. <see cref="Exception.Message"/> içerik taşımaz (loglanabilir).</summary>
public sealed class UpdateException : Exception
{
    public string Code { get; }
    public UpdateException(string code, string message, Exception? inner = null) : base(message, inner) => Code = code;
    public UpdateException() : this(UpdateErrorCodes.BadManifest, "Güncelleme hatası") { }
    public UpdateException(string message) : this(UpdateErrorCodes.BadManifest, message) { }
    public UpdateException(string message, Exception inner) : this(UpdateErrorCodes.BadManifest, message, inner) { }
}

public enum UpdateCheckStatus
{
    /// <summary>Manifest geçerli, sürüm mevcut sürümden yeni değil.</summary>
    UpToDate,
    /// <summary>Daha yeni sürüm var.</summary>
    UpdateAvailable,
    /// <summary>Geçerli imzalı ama daha önce görülen bir manifest'ten eski: tekrar oynatma (replay) sayılır, yok sayıldı.</summary>
    ReplayIgnored,
}

/// <param name="Mandatory">Mevcut sürüm manifest'teki minVersion'dan eski (zorunlu güncelleme).</param>
public sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateManifest Manifest, bool Mandatory);

public sealed class UpdateCheckerOptions
{
    /// <summary>Güncelleme sunucusu kökü (https). Manifest: <c>{Base}/{Channel}/manifest.json</c> (+ <c>.sig</c>).</summary>
    public required Uri BaseUri { get; init; }
    public string Channel { get; init; } = UpdateChannels.Stable;
    public required SemVer CurrentVersion { get; init; }
    /// <summary>Beklenen ürün adı (varsayılan <see cref="Brand.ProductName"/>).</summary>
    public string ProductName { get; init; } = Brand.ProductName;
    /// <summary>Güvenilen açık anahtarlar (SPKI base64). Yalnızca testler değiştirir.</summary>
    internal IReadOnlyList<string> TrustedKeys { get; init; } = UpdateKeys.Trusted;
    /// <summary>YALNIZCA testler: http'ye izin ver.</summary>
    internal bool AllowHttpForTesting { get; init; }
}

/// <summary>
/// İmzalı güncelleme manifest'ini indirir ve doğrular (YOL-HARITASI §8.3). Sıra: https → boyut sınırı → imza
/// (gömülü anahtarlar, ham baytlar üzerinde) → biçim → ürün/kanal → sürüm (geri dönüş ve tekrar oynatma koruması).
/// Bu sürüm yalnızca bildirir; kurulum yapmaz. <see cref="DownloadAsync"/> sonraki fazda kullanılacak.
/// </summary>
public sealed class UpdateChecker
{
    public const int MaxManifestBytes = 64 * 1024;
    public const int MaxSignatureBytes = 4 * 1024;

    private readonly HttpClient _http;
    private readonly UpdateCheckerOptions _options;
    private readonly IUpdateStateStore _state;
    private readonly Dictionary<string, byte[]> _keys; // keyId → SPKI DER

    public UpdateChecker(HttpClient http, UpdateCheckerOptions options, IUpdateStateStore state)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(state);
        if (options.Channel is not (UpdateChannels.Stable or UpdateChannels.Beta))
            throw new ArgumentException("Kanal stable veya beta olmalı.", nameof(options));
        RequireSecure(options.BaseUri, options.AllowHttpForTesting);
        _http = http;
        _options = options;
        _state = state;
        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var b64 in options.TrustedKeys)
        {
            var spki = Convert.FromBase64String(b64);
            _keys[KeyId(spki)] = spki;
        }
    }

    /// <summary>SHA-256(SPKI DER) ilk 8 bayt, küçük harf hex.</summary>
    public static string KeyId(ReadOnlySpan<byte> spki) => Convert.ToHexStringLower(SHA256.HashData(spki).AsSpan(0, 8));

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct)
    {
        var dir = new Uri(EnsureSlash(_options.BaseUri), _options.Channel + "/");
        var manifestUri = new Uri(dir, "manifest.json");
        var sigUri = new Uri(dir, "manifest.json.sig");

        var raw = await GetLimitedAsync(manifestUri, MaxManifestBytes, ct).ConfigureAwait(false);
        var sig = await GetLimitedAsync(sigUri, MaxSignatureBytes, ct).ConfigureAwait(false);

        VerifySignature(raw, sig);
        var m = UpdateManifest.Parse(raw, _options.AllowHttpForTesting);

        if (!string.Equals(m.Product, _options.ProductName, StringComparison.Ordinal))
            throw new UpdateException(UpdateErrorCodes.Product, "Manifest başka bir ürüne ait.");
        if (!string.Equals(m.Channel, _options.Channel, StringComparison.Ordinal))
            throw new UpdateException(UpdateErrorCodes.Channel, "Manifest kanalı beklenen kanal değil.");

        // Tekrar oynatma: daha yeni bir geçerli manifest görüldükten sonra eski (ama geçerli imzalı) manifest yok sayılır.
        var highest = SemVer.TryParse(_state.GetHighestSeen(_options.Channel), out var h) ? h : null;
        if (highest is not null && m.Version < highest)
            return new UpdateCheckResult(UpdateCheckStatus.ReplayIgnored, m, Mandatory: false);
        if (highest is null || m.Version > highest)
            _state.SetHighestSeen(_options.Channel, m.Version.ToString());

        var current = _options.CurrentVersion;
        var mandatory = m.MinVersion is not null && current < m.MinVersion;
        // Geri dönüş koruması: aynı veya eski sürüm asla önerilmez.
        if (m.Version <= current)
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate, m, Mandatory: false);
        return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, m, mandatory);
    }

    private static readonly JsonSerializerOptions SigJson = new() { MaxDepth = 4 };

    private sealed class SigDto
    {
        [JsonPropertyName("keyId")] public string? KeyId { get; set; }
        [JsonPropertyName("sig")] public string? Sig { get; set; }
    }

    internal void VerifySignature(byte[] manifest, byte[] sigFile)
    {
        SigDto? s;
        try
        {
            s = JsonSerializer.Deserialize<SigDto>(sigFile, SigJson);
        }
        catch (JsonException e)
        {
            throw new UpdateException(UpdateErrorCodes.BadSignature, "İmza dosyası ayrıştırılamadı.", e);
        }
        if (s?.KeyId is null || s.Sig is null)
            throw new UpdateException(UpdateErrorCodes.BadSignature, "İmza dosyası eksik.");
        if (!_keys.TryGetValue(s.KeyId, out var spki))
            throw new UpdateException(UpdateErrorCodes.UnknownKey, "İmza güvenilmeyen bir anahtarla atılmış.");

        byte[] der;
        try
        {
            der = Convert.FromBase64String(s.Sig);
        }
        catch (FormatException e)
        {
            throw new UpdateException(UpdateErrorCodes.BadSignature, "İmza base64 değil.", e);
        }
        bool ok;
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(spki, out var read);
            var p = ec.ExportParameters(includePrivateParameters: false);
            if (read != spki.Length || p.Curve.Oid?.Value != "1.2.840.10045.3.1.7")
                throw new UpdateException(UpdateErrorCodes.UnknownKey, "Güvenilen anahtar ECDSA P-256 değil.");
            ok = der.Length <= 80
                && ec.VerifyData(manifest, der, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException e)
        {
            throw new UpdateException(UpdateErrorCodes.BadSignature, "İmza doğrulanamadı.", e);
        }
        if (!ok)
            throw new UpdateException(UpdateErrorCodes.BadSignature, "İmza geçersiz.");
    }

    /// <summary>
    /// Dosyayı <paramref name="destPath"/>'e indirir: en fazla manifest'teki boyut kadar okunur, boyut ve SHA-256
    /// tutmazsa dosya silinir ve <see cref="UpdateException"/> atılır. Önce geçici dosyaya yazılır.
    /// </summary>
    public async Task DownloadAsync(UpdateFile file, string destPath, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        RequireSecure(file.Url, _options.AllowHttpForTesting);
        if (file.Size is <= 0 or > UpdateManifest.MaxFileSize)
            throw new UpdateException(UpdateErrorCodes.TooLarge, "Dosya boyutu sınır dışında.");

        var tmp = destPath + ".partial";
        try
        {
            using var resp = await SendAsync(file.Url, ct).ConfigureAwait(false);
            if (resp.Content.Headers.ContentLength is { } len && len != file.Size)
                throw new UpdateException(UpdateErrorCodes.SizeMismatch, "Dosya boyutu manifest'tekiyle eşleşmiyor.");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using (fs.ConfigureAwait(false))
                {
                    var buf = new byte[81920];
                    int n;
                    while ((n = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                    {
                        total += n;
                        if (total > file.Size)
                            throw new UpdateException(UpdateErrorCodes.SizeMismatch, "Dosya manifest'teki boyuttan büyük.");
                        hash.AppendData(buf, 0, n);
                        await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    }
                    await fs.FlushAsync(ct).ConfigureAwait(false);
                }
            }
            if (total != file.Size)
                throw new UpdateException(UpdateErrorCodes.SizeMismatch, "Dosya eksik indi.");
            var actual = hash.GetHashAndReset();
            if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(file.Sha256)))
                throw new UpdateException(UpdateErrorCodes.HashMismatch, "Dosyanın SHA-256 özeti manifest'tekiyle eşleşmiyor.");
            File.Move(tmp, destPath, overwrite: true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task<byte[]> GetLimitedAsync(Uri uri, int max, CancellationToken ct)
    {
        using var resp = await SendAsync(uri, ct).ConfigureAwait(false);
        if (resp.Content.Headers.ContentLength > max)
            throw new UpdateException(UpdateErrorCodes.TooLarge, "Yanıt boyut sınırını aşıyor.");
        var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buf = new byte[max + 1];
            var total = 0;
            int n;
            while (total < buf.Length && (n = await stream.ReadAsync(buf.AsMemory(total), ct).ConfigureAwait(false)) > 0)
                total += n;
            if (total > max)
                throw new UpdateException(UpdateErrorCodes.TooLarge, "Yanıt boyut sınırını aşıyor.");
            return buf.AsSpan(0, total).ToArray();
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new UpdateException(UpdateErrorCodes.Http, "Güncelleme sunucusuna ulaşılamadı.", e);
        }
        // Yönlendirme sonrası adres de https olmalı.
        if (resp.RequestMessage?.RequestUri is { } final && !IsSecure(final, _options.AllowHttpForTesting))
        {
            resp.Dispose();
            throw new UpdateException(UpdateErrorCodes.Insecure, "Sunucu https olmayan bir adrese yönlendirdi.");
        }
        if (!resp.IsSuccessStatusCode)
        {
            var code = (int)resp.StatusCode;
            resp.Dispose();
            throw new UpdateException(UpdateErrorCodes.Http, $"HTTP {code}");
        }
        return resp;
    }

    private static bool IsSecure(Uri u, bool allowHttp) =>
        u.IsAbsoluteUri && (u.Scheme == Uri.UriSchemeHttps || (allowHttp && u.Scheme == Uri.UriSchemeHttp));

    private static void RequireSecure(Uri? u, bool allowHttp)
    {
        if (u is null || !IsSecure(u, allowHttp))
            throw new UpdateException(UpdateErrorCodes.Insecure, "Güncelleme adresi https olmalı.");
    }

    private static Uri EnsureSlash(Uri u) =>
        u.AbsolutePath.EndsWith('/') ? u : new Uri(u.GetLeftPart(UriPartial.Path) + "/");
}
