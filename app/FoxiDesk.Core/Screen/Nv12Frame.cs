using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Screen;

/// <summary>
/// S7 (P7): kodlayıcının kalıcı NV12 girdi tamponu. İlk karede (veya <c>dirty == null</c> iken) tüm ekran dönüştürülür;
/// sonra yalnızca değişen bölgeler (<see cref="Nv12Converter.FromBgraRegion"/>). Sonuç her zaman son karenin tam
/// dönüşümüyle bayt bayt aynıdır (Linux testleri). Platformdan bağımsızdır; tek iş parçacığından kullanılır.
/// </summary>
public sealed class Nv12Frame
{
    /// <param name="width">Kaynak (ekran) genişliği.</param>
    /// <param name="height">Kaynak yüksekliği.</param>
    /// <param name="outWidth">Kodlayıcı genişliği (çift, ≥ width; satır aralığı da budur).</param>
    /// <param name="outHeight">Kodlayıcı yüksekliği (çift, ≥ height).</param>
    public Nv12Frame(int width, int height, int outWidth, int outHeight)
    {
        if (width < 1 || height < 1 || outWidth < width || outHeight < height || (outWidth & 1) != 0 || (outHeight & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(outWidth), "Geçersiz NV12 boyutu.");
        Width = width;
        Height = height;
        OutWidth = outWidth;
        OutHeight = outHeight;
        Buffer = new byte[Nv12Converter.BufferSize(outWidth, outHeight)];
    }

    public int Width { get; }
    public int Height { get; }
    public int OutWidth { get; }
    public int OutHeight { get; }
    public int Pitch => OutWidth;
    /// <summary>NV12 baytları (<see cref="Nv12Converter.BufferSize"/>(Pitch, OutHeight)).</summary>
    public byte[] Buffer { get; }
    /// <summary>En az bir kare hazırlandı mı.</summary>
    public bool HasFrame { get; private set; }
    /// <summary>Son <see cref="Stage"/>'de dönüştürülen kaynak piksel sayısı (ölçüm/test).</summary>
    public long LastStagedPixels { get; private set; }

    /// <summary>Kareyi hazırlar: <paramref name="dirty"/> null veya ilk kare ise tamamı, aksi hâlde yalnızca bölgeler.</summary>
    public void Stage(ReadOnlySpan<byte> bgra, int stride, IReadOnlyList<PixelRect>? dirty)
    {
        long area = (long)Width * Height;
        long sum = 0;
        if (dirty is not null && HasFrame)
        {
            foreach (var r in dirty)
                sum += (long)Math.Max(0, r.Width) * Math.Max(0, r.Height);
        }
        if (dirty is null || !HasFrame || sum >= area)
        {
            Nv12Converter.FromBgra(bgra, stride, Width, Height, Buffer, Pitch, OutWidth, OutHeight);
            HasFrame = true;
            LastStagedPixels = area;
            return;
        }
        foreach (var r in dirty)
            Nv12Converter.FromBgraRegion(bgra, stride, Width, Height, Buffer, Pitch, OutWidth, OutHeight, r);
        LastStagedPixels = sum;
    }

    /// <summary>Bir sonraki <see cref="Stage"/> tüm kareyi dönüştürsün (ör. kaynak değişti).</summary>
    public void Invalidate() => HasFrame = false;
}
