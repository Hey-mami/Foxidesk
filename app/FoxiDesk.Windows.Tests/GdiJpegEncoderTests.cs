using System.Drawing;
using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Imaging;

namespace FoxiDesk.Windows.Tests;

/// <summary>GdiJpegEncoder gidiş-dönüş: sentetik BGRA → JPEG → GDI+ ile çöz → boyut ve renkler (JPEG toleransıyla).</summary>
public sealed class GdiJpegEncoderTests(ITestOutputHelper output)
{
    private const byte OutsideB = 255, OutsideG = 0, OutsideR = 255; // dikdörtgen dışı: macenta

    // Mavi = x eğimi, yeşil sabit, kırmızı = y eğimi: B/R yer değiştirmesi veya kayık ofset büyük hata verir.
    private static (byte B, byte G, byte R) Pattern(int x, int y, int w, int h) =>
        ((byte)(w <= 1 ? 40 : 40 + x * 180 / (w - 1)), 128, (byte)(h <= 1 ? 200 : 200 - y * 160 / (h - 1)));

    [WindowsTheory]
    [InlineData(64, 64, 0, 0, 0, 64, 64)]     // tam tampon, dolgu yok
    [InlineData(100, 80, 12, 10, 7, 33, 17)]  // tek boyutlar, ofset, satır dolgusu
    [InlineData(50, 40, 4, 49, 39, 1, 1)]     // 1×1, sağ-alt köşe
    [InlineData(300, 20, 8, 3, 1, 257, 19)]   // geniş, tek genişlik
    [InlineData(9, 130, 0, 1, 2, 7, 127)]     // dar ve uzun
    public void Encodes_rect_with_offset_and_stride_padding(int bufW, int bufH, int padBytes, int rx, int ry, int rw, int rh)
    {
        int stride = bufW * 4 + padBytes;
        var buf = new byte[stride * bufH];
        for (int y = 0; y < bufH; y++)
        {
            for (int x = 0; x < bufW; x++)
            {
                int o = y * stride + x * 4;
                bool inside = x >= rx && x < rx + rw && y >= ry && y < ry + rh;
                var (b, g, r) = inside ? Pattern(x - rx, y - ry, rw, rh) : (OutsideB, OutsideG, OutsideR);
                buf[o] = b; buf[o + 1] = g; buf[o + 2] = r; buf[o + 3] = 255;
            }
            for (int p = bufW * 4; p < stride; p++) buf[y * stride + p] = 0xEE; // dolgu baytları çöp
        }

        var jpeg = new GdiJpegEncoder().EncodeJpeg(buf, stride, new PixelRect(rx, ry, rw, rh), 90);
        Assert.True(jpeg.Length > 4 && jpeg[0] == 0xFF && jpeg[1] == 0xD8, "Çıktı JPEG (FF D8) ile başlamalı.");

        using var ms = new MemoryStream(jpeg);
        using var img = (Bitmap)Image.FromStream(ms);
        Assert.True(img.Width == rw && img.Height == rh, $"JPEG boyutu {img.Width}×{img.Height}, beklenen {rw}×{rh}.");

        long sumErr = 0;
        int maxErr = 0;
        for (int y = 0; y < rh; y++)
        {
            for (int x = 0; x < rw; x++)
            {
                var c = img.GetPixel(x, y);
                var (b, g, r) = Pattern(x, y, rw, rh);
                int e = Math.Abs(c.B - b) + Math.Abs(c.G - g) + Math.Abs(c.R - r);
                sumErr += e;
                maxErr = Math.Max(maxErr, e);
            }
        }
        double meanPerChannel = sumErr / (3.0 * rw * rh);
        output.WriteLine($"{rw}×{rh}@({rx},{ry}) stride {stride}: {jpeg.Length} bayt, kanal başına ort. hata {meanPerChannel:F2}, en büyük piksel hatası {maxErr}");
        Assert.True(meanPerChannel < 8,
            $"Renkler çok farklı (kanal başına ortalama hata {meanPerChannel:F2} ≥ 8): ofset/stride/BGR sırası hatalı olabilir.");
        Assert.True(maxErr < 120,
            $"Bir piksel çok farklı (toplam kanal hatası {maxErr}): dikdörtgen dışındaki macenta veya dolgu baytları sızmış olabilir.");
    }

    [WindowsFact]
    public void Rejects_rect_outside_buffer()
    {
        var enc = new GdiJpegEncoder();
        var buf = new byte[16 * 4 * 16];
        Assert.Throws<ArgumentOutOfRangeException>(() => enc.EncodeJpeg(buf, 64, new PixelRect(10, 0, 8, 8), 70));
        Assert.Throws<ArgumentOutOfRangeException>(() => enc.EncodeJpeg(buf, 64, new PixelRect(0, 10, 8, 8), 70));
        Assert.Throws<ArgumentOutOfRangeException>(() => enc.EncodeJpeg(buf, 64, new PixelRect(-1, 0, 8, 8), 70));
        Assert.Throws<ArgumentException>(() => enc.EncodeJpeg(buf, 64, new PixelRect(0, 0, 0, 8), 70));
    }
}
