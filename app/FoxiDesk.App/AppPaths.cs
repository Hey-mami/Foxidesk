using FoxiDesk.Core;

namespace FoxiDesk.App;

/// <summary>Uygulama dosyalarının yerleri. Ürün adı yalnızca <see cref="Brand"/>'dan gelir.</summary>
internal static class AppPaths
{
    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Brand.ProductName);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogFile => Path.Combine(DataDir, "app.log");
    public static string KnownHostsFile => Path.Combine(DataDir, "known_hosts.json");
    public static string DeviceCertFile => Path.Combine(DataDir, "device.cer");

    /// <summary>
    /// Denetim logu: tercihen %ProgramData%\Ürün\audit.log (Faz 8'de kurulum ACL'leri ayarlayacak);
    /// yazılamıyorsa %AppData%\Ürün\audit.log.
    /// </summary>
    public static string AuditFile()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Brand.ProductName);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "audit.log");
            using (new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Path.Combine(DataDir, "audit.log");
        }
    }
}
