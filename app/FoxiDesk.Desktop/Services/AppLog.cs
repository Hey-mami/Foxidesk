using System.IO;
using FoxiDesk.Core;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// Uygulama dosyalarının yerleri (WinForms uygulamasıyla AYNI: ayarlar, cihaz kimliği, bilinen cihazlar paylaşılır).
/// Ürün adı yalnızca <see cref="Brand"/>'dan gelir.
/// </summary>
public static class AppPaths
{
    /// <remarks>
    /// <see cref="Environment.SpecialFolderOption.Create"/>: yeni oluşturulmuş bir kullanıcı profilinde AppData henüz yoksa
    /// GetFolderPath boş döner ve yol çalışma klasörüne göre (göreli) olurdu — cihaz kimliği "oluşturulamadı" hatası
    /// (CI duman testi bunu ikinci Windows kullanıcısında buldu).
    /// </remarks>
    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), Brand.ProductName);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogFile => Path.Combine(DataDir, "app.log");
    public static string KnownHostsFile => Path.Combine(DataDir, "known_hosts.json");
    public static string DeviceCertFile => Path.Combine(DataDir, "device.cer");
    public static string UpdateStateFile => Path.Combine(DataDir, "update-state.json");

    /// <summary>Denetim logu: %LocalAppData%\Ürün\audit.log (kullanıcıya özel; %ProgramData% değil — W-7).</summary>
    public static string AuditFile()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), Brand.ProductName);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "audit.log");
    }
}

/// <summary>
/// Basit uygulama logu (%AppData%\Ürün\app.log). Kural: içerik yok — ekran, tuş, pano metni, anahtar veya şifre asla
/// yazılmaz. Yalnızca olay adı, hata türü ve mesajı. Ekran görüntüsü modunda kapalıdır.
/// </summary>
public static class AppLog
{
    private const long MaxSize = 5 * 1024 * 1024;
    private static readonly object Gate = new();

    /// <summary>false iken hiçbir şey yazılmaz (ekran görüntüsü modu diske dokunmaz).</summary>
    public static bool Enabled { get; set; } = true;

    public static void Info(string message) => Write("INF", message);

    public static void Error(string context, Exception? e) =>
        Write("ERR", e == null ? context : $"{context}: {e.GetType().FullName}: {e.Message}{Environment.NewLine}{e.StackTrace}");

    private static void Write(string level, string message)
    {
        if (!Enabled) return;
        try
        {
            lock (Gate)
            {
                var path = AppPaths.LogFile;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxSize)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Log yazılamazsa uygulama çalışmaya devam eder.
        }
    }
}

/// <summary>
/// Core uyarılarını app.log'a yazar (yalnızca meta veri). Aynı uyarı (ilk " | " öncesi) 5 dakikada en fazla bir kez;
/// atlananların sayısı eklenir (WinForms Program.CoreWarningLog ile aynı).
/// </summary>
public static class CoreWarningLog
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private static readonly Dictionary<string, (long Ticks, int Suppressed)> Seen = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    public static void Write(string line)
    {
        var sep = line.IndexOf(" | ", StringComparison.Ordinal);
        var key = sep < 0 ? line : line[..sep];
        int suppressed;
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (Seen.TryGetValue(key, out var e) && now - e.Ticks < (long)Window.TotalMilliseconds)
            {
                Seen[key] = (e.Ticks, e.Suppressed + 1);
                return;
            }
            if (Seen.Count > 256) Seen.Clear();
            suppressed = e.Suppressed;
            Seen[key] = (now, 0);
        }
        AppLog.Info(suppressed > 0 ? $"Core: {line} (önceki 5 dk'da {suppressed} kez daha)" : $"Core: {line}");
    }
}
