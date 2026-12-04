using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Core.Platform;

/// <summary>
/// S5-3: platformdan bağımsız sistem bilgisi parçaları (.NET API'leri). Windows katmanı işletim sistemi adı, işlemci adı,
/// boş bellek ve oturum açmış kullanıcıyı kendisi doldurur. Seri numarası, donanım kimliği, kullanıcı listesi toplanmaz.
/// </summary>
public static class SystemInfoBasics
{
    /// <summary>Temel özet (Linux testlerinde de çalışır).</summary>
    public static RemoteSystemInfo Collect(IReadOnlyList<MonitorInfo> displays, string? userName = null) => new(
        RuntimeInformation.OSDescription,
        Environment.MachineName,
        userName,
        RuntimeInformation.ProcessArchitecture.ToString(),
        Environment.ProcessorCount,
        TotalMemoryBytes(),
        0,
        FixedDisks(),
        Displays(displays),
        Uptime(),
        LanIpv4Addresses());

    public static TimeSpan Uptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Fiziksel bellek (GC'nin gördüğü; konteynerde sınır). Bilinmiyorsa 0.</summary>
    public static long TotalMemoryBytes()
    {
        try { return Math.Max(0, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes); }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException) { return 0; }
    }

    /// <summary>Hazır, sabit sürücüler (ad + toplam/boş). Okunamayan sürücü atlanır.</summary>
    public static IReadOnlyList<RemoteDisk> FixedDisks()
    {
        var list = new List<RemoteDisk>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0)
                        continue;
                    string name = OperatingSystem.IsWindows() ? d.Name.TrimEnd('\\') : d.Name;
                    list.Add(new RemoteDisk(name, d.TotalSize, d.AvailableFreeSpace));
                    if (list.Count >= 26)
                        break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Bu sürücü okunamadı.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return list;
    }

    public static IReadOnlyList<RemoteDisplay> Displays(IReadOnlyList<MonitorInfo> monitors) =>
        [.. monitors.Take(16).Select(m => new RemoteDisplay($"Monitör {Math.Clamp(m.Index, 0, 98) + 1}", m.Width, m.Height, m.Primary))];

    /// <summary>Etkin, döngü/tünel olmayan arayüzlerin IPv4 adresleri (en fazla 16).</summary>
    public static IReadOnlyList<string> LanIpv4Addresses()
    {
        var list = new List<string>();
        foreach (var ni in ActiveInterfaces())
        {
            try
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ua.Address))
                        list.Add(ua.Address.ToString());
                }
            }
            catch (NetworkInformationException)
            {
            }
        }
        return [.. list.Distinct().Take(16)];
    }

    /// <summary>
    /// Wake-on-LAN için etkin yerel ağ bağdaştırıcısının MAC adresi: IPv4 adresi ve varsayılan ağ geçidi olan ilk arayüz;
    /// kablolu (Ethernet) tercih edilir (WoL genelde yalnızca kabloluda çalışır). Bulunamazsa null.
    /// </summary>
    public static string? PrimaryMacAddress()
    {
        string? best = null;
        int bestScore = -1;
        foreach (var ni in ActiveInterfaces())
        {
            try
            {
                var props = ni.GetIPProperties();
                bool hasV4 = props.UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                if (!hasV4)
                    continue;
                if (!MacAddress.TryNormalize(Convert.ToHexString(ni.GetPhysicalAddress().GetAddressBytes()), out var mac))
                    continue;
                int score = (props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork) ? 2 : 0)
                    + (ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet ? 1 : 0);
                if (score > bestScore)
                {
                    best = mac;
                    bestScore = score;
                }
            }
            catch (NetworkInformationException)
            {
            }
        }
        return best;
    }

    private static IEnumerable<NetworkInterface> ActiveInterfaces()
    {
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { yield break; }
        foreach (var ni in all)
        {
            if (ni.OperationalStatus == OperationalStatus.Up
                && ni.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                yield return ni;
        }
    }
}
