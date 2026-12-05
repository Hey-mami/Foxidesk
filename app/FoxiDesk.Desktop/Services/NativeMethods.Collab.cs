using System.Runtime.InteropServices;

namespace FoxiDesk.Desktop.Services;

/// <summary>S5-1: çizim kaplaması (tıklama geçirgen pencere) ve sohbet bildirimi (görev çubuğunda yanıp sönme).</summary>
internal static partial class NativeMethods
{
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_LAYERED = 0x00080000;

    public const uint FLASHW_TRAY = 0x00000002;
    public const uint FLASHW_TIMERNOFG = 0x0000000C;

    [StructLayout(LayoutKind.Sequential)]
    public struct FLASHWINFO
    {
        public uint cbSize;
        public nint hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FlashWindowEx(ref FLASHWINFO info);

    /// <summary>Pencere ön planda değilse görev çubuğu düğmesini, pencere öne gelene kadar yanıp söndürür.</summary>
    public static void FlashUntilForeground(nint hwnd)
    {
        if (hwnd == 0) return;
        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = hwnd,
            dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG,
            uCount = 0,
            dwTimeout = 0,
        };
        FlashWindowEx(ref info);
    }
}
