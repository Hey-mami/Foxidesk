using FoxiDesk.Core.Policy;
using FoxiDesk.Windows.Policy;
using Microsoft.Win32;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// S6-2: kayıt defteri ilke okuyucusu. HKLM'ye dokunmamak için HKCU altında geçici bir anahtar kullanılır
/// (okuyucu aynı koddur; gerçek konum yalnızca kurucu parametresiyle farklıdır).
/// </summary>
public sealed class RegistryPolicyTests : IDisposable
{
    private readonly string _sub = @"Software\FoxiDeskTests\Policy-" + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
            Registry.CurrentUser.DeleteSubKeyTree(_sub, throwOnMissingSubKey: false);
    }

    private RegistryKey Key() => Registry.CurrentUser.CreateSubKey(_sub, writable: true);

    [WindowsFact]
    public void Missing_key_means_not_configured()
    {
        var src = new RegistryPolicySource(RegistryHive.CurrentUser, _sub);
        Assert.Null(src.GetInt(PolicyNames.MaxViewers));
        Assert.Null(src.GetString("AllowedAdGroup"));
        Assert.Same(HostPolicy.None, HostPolicy.Read(src));
    }

    [WindowsFact]
    public void Reads_dwords_and_strings_and_ignores_wrong_types()
    {
        using (var k = Key())
        {
            k.SetValue(PolicyNames.DisableIncoming, 1, RegistryValueKind.DWord);
            k.SetValue(PolicyNames.AllowFileRead, 0, RegistryValueKind.DWord);
            k.SetValue(PolicyNames.MaxViewers, 3, RegistryValueKind.DWord);
            k.SetValue(PolicyNames.AllowChat, "0", RegistryValueKind.String);   // yanlış tür: yok sayılır
            k.SetValue(PolicyNames.AllowAnnotation, 0L, RegistryValueKind.QWord); // yanlış tür: yok sayılır
            k.SetValue("AllowedAdGroup", @"CONTOSO\IT-Destek", RegistryValueKind.String);
        }
        var src = new RegistryPolicySource(RegistryHive.CurrentUser, _sub);
        Assert.Equal(@"CONTOSO\IT-Destek", src.GetString("AllowedAdGroup")); // S6-3 için metin ilkeleri
        Assert.Null(src.GetInt("AllowedAdGroup"));
        var p = HostPolicy.Read(src);
        Assert.True(p.IsManaged);
        Assert.False(p.IncomingAllowed);
        Assert.False(p.FileReadAllowed);
        Assert.Equal(3, p.MaxViewers);
        Assert.Null(p.AllowChat);
        Assert.Null(p.AllowAnnotation);
    }

    [WindowsFact]
    public void Changes_are_seen_without_restart()
    {
        var src = new RegistryPolicySource(RegistryHive.CurrentUser, _sub);
        using (var k = Key())
            k.SetValue(PolicyNames.AllowChat, 0, RegistryValueKind.DWord);
        Assert.False(HostPolicy.Read(src).ChatAllowed);
        using (var k = Key())
            k.DeleteValue(PolicyNames.AllowChat);
        Assert.True(HostPolicy.Read(src).ChatAllowed);
    }

    [WindowsFact]
    public void Default_location_is_hklm_policies_with_product_name()
    {
        Assert.Equal($@"Software\Policies\{FoxiDesk.Core.Brand.ProductName}", PolicyNames.RegistrySubKey);
        // Gerçek okuyucu hata atmaz (anahtar CI koşucusunda yoktur → yönetilmiyor).
        _ = HostPolicyReader.Current();
    }
}
