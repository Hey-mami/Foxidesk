using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer;

namespace FoxiDesk.Desktop.Tests;

/// <summary>WPF JPEG çözme (ağ iş parçacığında çalışan yol). Yalnızca Windows'ta.</summary>
public class JpegDecodeTests
{
    private static byte[] MakeJpeg(int w, int h, byte b, byte g, byte r)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4)
        {
            px[i] = b;
            px[i + 1] = g;
            px[i + 2] = r;
            px[i + 3] = 255;
        }
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
        var enc = new JpegBitmapEncoder { QualityLevel = 95 };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [WindowsFact]
    public void Decode_ValidTile_ReturnsBgr32Pixels()
    {
        var jpeg = MakeJpeg(16, 8, 200, 100, 50);
        var px = RemoteSurface.DecodeJpeg(jpeg, new PixelRect(0, 0, 16, 8));
        Assert.NotNull(px);
        Assert.Equal(16 * 8 * 4, px!.Length);
        Assert.InRange(px[0], 190, 210);
        Assert.InRange(px[1], 90, 110);
        Assert.InRange(px[2], 40, 60);
    }

    [WindowsFact]
    public void Decode_SizeMismatch_ReturnsNull()
    {
        var jpeg = MakeJpeg(16, 8, 0, 0, 0);
        Assert.Null(RemoteSurface.DecodeJpeg(jpeg, new PixelRect(0, 0, 8, 8)));
    }

    [WindowsFact]
    public void Decode_Garbage_ReturnsNull()
    {
        Assert.Null(RemoteSurface.DecodeJpeg([0xFF, 0xD8, 0x00, 0x01, 0x02], new PixelRect(0, 0, 8, 8)));
        Assert.Null(RemoteSurface.DecodeJpeg(new byte[64], new PixelRect(0, 0, 8, 8)));
    }
}
