using FoxiDesk.Core.Platform;
using Microsoft.Win32;

namespace FoxiDesk.Windows.Service;

/// <summary>
/// S4-2: Ctrl+Alt+Del (YOL-HARITASI §5.2). <c>SendSAS(FALSE)</c> yalnızca bir servisten ve
/// <c>HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\SoftwareSASGeneration</c> 1 (servisler) veya
/// 3 (servisler + erişilebilirlik) iken çalışır. İlke kapalıysa <see cref="IsAvailable"/> false: HELLO'da
/// <c>caps.sas</c> bildirilmez ve viewer'daki düğme pasif kalır.
/// </summary>
public sealed class SasSender : ISecureAttention
{
    public const string PolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    public const string PolicyValue = "SoftwareSASGeneration";

    public bool IsAvailable => PolicyAllowsServices();

    public void Send()
    {
        if (!PolicyAllowsServices())
            throw new InvalidOperationException("SoftwareSASGeneration ilkesi servislere izin vermiyor.");
        ServiceNative.SendSAS(asUser: false);
    }

    /// <summary>İlke servislerin SAS üretmesine izin veriyor mu (değer 1 veya 3).</summary>
    public static bool PolicyAllowsServices()
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKey, writable: false);
        return key?.GetValue(PolicyValue) is int v && (v & 1) == 1;
    }

    /// <summary>
    /// Kurulumda kullanıcı açıkça isterse ("--allow-sas"): servis bitini açar, erişilebilirlik bitini korur. Yönetici gerekir.
    /// </summary>
    public static void EnablePolicyForServices()
    {
        using var key = Registry.LocalMachine.CreateSubKey(PolicyKey, writable: true);
        int current = key.GetValue(PolicyValue) is int v ? v : 0;
        key.SetValue(PolicyValue, current | 1, RegistryValueKind.DWord);
    }
}
