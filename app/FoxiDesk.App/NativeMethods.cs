using System.Runtime.InteropServices;

namespace FoxiDesk.App;

/// <summary>Arayüzün ihtiyaç duyduğu birkaç user32 çağrısı (elle yazılmış, CsWin32 yalnızca FoxiDesk.Windows'ta).</summary>
internal static partial class NativeMethods
{
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_CHAR = 0x0102;
    public const int WM_DEADCHAR = 0x0103;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;
    public const int WM_SYSCHAR = 0x0106;
    public const int WM_SYSDEADCHAR = 0x0107;
    public const int WM_KEYFIRST = 0x0100;
    public const int WM_KEYLAST = 0x0109;
    public const int WM_GETDLGCODE = 0x0087;
    public const int WM_MOUSEHWHEEL = 0x020E;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int WM_SYSCOMMAND = 0x0112;
    public const int WM_NCHITTEST = 0x0084;

    public const int MA_NOACTIVATE = 3;
    public const int HTCLIENT = 1;
    public const int DLGC_WANTALLKEYS = 0x0004;
    public const int DLGC_WANTARROWS = 0x0001;
    public const int DLGC_WANTTAB = 0x0002;
    public const int DLGC_WANTCHARS = 0x0080;

    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const uint PM_NOREMOVE = 0x0000;

    public static readonly nint HWND_TOPMOST = -1;
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PeekMessage(out MSG msg, nint hWnd, uint filterMin, uint filterMax, uint removeMsg);

    [LibraryImport("user32.dll")]
    public static partial int GetMessageTime();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint hIcon);
}
