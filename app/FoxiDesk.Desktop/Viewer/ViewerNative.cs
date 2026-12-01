using System.Runtime.InteropServices;
using System.Windows.Interop;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>Viewer'ın ihtiyaç duyduğu birkaç user32 çağrısı (elle yazılmış; CsWin32 yalnızca FoxiDesk.Windows'ta).</summary>
internal static partial class ViewerNative
{
    public const int WM_KEYFIRST = 0x0100;
    public const int WM_KEYLAST = 0x0109;
    public const int WM_MOUSEHWHEEL = 0x020E;
    public const int WM_SYSCOMMAND = 0x0112;
    public const int SC_KEYMENU = 0xF100;
    public const uint PM_NOREMOVE = 0x0000;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeMsg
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
    public static partial bool PeekMessage(out NativeMsg msg, nint hWnd, uint filterMin, uint filterMax, uint removeMsg);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TranslateMessage(in NativeMsg msg);

    /// <summary>WPF <see cref="MSG"/> → TranslateMessage (WM_CHAR'ları kuyruğa koyar).</summary>
    public static void Translate(in MSG m)
    {
        var n = new NativeMsg
        {
            hwnd = m.hwnd,
            message = unchecked((uint)m.message),
            wParam = unchecked((nuint)(nint)m.wParam),
            lParam = m.lParam,
            time = unchecked((uint)m.time),
            ptX = m.pt_x,
            ptY = m.pt_y,
        };
        TranslateMessage(in n);
    }

    /// <summary>Gerçek kuyruğa PeekMessage ile bakan <see cref="IKeyLookahead"/>.</summary>
    public sealed class Lookahead(nint hwnd, uint currentTime) : IKeyLookahead
    {
        public bool NextIsSameTimeRightAltDown()
        {
            if (!PeekMessage(out var next, hwnd, WM_KEYFIRST, WM_KEYLAST, PM_NOREMOVE)) return false;
            if (next.message is not (KeyTranslator.WM_KEYDOWN or KeyTranslator.WM_SYSKEYDOWN)) return false;
            var nscan = (next.lParam >> 16) & 0xFF;
            var nextExt = ((next.lParam >> 24) & 1) != 0;
            return nscan == KeyTranslator.ScanAlt && nextExt && next.time == currentTime;
        }

        public PeekedChar PeekChar()
        {
            if (!PeekMessage(out var next, hwnd, KeyTranslator.WM_CHAR, KeyTranslator.WM_DEADCHAR, PM_NOREMOVE)) return PeekedChar.None;
            if (next.message == KeyTranslator.WM_DEADCHAR) return PeekedChar.Dead;
            var c = (char)next.wParam;
            return c >= 0x20 && c != 0x7F ? PeekedChar.Printable : PeekedChar.Control;
        }
    }
}
