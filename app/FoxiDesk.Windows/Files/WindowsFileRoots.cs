using FoxiDesk.Core;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Windows.Files;

/// <summary>
/// S5-2: viewer'ın "Dosya alabilir" izniyle göz atabileceği kökler: Masaüstü, Belgeler, İndirilenler ve hazır sürücüler
/// (sabit, çıkarılabilir; ağ sürücüleri ve CD hariç). Uygulamanın kendi veri klasörleri (%AppData%, %LocalAppData%,
/// %ProgramData% altındaki ürün klasörü: ayarlar, denetim kaydı, servis yapılandırması) her zaman hariçtir.
/// Dosyalar uygulamayı çalıştıran kullanıcı adına okunur (Windows izinleri geçerli; servis modunda bu kökler yoktur).
/// </summary>
public sealed class WindowsFileRoots : IFileRoots
{
    public IReadOnlyList<FileRoot> GetRoots()
    {
        var list = new List<FileRoot>();
        AddFolder(list, "desktop", "Masaüstü", Environment.SpecialFolder.DesktopDirectory);
        AddFolder(list, "documents", "Belgeler", Environment.SpecialFolder.MyDocuments);
        try
        {
            var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(dl))
                list.Add(new FileRoot("downloads", "İndirilenler", dl));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }

        foreach (var d in SafeDrives())
        {
            // Kimlik: sürücü harfi ("C"); ":" ağda kullanılamaz.
            string letter = d.Name[..1].ToUpperInvariant();
            string label;
            try { label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Yerel Disk" : d.VolumeLabel; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { label = "Disk"; }
            list.Add(new FileRoot(letter, $"{label} ({letter}:)", d.RootDirectory.FullName));
        }
        return list;
    }

    public IReadOnlyList<string> ExcludedPaths { get; } = BuildExcluded();

    private static void AddFolder(List<FileRoot> list, string id, string label, Environment.SpecialFolder folder)
    {
        var p = Environment.GetFolderPath(folder);
        if (!string.IsNullOrEmpty(p) && Directory.Exists(p))
            list.Add(new FileRoot(id, label, p));
    }

    private static IEnumerable<DriveInfo> SafeDrives()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var d in drives)
        {
            bool ok;
            try { ok = d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable && d.Name.Length >= 2 && char.IsAsciiLetter(d.Name[0]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ok = false; }
            if (ok)
                yield return d;
        }
    }

    private static string[] BuildExcluded()
    {
        var list = new List<string>();
        foreach (var f in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData })
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p))
                list.Add(Path.Combine(p, Brand.ProductName));
        }
        return [.. list];
    }
}
