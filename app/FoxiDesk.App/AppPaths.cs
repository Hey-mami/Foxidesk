using FoxiDesk.Core;

namespace FoxiDesk.App;

/// <summary>Uygulama dosyalarının yerleri. Ürün adı yalnızca <see cref="Brand"/>'dan gelir.</summary>
internal static class AppPaths
{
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

    /// <summary>
    /// Denetim logu: %LocalAppData%\Ürün\audit.log (kullanıcıya özel, paylaşılmaz).
    /// %ProgramData% kullanılmaz (W-7): orada dosyayı ilk oluşturan sahiplenir; başka bir yerel kullanıcı onu önceden
    /// oluşturup okuyabilir/değiştirebilirdi. Kurulum ACL'leri (Faz 8) gelince makine geneline taşınabilir.
    /// </summary>
    public static string AuditFile()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), Brand.ProductName);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "audit.log");
    }
}
