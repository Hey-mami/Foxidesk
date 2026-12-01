using System.Text.Json;

namespace FoxiDesk.Core.Update;

/// <summary>
/// Görülen en yüksek geçerli sürümü (kanal başına) saklar. Tekrar oynatma koruması bunun üzerine kurulur:
/// daha yeni bir manifest görüldükten sonra eski (geçerli imzalı) bir manifest yok sayılır.
/// </summary>
public interface IUpdateStateStore
{
    string? GetHighestSeen(string channel);
    void SetHighestSeen(string channel, string version);
}

/// <summary>Küçük JSON dosyası (ör. %AppData%\Ürün\update-state.json). Okunamazsa boş durumla devam edilir.</summary>
public sealed class FileUpdateStateStore : IUpdateStateStore
{
    private const int MaxFileBytes = 4096;
    private readonly string _path;
    private readonly Lock _gate = new();

    public FileUpdateStateStore(string path) => _path = path;

    public string? GetHighestSeen(string channel)
    {
        lock (_gate)
            return Load().TryGetValue(channel, out var v) ? v : null;
    }

    public void SetHighestSeen(string channel, string version)
    {
        lock (_gate)
        {
            var d = Load();
            d[channel] = version;
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(d));
            File.Move(tmp, _path, overwrite: true);
        }
    }

    private Dictionary<string, string> Load()
    {
        try
        {
            var fi = new FileInfo(_path);
            if (fi.Exists && fi.Length <= MaxFileBytes)
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Bozuk durum dosyası: boş kabul edilir (en kötü ihtimalle tekrar oynatma koruması bir kez sıfırlanır;
            // geri dönüş koruması — mevcut sürümden eskiyi önermemek — yine geçerlidir).
        }
        return new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
