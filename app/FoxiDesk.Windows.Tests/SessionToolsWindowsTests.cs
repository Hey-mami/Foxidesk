using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Tools;

namespace FoxiDesk.Windows.Tests;

/// <summary>S5-3: Windows oturum araçları — sistem bilgisi (seri numarası yok), MAC, izin bayrakları. Restart/Lock ÇAĞRILMAZ.</summary>
public class SessionToolsWindowsTests
{
    [WindowsFact]
    public void Os_and_cpu_names_are_read()
    {
        var os = WindowsSessionTools.OsName();
        Assert.False(string.IsNullOrWhiteSpace(os));
        Assert.StartsWith("Windows", os, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(WindowsSessionTools.CpuName()));
    }

    [WindowsFact]
    public void System_info_is_filled_and_bounded()
    {
        var tools = new WindowsSessionTools(() => null, () => false, serviceMode: false);
        MonitorInfo[] mons = [new MonitorInfo(0, "\\\\.\\DISPLAY1", 0, 0, 1920, 1080, true)];
        var info = tools.GetSystemInfo(mons);
        Assert.Equal(Environment.MachineName, info.MachineName, ignoreCase: true);
        Assert.Equal(Environment.UserName, info.UserName);
        Assert.True(info.Cores > 0);
        Assert.True(info.RamTotalBytes > 0);
        Assert.InRange(info.RamFreeBytes, 0, info.RamTotalBytes);
        Assert.NotEmpty(info.Disks);
        Assert.True(info.Uptime > TimeSpan.Zero);
        var d = Assert.Single(info.Displays);
        Assert.Equal((1920, 1080, true), (d.Width, d.Height, d.Primary));
        Assert.DoesNotContain("DISPLAY1", d.Name, StringComparison.Ordinal); // aygıt adı yerine "Monitör 1"
    }

    [WindowsFact]
    public void Mac_is_valid_when_present()
    {
        var tools = new WindowsSessionTools(() => null, () => false, serviceMode: false);
        if (tools.GetMacAddress() is { } mac)
            Assert.True(MacAddress.TryNormalize(mac, out _));
    }

    [WindowsFact]
    public void Flags_follow_mode_and_settings()
    {
        var allow = false;
        var app = new WindowsSessionTools(() => null, () => allow, serviceMode: false);
        Assert.True(app.CanRestart);
        Assert.True(app.CanLock);              // uygulama modunda doğrudan kilitler
        Assert.False(app.UnattendedRestartAllowed);
        allow = true;
        Assert.True(app.UnattendedRestartAllowed);

        var service = new WindowsSessionTools(() => null, () => false, serviceMode: true);
        Assert.False(service.CanLock);         // arayüz ajanı yokken kilitlenemez
    }

    [WindowsFact]
    public async Task Restart_confirmation_without_ui_is_unavailable()
    {
        var tools = new WindowsSessionTools(() => null, () => false, serviceMode: true);
        Assert.Equal(RestartConfirmation.Unavailable, await tools.ConfirmRestartAsync("Ali", CancellationToken.None));
    }
}
