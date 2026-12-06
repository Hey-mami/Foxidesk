using System.Security.Cryptography;
using System.Text.Json;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

/// <summary>
/// TOFU deposu: <c>{"version":1,"hosts":{"482913075":"&lt;sha256(spki) hex&gt;"},"spns":{"482913075":"HOST/pc03.corp…"}}</c>
/// (<c>spns</c>: hata avı 2, <see cref="IDomainSpnPins"/>; eski dosyalarda yok).
/// İş parçacığı güvenli; her değişiklik geçici dosyaya yazılıp atomik olarak taşınır.
/// Bozuk dosya sessizce boş sayılmaz (bu TOFU korumasını devre dışı bırakırdı): yapıcı
/// <see cref="InvalidDataException"/> fırlatır.
/// </summary>
public sealed class FileKnownHosts : IKnownHosts, IDomainSpnPins
{
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, byte[]> _hosts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _spns = new(StringComparer.Ordinal);

    public FileKnownHosts(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = Path.GetFullPath(path);
        Load();
    }

    public KnownHostResult Check(string targetId, byte[] spkiSha256, out byte[]? expected)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetId);
        ArgumentNullException.ThrowIfNull(spkiSha256);
        lock (_lock)
        {
            if (!_hosts.TryGetValue(targetId, out var stored))
            {
                expected = null;
                return KnownHostResult.Unknown;
            }
            expected = (byte[])stored.Clone();
            return CryptographicOperations.FixedTimeEquals(stored, spkiSha256)
                ? KnownHostResult.Match
                : KnownHostResult.Mismatch;
        }
    }

    public void Trust(string targetId, byte[] spkiSha256)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetId);
        ArgumentNullException.ThrowIfNull(spkiSha256);
        if (spkiSha256.Length != 32)
            throw new ArgumentException("SPKI SHA-256 32 bayt olmalı.", nameof(spkiSha256));
        lock (_lock)
        {
            _hosts[targetId] = (byte[])spkiSha256.Clone();
            Save();
        }
    }

    public string? GetDomainSpn(string targetKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetKey);
        lock (_lock)
            return _spns.TryGetValue(targetKey, out var spn) ? spn : null;
    }

    public void PinDomainSpn(string targetKey, string spn)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetKey);
        if (!DomainAuthMessages.IsValidSpn(spn))
            throw new ArgumentException("Geçersiz SPN.", nameof(spn));
        lock (_lock)
        {
            _spns[targetKey] = spn;
            Save();
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
            return;
        var info = new FileInfo(_path);
        if (info.Length > MaxFileBytes)
            throw new InvalidDataException("Bilinen cihazlar dosyası çok büyük.");
        KnownHostsFileDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(File.ReadAllBytes(_path), CoreJsonContext.Default.KnownHostsFileDto);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Bilinen cihazlar dosyası bozuk.", ex);
        }
        if (dto?.Hosts is null)
            throw new InvalidDataException("Bilinen cihazlar dosyası bozuk.");
        foreach (var (id, hex) in dto.Hosts)
        {
            if (string.IsNullOrEmpty(id) || hex is not { Length: 64 })
                throw new InvalidDataException("Bilinen cihazlar dosyasında geçersiz kayıt.");
            try { _hosts[id] = Convert.FromHexString(hex); }
            catch (FormatException ex) { throw new InvalidDataException("Bilinen cihazlar dosyasında geçersiz kayıt.", ex); }
        }
        foreach (var (id, spn) in dto.Spns ?? [])
        {
            if (string.IsNullOrEmpty(id) || !DomainAuthMessages.IsValidSpn(spn))
                throw new InvalidDataException("Bilinen cihazlar dosyasında geçersiz kayıt.");
            _spns[id] = spn;
        }
    }

    private void Save()
    {
        var dto = new KnownHostsFileDto
        {
            Version = 1,
            Hosts = _hosts.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => Hex.Lower(kv.Value), StringComparer.Ordinal),
            Spns = _spns.Count == 0 ? null : _spns.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(dto, CoreJsonContext.Default.KnownHostsFileDto);
        AtomicFile.Write(_path, json);
    }
}

/// <summary>Atomik dosya yazma: geçici dosya + flush + taşıma.</summary>
internal static class AtomicFile
{
    public static void Write(string path, ReadOnlySpan<byte> data)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var opts = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var fs = new FileStream(tmp, opts))
            {
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
