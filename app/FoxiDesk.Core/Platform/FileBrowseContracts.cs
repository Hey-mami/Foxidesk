namespace FoxiDesk.Core.Platform;

// ─────────────────────────────────────────────────────────────────────────────
// SÖZLEŞME (S5-2): host → viewer dosya indirme / göz atma. Core yolları kendisi çözer ve denetler
// (Session/HostFileBrowser); platform yalnızca hangi köklerin açılabileceğini söyler.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Göz atılabilen bir kök (ör. "C" → <c>C:\</c>, "desktop" → Masaüstü).</summary>
/// <param name="Id">Ağda görünen kısa kimlik: güvenli dosya adı (":" yok), kökler arasında tekil.</param>
/// <param name="Label">Gösterim adı (ör. "Yerel Disk (C:)"); en fazla 64 karakter.</param>
/// <param name="FullPath">Yerel tam yol. Viewer bu yolu hiçbir zaman görmez.</param>
public sealed record FileRoot(string Id, string Label, string FullPath);

/// <summary>
/// S5-2: host'ta "Dosya alabilir" izni verildiğinde viewer'ın göz atabileceği kökler. Kökün dışına çıkılamaz:
/// Core her yol parçasını doğrular, bağlantıları (symlink/junction) izlemez, gizli/sistem öğeleri göstermez.
/// </summary>
public interface IFileRoots
{
    /// <summary>Şu anki kökler (ör. takılı sürücüler). Her kök listelemesinde yeniden sorulur.</summary>
    IReadOnlyList<FileRoot> GetRoots();

    /// <summary>
    /// Hiçbir zaman gösterilmeyecek/indirilmeyecek tam yollar ve altları (ör. uygulamanın kendi veri klasörü:
    /// denetim kaydı, ayarlar, servis yapılandırması).
    /// </summary>
    IReadOnlyList<string> ExcludedPaths { get; }
}

/// <summary>Sabit kök listesi (testler ve basit platformlar).</summary>
public sealed class FileRootList(IReadOnlyList<FileRoot> roots, IReadOnlyList<string>? excluded = null) : IFileRoots
{
    public IReadOnlyList<FileRoot> GetRoots() => roots;
    public IReadOnlyList<string> ExcludedPaths { get; } = excluded ?? [];
}

/// <summary>S5-2: host'ta süren bir dosya aktarımının yönü.</summary>
public enum FileDirection
{
    /// <summary>Viewer host'tan indiriyor (host gönderiyor).</summary>
    ToViewer,
    /// <summary>Viewer host'a gönderiyor (host alıyor).</summary>
    FromViewer,
}

/// <summary>S5-2: host'taki aktarım durumu.</summary>
public enum FileActivityState { Started, Progress, Finished }

/// <summary>
/// S5-2: host'ta bir dosya aktarımı başladı / ilerledi / bitti (bant: "Dosya gönderiliyor: rapor.pdf").
/// <paramref name="Name"/> yalnızca güvenli dosya adıdır (yol değil). <paramref name="Reason"/> bitişte: null = başarı,
/// aksi hâlde FileTransferReasons kodu.
/// </summary>
public sealed record FileActivity(FileDirection Direction, FileActivityState State, string Name, long Size, long Done, string? Reason);
