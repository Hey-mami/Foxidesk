using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Windows.Imaging;

/// <summary>GDI+ ile JPEG kodlayıcı. İş parçacığı güvenlidir (her çağrı kendi nesnelerini kullanır).</summary>
public sealed class GdiJpegEncoder : IImageEncoder
{
    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public byte[] EncodeJpeg(ReadOnlySpan<byte> bgra, int stride, PixelRect rect, int quality)
    {
        if (rect.IsEmpty) throw new ArgumentException("Boş dikdörtgen.", nameof(rect));
        if (rect.X < 0 || rect.Y < 0 || stride < rect.Right * 4)
            throw new ArgumentOutOfRangeException(nameof(rect));
        var lastByte = (long)(rect.Bottom - 1) * stride + (long)rect.Right * 4;
        if (lastByte > bgra.Length) throw new ArgumentOutOfRangeException(nameof(rect));

        using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, rect.Width, rect.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            var rowBytes = rect.Width * 4;
            for (var y = 0; y < rect.Height; y++)
            {
                var src = bgra.Slice((rect.Y + y) * stride + rect.X * 4, rowBytes);
                unsafe
                {
                    src.CopyTo(new Span<byte>((byte*)data.Scan0 + (long)y * data.Stride, rowBytes));
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        using var ms = new MemoryStream(rect.Width * rect.Height / 4 + 1024);
        using var parameters = new EncoderParameters(1);
        using var qualityParam = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
        parameters.Param[0] = qualityParam;
        try
        {
            bmp.Save(ms, JpegCodec, parameters);
        }
        catch (ExternalException e)
        {
            throw new InvalidOperationException("JPEG kodlanamadı.", e);
        }
        return ms.ToArray();
    }
}
