using System.Globalization;
using System.Text;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

/// <summary>
/// S5-2: viewer'da indirilen dosyaların yerel klasöre güvenle yazılması. Adlar karşı taraftan gelir (düşman girdi):
/// her parça <c>FileNameRules</c> ile doğrulanır, var olan dosya/klasörün üzerine asla yazılmaz ("ad (1).uzantı"),
/// veri önce gizli bir <c>.part</c> dosyasına yazılır, Windows'ta Mark-of-the-Web (Zone.Identifier, ZoneId=3) eklenir.
/// İndirilen dosya hiçbir zaman açılmaz/çalıştırılmaz.
/// </summary>
public static class LocalDownloads
{
    /// <summary>Mark-of-the-Web: İnternet bölgesi (SmartScreen / Office korumalı görünüm).</summary>
    public const string ZoneIdentifier = "[ZoneTransfer]\r\nZoneId=3\r\n";
    private const int MaxRenameAttempts = 10_000;

    /// <summary>Ad güvenli mi (uzak ad / klasör adı olarak kullanılabilir).</summary>
    public static bool IsSafeName(string? name) => FileNameRules.IsSafe(name);

    /// <summary>
    /// <paramref name="parent"/> altında <paramref name="name"/> adlı YENİ bir klasör oluşturur; varsa "ad (1)", "ad (2)"…
    /// (klasör indirmesi var olan bir klasöre karışmasın). Tam yolu döner. Ad güvensizse <see cref="ArgumentException"/>.
    /// </summary>
    public static string CreateUniqueFolder(string parent, string name)
    {
        if (!FileNameRules.IsSafe(name))
            throw new ArgumentException("Güvenli olmayan klasör adı.", nameof(name));
        string root = Path.GetFullPath(parent);
        for (int n = 0; n < MaxRenameAttempts; n++)
        {
            string candidate = Path.Combine(root, n == 0 ? name : Numbered(name, n, folder: true));
            if (File.Exists(candidate) || Directory.Exists(candidate))
                continue;
            Directory.CreateDirectory(candidate);
            return candidate;
        }
        throw new IOException("Uygun klasör adı bulunamadı.");
    }

    /// <summary>
    /// <paramref name="root"/> altındaki göreli alt klasörü (parçalar güvenli ad olmalı) oluşturur ve tam yolunu döner.
    /// Bir parça var olan bir bağlantıysa (symlink/junction) <see cref="IOException"/>: kök dışına yazılmaz.
    /// </summary>
    public static string EnsureSubfolder(string root, IReadOnlyList<string> segments)
    {
        string cur = Path.GetFullPath(root);
        foreach (var s in segments)
        {
            if (!FileNameRules.IsSafe(s))
                throw new ArgumentException("Güvenli olmayan klasör adı.", nameof(segments));
            cur = Path.Join(cur, s);
            var di = new DirectoryInfo(cur);
            if (di.Exists && di.LinkTarget is not null)
                throw new IOException("Hedef yolda bağlantı var.");
            if (!di.Exists)
                di.Create();
        }
        return cur;
    }

    /// <summary>"ad.uzantı" → "ad (n).uzantı"; uzantısız veya nokta ile başlayan adlarda ve klasörlerde sona eklenir.</summary>
    public static string Numbered(string name, int n, bool folder = false)
    {
        string ext = folder ? "" : Path.GetExtension(name);
        string stem = name[..^ext.Length];
        if (stem.Length == 0)
            (stem, ext) = (name, "");
        return string.Create(CultureInfo.InvariantCulture, $"{stem} ({n}){ext}");
    }

    /// <summary>Hedef klasörde gizli, rastgele adlı geçici dosya oluşturur (yalnızca bu süreç yazar).</summary>
    internal static FileStream CreatePart(string folder, long sizeHint, out string partPath)
    {
        partPath = Path.Combine(Path.GetFullPath(folder), "." + Guid.NewGuid().ToString("N") + ".part");
        return new FileStream(partPath, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            PreallocationSize = sizeHint > 0 ? sizeHint : 0,
        });
    }

    /// <summary>
    /// Geçici dosyayı (kapatılmış olmalı) son adına taşır: önce MOTW (Windows, en iyi çaba), sonra üzerine yazmadan
    /// benzersiz ad. Kaydedilen tam yolu döner.
    /// </summary>
    internal static string Commit(string partPath, string folder, string safeName)
    {
        if (OperatingSystem.IsWindows())
        {
            try { File.WriteAllText(partPath + ":Zone.Identifier", ZoneIdentifier, Encoding.ASCII); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                CoreLog.Warn("download: Zone.Identifier could not be written", ex); // ör. FAT/exFAT
            }
        }
        string root = Path.GetFullPath(folder);
        for (int n = 0; n < MaxRenameAttempts; n++)
        {
            string target = Path.Combine(root, n == 0 ? safeName : Numbered(safeName, n));
            if (File.Exists(target) || Directory.Exists(target))
                continue;
            try
            {
                File.Move(partPath, target, overwrite: false);
            }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target))
            {
                continue; // yarış: arada aynı adla dosya oluştu
            }
            return target;
        }
        throw new IOException("Uygun dosya adı bulunamadı.");
    }

    internal static void DeleteQuietly(string? path)
    {
        if (path is null)
            return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
