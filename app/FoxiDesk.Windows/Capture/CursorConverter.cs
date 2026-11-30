using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FoxiDesk.Windows.Capture;

/// <summary>İmleç şekillerini düz BGRA32'ye (ön çarpımsız alfa) çevirir. "Ters çevir" (XOR) pikselleri siyah çizilir.</summary>
internal static class CursorConverter
{
    private const int TypeMonochrome = 1;
    private const int TypeColor = 2;
    private const int TypeMaskedColor = 4;

    public static CursorShape? FromDxgi(byte[] src, int type, int width, int height, int pitch, int hotX, int hotY, int maxSide)
    {
        if (width <= 0 || height <= 0 || pitch <= 0) return null;
        var h = type == TypeMonochrome ? height / 2 : height;
        if (h <= 0 || width > maxSide || h > maxSide) return null;
        var dst = new byte[width * h * 4];

        switch (type)
        {
            case TypeColor:
                if ((long)pitch * h > src.Length) return null;
                for (var y = 0; y < h; y++)
                    Buffer.BlockCopy(src, y * pitch, dst, y * width * 4, width * 4);
                break;

            case TypeMaskedColor:
                if ((long)pitch * h > src.Length) return null;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var s = y * pitch + x * 4;
                        var d = (y * width + x) * 4;
                        var mask = src[s + 3];
                        var rgbZero = src[s] == 0 && src[s + 1] == 0 && src[s + 2] == 0;
                        if (mask == 0)
                        {
                            dst[d] = src[s]; dst[d + 1] = src[s + 1]; dst[d + 2] = src[s + 2]; dst[d + 3] = 255;
                        }
                        else if (!rgbZero)
                        {
                            dst[d + 3] = 255; // XOR: siyah ile yaklaşık
                        }
                        // aksi halde saydam (sıfır)
                    }
                }
                break;

            case TypeMonochrome:
                if ((long)pitch * height > src.Length) return null;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var bit = 0x80 >> (x & 7);
                        var and = (src[y * pitch + (x >> 3)] & bit) != 0;
                        var xor = (src[(y + h) * pitch + (x >> 3)] & bit) != 0;
                        var d = (y * width + x) * 4;
                        if (!and && !xor) { dst[d + 3] = 255; }                                                  // siyah
                        else if (!and && xor) { dst[d] = 255; dst[d + 1] = 255; dst[d + 2] = 255; dst[d + 3] = 255; } // beyaz
                        else if (and && xor) { dst[d + 3] = 255; }                                               // ters → siyah
                        // and && !xor → saydam
                    }
                }
                break;

            default:
                return null;
        }
        return new CursorShape(width, h, Math.Clamp(hotX, 0, width - 1), Math.Clamp(hotY, 0, h - 1), dst);
    }

    /// <summary>GDI imleç tutamacından şekil üretir (en iyi çaba). Tutamaç paylaşımlıdır, yok edilmez.</summary>
    public static unsafe CursorShape? FromHCursor(nint hCursor, int maxSide)
    {
        if (hCursor == 0) return null;
        ICONINFO ii;
        if (!PInvoke.GetIconInfo((HICON)hCursor, &ii)) return null;
        try
        {
            using var icon = Icon.FromHandle(hCursor);
            using var bmp = icon.ToBitmap();
            if (bmp.Width <= 0 || bmp.Height <= 0 || bmp.Width > maxSide || bmp.Height > maxSide) return null;
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var dst = new byte[bmp.Width * bmp.Height * 4];
                for (var y = 0; y < bmp.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, dst, y * bmp.Width * 4, bmp.Width * 4);
                return new CursorShape(bmp.Width, bmp.Height,
                    Math.Clamp((int)ii.xHotspot, 0, bmp.Width - 1), Math.Clamp((int)ii.yHotspot, 0, bmp.Height - 1), dst);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
        catch (Exception e) when (e is ArgumentException or ExternalException)
        {
            return null;
        }
        finally
        {
            if (!ii.hbmMask.IsNull) PInvoke.DeleteObject(ii.hbmMask);
            if (!ii.hbmColor.IsNull) PInvoke.DeleteObject(ii.hbmColor);
        }
    }
}
