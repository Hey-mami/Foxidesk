using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using FoxiDesk.Core;

namespace FoxiDesk.Windows.Service;

/// <summary>S4-2: servis modunun adları ve yolları (ürün adı brand.json'dan).</summary>
public static class ServicePaths
{
    /// <summary>Windows servis adı (ör. "FoxiDeskService"); boşluk ve özel karakter içermez.</summary>
    public static string ServiceName => new([.. $"{Brand.ProductName}Service".Where(char.IsAsciiLetterOrDigit)]);

    public static string DisplayName => $"{Brand.ProductName} Servisi";

    public static string Description =>
        $"{Brand.ProductName} uzaktan destek servisi: oturum açma ekranı ve UAC dahil bağlantı kabul eder. " +
        "Her bağlantıda onay sorulur; katılımsız erişim yalnızca yönetici açarsa çalışır. Bağlantı sırasında ekranda her zaman bir bant görünür.";

    /// <summary>Servis exe'sinin adı (kurulum dizininde). S4-4: yakalama ajanı da budur (<c>--session-capture</c>; WPF yok).</summary>
    public const string ServiceExe = "FoxiDesk.Service.exe";

    /// <summary>Kullanıcı uygulaması exe'si. S4-4: arayüz ajanı da budur (<c>--session-ui</c>; kullanıcı belirteciyle).</summary>
    public const string AppExe = "FoxiDesk.exe";

    /// <summary>C:\Program Files\&lt;Ürün&gt;</summary>
    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Brand.ProductName);

    /// <summary>%ProgramData%\&lt;Ürün&gt;\Service — yalnızca SYSTEM + Administrators (ayarlar, denetim logu, servis kimliği sertifikası).</summary>
    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Brand.ProductName, "Service");

    /// <summary>%ProgramData%\&lt;Ürün&gt;\ServiceStatus — SYSTEM + Administrators yazar, Users okur (durum dosyası; sır yok).</summary>
    public static string StatusDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Brand.ProductName, "ServiceStatus");

    public static string ConfigFile => Path.Combine(DataDir, "service.json");
    public static string AuditFile => Path.Combine(DataDir, "audit.log");
    public static string LogFile => Path.Combine(DataDir, "service.log");
    /// <summary>S4-4: yakalama ajanının (SYSTEM) tanılama logu; yalnızca meta veri.</summary>
    public static string CaptureLogFile => Path.Combine(DataDir, "capture.log");
    public static string DeviceCertFile => Path.Combine(DataDir, "service-device.cer");
    public static string StatusFile => Path.Combine(StatusDir, "status.json");
}

/// <summary>
/// S4-2: servis dizinlerinin ACL'i. Kalıtım kapalı; yalnızca SYSTEM ve Administrators tam denetim (durum dizininde
/// ayrıca Users okuma). Dizin önceden başka bir sahiple (ör. standart kullanıcı tarafından) oluşturulmuşsa
/// reddedilir: kullanıcı, servisin okuyacağı dosyaları önceden yerleştiremesin.
/// </summary>
public static class SecureDirectory
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    public static void Ensure(string path, bool usersCanRead)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        if (usersCanRead)
            sec.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));

        var dir = new DirectoryInfo(path);
        if (!dir.Exists)
        {
            dir.Parent?.Create();
            dir.Create(sec);
            return;
        }
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException($"{path} bir bağlantı noktası (reparse point); güvenli değil.");
        var owner = dir.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
        if (owner is not SecurityIdentifier sid || !(sid.Equals(System) || sid.Equals(Admins)))
            throw new UnauthorizedAccessException($"{path} SYSTEM/Administrators dışında birine ait; servis bu dizini kullanmaz.");
        dir.SetAccessControl(sec);
        // İçerideki dosyalar da yalnızca kalıtımla korunur (açık izinler silinir).
        foreach (var f in dir.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (f is FileInfo fi)
            {
                var fs = new FileSecurity();
                fs.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                fi.SetAccessControl(fs);
            }
        }
    }

    /// <summary>Bu süreç yükseltilmiş yönetici veya SYSTEM mi.</summary>
    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.User?.Equals(System) == true || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Bu süreç LocalSystem olarak mı çalışıyor.</summary>
    public static bool IsLocalSystem()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.User?.Equals(System) == true;
    }
}

/// <summary>
/// S4-2: DLL arama yolunu kısıtlar: yalnızca uygulama dizini, System32 ve verilen (yönetici dışında yazılamayan) dizinler
/// (ör. .NET paylaşılan çerçeve dizinleri). Geçerli dizin ve PATH aranmaz. Süreç başında bir kez çağrılır.
/// </summary>
public static class DllHardening
{
    public static void Apply(params string[] trustedDirs)
    {
        ArgumentNullException.ThrowIfNull(trustedDirs);
        ServiceNative.SetDllDirectoryW(""); // geçerli dizini arama yolundan çıkar
        uint flags = ServiceNative.LOAD_LIBRARY_SEARCH_APPLICATION_DIR | ServiceNative.LOAD_LIBRARY_SEARCH_SYSTEM32;
        foreach (var d in trustedDirs.Where(d => !string.IsNullOrEmpty(d) && Path.IsPathFullyQualified(d) && Directory.Exists(d)).Distinct())
        {
            if (ServiceNative.AddDllDirectory(d) != 0)
                flags |= ServiceNative.LOAD_LIBRARY_SEARCH_USER_DIRS;
        }
        if (!ServiceNative.SetDefaultDllDirectories(flags))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetDefaultDllDirectories");
    }

    /// <summary>Paylaşılan .NET çerçeve dizinleri (Microsoft.NETCore.App ve varsa yüklü diğerleri).</summary>
    public static string[] RuntimeDirs(params Type[] fromAssemblies)
    {
        ArgumentNullException.ThrowIfNull(fromAssemblies);
        var dirs = new List<string> { System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory() };
        foreach (var t in fromAssemblies)
        {
            string loc = t.Assembly.Location;
            if (!string.IsNullOrEmpty(loc) && Path.GetDirectoryName(loc) is { } d)
                dirs.Add(d);
        }
        return [.. dirs];
    }
}
