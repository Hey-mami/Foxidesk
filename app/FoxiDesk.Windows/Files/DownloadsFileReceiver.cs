using System.Globalization;
using System.Text;
using FoxiDesk.Core;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace FoxiDesk.Windows.Files;

/// <summary>
/// Gelen dosyaları kullanıcının <c>İndirilenler\&lt;Ürün&gt;</c> klasörüne yazar (S3-2, YOL-HARITASI §5.4).
/// - Veri önce rastgele adlı (nokta ile başlayan) bir <c>.part</c> dosyasına yazılır; SHA-256 doğrulanınca (Core) yeniden adlandırılır.
/// - Var olan dosyanın üzerine asla yazılmaz: "ad (1).uzantı", "ad (2).uzantı"… (taşıma <c>overwrite: false</c>).
/// - Mark-of-the-Web: yeniden adlandırmadan ÖNCE <c>.part</c> dosyasına <c>Zone.Identifier</c> akışı (ZoneId=3) yazılır;
///   akış taşımayla birlikte gider. Yazılamazsa (ör. ADS desteklemeyen FAT/exFAT) dosya kaydedilmez (hata, "io"):
///   dosya hiçbir an son adıyla MOTW'suz durmaz. Böylece SmartScreen ve Office korumalı görünüm devreye girer.
/// - İptal/hata/kopma: <c>.part</c> silinir.
/// Dosyalar uygulamayı çalıştıran kullanıcı adına yazılır (servis modu yok, v1).
/// </summary>
public sealed class DownloadsFileReceiver : IFileReceiver
{
    /// <summary>Mark-of-the-Web içeriği: İnternet bölgesi.</summary>
    public const string ZoneIdentifier = "[ZoneTransfer]\r\nZoneId=3\r\n";
    private const string ZoneStream = ":Zone.Identifier";
    private const int MaxRenameAttempts = 10_000;

    private readonly string? _folderOverride;
    private string? _folder;

    /// <param name="folderOverride">Testler için hedef klasör; null ise <c>İndirilenler\&lt;Ürün&gt;</c>.</param>
    public DownloadsFileReceiver(string? folderOverride = null) => _folderOverride = folderOverride;

    /// <summary>Bir dosya kalıcı olarak kaydedildi: (kaydedilen dosya adı, klasör). Oturumun okuma iş parçacığından tetiklenir.</summary>
    public event Action<string, string>? FileSaved;

    /// <summary>Hedef klasör (ilk kullanımda çözülür). Bulunamazsa <see cref="IOException"/>.</summary>
    public string Folder => _folder ??= Path.GetFullPath(_folderOverride ?? Path.Combine(GetDownloadsFolder(), Brand.ProductName));

    public IFileSink Begin(string safeName, long size, string sha256Hex)
    {
        ArgumentException.ThrowIfNullOrEmpty(safeName);
        // Derinlemesine savunma: Core adı zaten doğruladı; yine de klasör dışına çıkabilecek hiçbir ad kabul edilmez.
        if (Path.GetFileName(safeName) != safeName || safeName.IndexOfAny(['/', '\\', ':']) >= 0 || safeName is "." or "..")
            throw new IOException("Geçersiz dosya adı.");
        string folder = Folder;
        Directory.CreateDirectory(folder);
        return BeginIn(folder, safeName, size);
    }

    /// <summary>
    /// S5-2 (klasör gönderimi): <see cref="Folder"/> altındaki göreli alt klasöre yazar. Parçalar Core'da doğrulanmıştır;
    /// yine de her parça yeniden denetlenir ve var olan bir bağlantının (symlink/junction) içine yazılmaz.
    /// </summary>
    public IFileSink Begin(string safeName, IReadOnlyList<string> safeFolder, long size, string sha256Hex)
    {
        ArgumentNullException.ThrowIfNull(safeFolder);
        if (safeFolder.Count == 0)
            return Begin(safeName, size, sha256Hex);
        ArgumentException.ThrowIfNullOrEmpty(safeName);
        if (Path.GetFileName(safeName) != safeName || safeName.IndexOfAny(['/', '\\', ':']) >= 0 || safeName is "." or "..")
            throw new IOException("Geçersiz dosya adı.");
        string root = Folder;
        Directory.CreateDirectory(root);
        string folder;
        try
        {
            folder = LocalDownloads.EnsureSubfolder(root, safeFolder);
        }
        catch (ArgumentException ex)
        {
            throw new IOException("Geçersiz klasör adı.", ex);
        }
        return BeginIn(folder, safeName, size);
    }

    private Sink BeginIn(string folder, string safeName, long size)
    {
        string part = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".part");
        var fs = new FileStream(part, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            PreallocationSize = size, // disk doluysa hemen başta hata
        });
        return new Sink(this, folder, safeName, part, fs);
    }

    /// <summary>"ad.uzantı" → "ad (n).uzantı" (n ≥ 1). Uzantısız veya nokta ile başlayan adlarda sona eklenir.</summary>
    internal static string Numbered(string name, int n)
    {
        string ext = Path.GetExtension(name);
        string stem = name[..^ext.Length];
        if (stem.Length == 0)
            (stem, ext) = (name, "");
        return string.Create(CultureInfo.InvariantCulture, $"{stem} ({n}){ext}");
    }

    private sealed class Sink(DownloadsFileReceiver owner, string folder, string name, string part, FileStream data) : IFileSink
    {
        private bool _done;

        public Stream Data => data;

        public string Commit()
        {
            ObjectDisposedException.ThrowIf(_done, this);
            data.Flush(flushToDisk: true);
            data.Dispose();
            // MOTW önce: taşımadan sonra dosya hiçbir an işaretsiz kalmaz.
            File.WriteAllText(part + ZoneStream, ZoneIdentifier, Encoding.ASCII);

            for (int n = 0; n < MaxRenameAttempts; n++)
            {
                string finalName = n == 0 ? name : Numbered(name, n);
                string target = Path.Combine(folder, finalName);
                if (File.Exists(target) || Directory.Exists(target))
                    continue;
                try
                {
                    File.Move(part, target, overwrite: false);
                }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target))
                {
                    continue; // yarış: arada aynı adla dosya oluştu
                }
                _done = true;
                owner.FileSaved?.Invoke(finalName, folder);
                return finalName;
            }
            throw new IOException("Uygun dosya adı bulunamadı.");
        }

        public void Abort()
        {
            if (_done)
                return;
            _done = true;
            try { data.Dispose(); }
            catch (IOException) { }
            try { File.Delete(part); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        public void Dispose() => Abort();
    }

    private static unsafe string GetDownloadsFolder()
    {
        Guid id = PInvoke.FOLDERID_Downloads;
        PWSTR path = default;
        try
        {
            HRESULT hr = PInvoke.SHGetKnownFolderPath(&id, KNOWN_FOLDER_FLAG.KF_FLAG_DEFAULT, HANDLE.Null, &path);
            if (hr.Failed || path.Value is null)
                throw new IOException($"İndirilenler klasörü bulunamadı (0x{hr.Value:X8}).");
            return path.ToString();
        }
        finally
        {
            if (path.Value is not null)
                PInvoke.CoTaskMemFree(path.Value);
        }
    }
}
