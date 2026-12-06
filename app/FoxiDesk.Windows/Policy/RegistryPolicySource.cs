using System.Security;
using FoxiDesk.Core.Policy;
using Microsoft.Win32;

namespace FoxiDesk.Windows.Policy;

/// <summary>
/// S6-2: Grup İlkesi değerlerini kayıt defterinden okur. Varsayılan: <c>HKLM\Software\Policies\&lt;Ürün&gt;</c>
/// (yalnızca yöneticiler/SYSTEM yazabilir; HKCU kullanılmaz — kullanıcı kendi ilkesini yazamasın). 64 bit görünüm
/// kullanılır (GPO istemcisi oraya yazar). Anahtar yoksa, değer yoksa veya türü yanlışsa null ("yapılandırılmamış").
/// Her çağrıda anahtar yeniden açılır: GPO yenilemesi (gpupdate) yeniden başlatmadan geçerli olur.
/// </summary>
public sealed class RegistryPolicySource : IPolicySource
{
    private readonly RegistryHive _hive;
    private readonly string _subKey;

    /// <summary>Gerçek ilke konumu: HKLM\Software\Policies\&lt;Ürün&gt;.</summary>
    public RegistryPolicySource()
        : this(RegistryHive.LocalMachine, PolicyNames.RegistrySubKey)
    {
    }

    /// <summary>Testler için başka bir konum (ör. HKCU altında geçici anahtar).</summary>
    public RegistryPolicySource(RegistryHive hive, string subKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(subKey);
        _hive = hive;
        _subKey = subKey;
    }

    public int? GetInt(string name) => Read(name) switch
    {
        int i => i,                 // REG_DWORD
        _ => null,                  // yok, REG_SZ, REG_QWORD vb.: yapılandırılmamış say
    };

    public string? GetString(string name) => Read(name) is string { Length: > 0 } s ? s : null;

    private object? Read(string name)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            using var root = RegistryKey.OpenBaseKey(_hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(_subKey, writable: false);
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>S6-2: uygulama ve servisin ortak ilke okuyucusu (her çağrıda güncel değerler).</summary>
public static class HostPolicyReader
{
    private static readonly RegistryPolicySource Source = new();

    /// <summary>Şu anki ilke (HKLM). <see cref="FoxiDesk.Core.Net.HostAgent.Policy"/>'ye doğrudan verilebilir.</summary>
    public static HostPolicy Current() => HostPolicy.Read(Source);
}
