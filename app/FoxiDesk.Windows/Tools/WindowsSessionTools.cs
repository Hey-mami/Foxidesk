using System.Diagnostics;
using System.Runtime.InteropServices;
using FoxiDesk.Core;
using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Service;
using Microsoft.Win32;

namespace FoxiDesk.Windows.Tools;

/// <summary>
/// S5-3: oturum araçlarının Windows uygulaması. Kullanıcı uygulamasında (<paramref name="serviceMode"/> = false) onay ve
/// kilitleme doğrudan bu süreçte; servis modunda (SYSTEM) arayüz ajanı üzerinden (<see cref="IHostToolsUi"/>) yapılır —
/// arayüz ajanı yoksa (oturum açma ekranı) onaylı oturumda yeniden başlatma reddedilir (soracak kimse yok).
/// Sistem bilgisi: kayıt defteri (işletim sistemi adı, işlemci adı), GlobalMemoryStatusEx, sürücüler, IPv4 adresleri,
/// oturum açmış kullanıcının adı. Seri numarası, donanım kimliği, kullanıcı listesi, yüklü programlar toplanmaz.
/// </summary>
/// <param name="ui">O an kullanılabilir onay/kilit arayüzü; null = yok.</param>
/// <param name="unattendedRestartAllowed">Katılımsız oturumda yeniden başlatmaya makine sahibi izin verdi mi (servis ayarı).</param>
/// <param name="serviceMode">true: servis (SYSTEM) süreci — kullanıcı adı etkin konsol oturumundan okunur.</param>
public sealed class WindowsSessionTools(Func<IHostToolsUi?> ui, Func<bool> unattendedRestartAllowed, bool serviceMode) : IHostSessionTools
{
    /// <summary>Yeniden başlatmadan önce Windows'un gösterdiği geri sayım (sn).</summary>
    public const int RestartDelaySeconds = 5;

    public RemoteSystemInfo GetSystemInfo(IReadOnlyList<MonitorInfo> displays)
    {
        var basic = SystemInfoBasics.Collect(displays, LoggedOnUser());
        var (total, free) = Memory();
        return basic with
        {
            Os = OsName() ?? basic.Os,
            Cpu = CpuName() ?? basic.Cpu,
            RamTotalBytes = total > 0 ? total : basic.RamTotalBytes,
            RamFreeBytes = free,
        };
    }

    public string? GetMacAddress() => SystemInfoBasics.PrimaryMacAddress();

    public bool CanRestart => true;

    public bool UnattendedRestartAllowed => unattendedRestartAllowed();

    public Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct) =>
        ui() is { } u ? u.ConfirmRestartAsync(peerName, ct) : Task.FromResult(RestartConfirmation.Unavailable);

    public void Restart()
    {
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/r");
        psi.ArgumentList.Add("/t");
        psi.ArgumentList.Add(RestartDelaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add($"{Brand.ProductName}: uzaktan yeniden başlatma (onaylandı).");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("shutdown.exe başlatılamadı.");
        if (!p.WaitForExit(10_000))
            throw new TimeoutException("shutdown.exe yanıt vermedi.");
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"shutdown.exe çıkış kodu {p.ExitCode}.");
    }

    public bool CanLock => !serviceMode || ui() is not null;

    public void LockWorkstation()
    {
        if (serviceMode)
        {
            (ui() ?? throw new InvalidOperationException("Arayüz ajanı yok.")).LockWorkstation();
            return;
        }
        LockCurrentSession();
    }

    /// <summary>Bu sürecin etkileşimli oturumunu kilitler (Win+L). Arayüz ajanı ve kullanıcı uygulaması çağırır.</summary>
    public static void LockCurrentSession()
    {
        if (!ToolsNative.LockWorkStation())
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "LockWorkStation");
    }

    // ── Bilgi parçaları ──────────────────────────────────────────────────────
    /// <summary>"Windows 11 Pro 23H2 (derleme 22631)". Windows 11'de ProductName hâlâ "Windows 10" der: derlemeye göre düzeltilir.</summary>
    public static string? OsName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            if (key?.GetValue("ProductName") is not string product)
                return null;
            string build = key.GetValue("CurrentBuild") as string ?? "";
            if (int.TryParse(build, out int b) && b >= 22000)
                product = product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
            string display = key.GetValue("DisplayVersion") as string ?? "";
            return $"{product}{(display.Length > 0 ? " " + display : "")}{(build.Length > 0 ? $" (derleme {build})" : "")}";
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string? CpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            return (key?.GetValue("ProcessorNameString") as string)?.Trim() is { Length: > 0 } s ? s : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (long Total, long Free) Memory()
    {
        var m = new ToolsNative.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<ToolsNative.MEMORYSTATUSEX>() };
        return ToolsNative.GlobalMemoryStatusEx(ref m) ? ((long)Math.Min(m.ullTotalPhys, long.MaxValue), (long)Math.Min(m.ullAvailPhys, long.MaxValue)) : (0, 0);
    }

    /// <summary>Oturum açmış kullanıcı (yalnızca ad). Servis modunda etkin konsol oturumunun kullanıcısı; yoksa null.</summary>
    private string? LoggedOnUser()
    {
        if (!serviceMode)
            return Environment.UserName;
        if (SessionAgentLauncher.ActiveConsoleSession() is not uint session)
            return null;
        if (!ServiceNative.WTSQuerySessionInformationW(0, session, ServiceNative.WTSUserName, out nint buf, out uint bytes))
            return null;
        try
        {
            return bytes > 2 && Marshal.PtrToStringUni(buf) is { Length: > 0 } name ? name : null;
        }
        finally
        {
            ServiceNative.WTSFreeMemory(buf);
        }
    }
}

internal static partial class ToolsNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LockWorkStation();
}
