using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace FoxiDesk.Windows.Capture;

/// <summary>Bir monitörün iç kaydı: genel <see cref="MonitorInfo"/> + GDI aygıt adı ("\\.\DISPLAY1").</summary>
internal sealed record MonitorEntry(MonitorInfo Info, string DeviceName);

/// <summary>
/// Masaüstüne bağlı monitörleri listeler (EnumDisplayMonitors + GetMonitorInfo). Koordinatlar fiziksel
/// piksel cinsindendir; bunun için süreç PerMonitorV2 DPI farkındalığıyla çalışmalıdır (App manifest'i).
/// DXGI ve GDI yakalayıcılar aynı listeyi kullanır, böylece monitör sıra numaraları her iki yolda da aynıdır.
/// </summary>
internal static unsafe class MonitorEnumerator
{
    public static IReadOnlyList<MonitorEntry> Enumerate()
    {
        var raw = new List<(RECT Rect, bool Primary, string Device)>();
        var handle = GCHandle.Alloc(raw);
        try
        {
            PInvoke.EnumDisplayMonitors(default, (RECT*)null, &Callback, (LPARAM)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        // Soldan sağa, yukarıdan aşağıya sırala: viewer'daki "1, 2, 3" sırası fiziksel yerleşime uysun.
        raw.Sort((a, b) => a.Rect.left != b.Rect.left ? a.Rect.left.CompareTo(b.Rect.left) : a.Rect.top.CompareTo(b.Rect.top));

        var list = new List<MonitorEntry>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var (r, primary, device) = raw[i];
            var shortName = device.StartsWith(@"\\.\", StringComparison.Ordinal) ? device[4..] : device;
            list.Add(new MonitorEntry(
                new MonitorInfo(i, shortName, r.left, r.top, r.right - r.left, r.bottom - r.top, primary),
                device));
        }
        return list;
    }

    /// <summary>
    /// Listeyi yeniden okur ve önceki seçimi aygıt adıyla (sıra numarasıyla değil) korur: çözünürlük/düzen değişince
    /// sıralama kayabilir. Seçili aygıt artık yoksa birincil monitör seçilir. Liste boşsa 0 döner.
    /// </summary>
    public static (IReadOnlyList<MonitorEntry> Monitors, int Selected) Refresh(IReadOnlyList<MonitorEntry> previous, int selected)
    {
        var device = selected >= 0 && selected < previous.Count ? previous[selected].DeviceName : null;
        var list = Enumerate();
        if (device != null)
        {
            for (var i = 0; i < list.Count; i++)
                if (string.Equals(list[i].DeviceName, device, StringComparison.OrdinalIgnoreCase))
                    return (list, i);
        }
        return (list, PrimaryIndex(list));
    }

    public static int PrimaryIndex(IReadOnlyList<MonitorEntry> monitors)
    {
        for (var i = 0; i < monitors.Count; i++)
            if (monitors[i].Info.Primary) return i;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static BOOL Callback(HMONITOR monitor, HDC hdc, RECT* clip, LPARAM data)
    {
        try
        {
            var list = (List<(RECT, bool, string)>)GCHandle.FromIntPtr((nint)data.Value).Target!;
            MONITORINFOEXW info = default;
            info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
            if (PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info))
            {
                var primary = (info.monitorInfo.dwFlags & PInvoke.MONITORINFOF_PRIMARY) != 0;
                list.Add((info.monitorInfo.rcMonitor, primary, info.szDevice.ToString()));
            }
        }
        catch
        {
            // Yönetilmeyen geri çağrıdan istisna sızdırılmaz.
        }
        return true;
    }
}
