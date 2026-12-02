using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace FoxiDesk.Core.Screen;

/// <summary>
/// BGRA32 ↔ NV12 renk dönüşümü (Faz 7, H.264 kodlayıcı girdisi / çözücü çıktısı). BT.709, sınırlı aralık (16–235),
/// 8 bit sabit noktalı tamsayı aritmetiği; iki uç da bu sınıfı kullandığından renkler tutarlıdır.
/// Y düzlemi <see cref="Vector128"/> ile (donanım hızlandırması varsa) 16 piksel birden hesaplanır; renk (UV) 2×2 blok
/// ortalamasıyla skaler. NV12 düzeni: Y düzlemi (<c>pitch × planeHeight</c>) ardından aralıklı UV düzlemi
/// (<c>pitch × planeHeight/2</c>). Hedef kaynaktan büyükse (çift/16'ya hizalama) kenar pikselleri tekrarlanır.
/// Platformdan bağımsızdır; Linux'ta test edilir.
/// </summary>
public static class Nv12Converter
{
    // BT.709 sınırlı aralık, ×256.
    private const int YR = 47, YG = 157, YB = 16;
    private const int UR = -26, UG = -87, UB = 113;
    private const int VR = 112, VG = -102, VB = -10;
    // Ters dönüşüm, ×256.
    private const int CY = 298, CRV = 459, CGU = -55, CGV = -136, CBU = 541;

    /// <summary>NV12 tamponu boyutu (bayt).</summary>
    public static int BufferSize(int pitch, int planeHeight) => checked(pitch * planeHeight + pitch * (planeHeight / 2));

    /// <summary>
    /// BGRA (<paramref name="width"/>×<paramref name="height"/>, satır aralığı <paramref name="stride"/>) → NV12.
    /// <paramref name="outWidth"/>/<paramref name="outHeight"/> çift ve kaynaktan küçük olmamalı; <paramref name="pitch"/> ≥ outWidth.
    /// </summary>
    public static void FromBgra(ReadOnlySpan<byte> bgra, int stride, int width, int height,
                                Span<byte> nv12, int pitch, int outWidth, int outHeight)
    {
        Check(width, height, outWidth, outHeight, pitch);
        if (stride < width * 4 || bgra.Length < (long)stride * (height - 1) + width * 4)
            throw new ArgumentException("BGRA tamponu küçük.", nameof(bgra));
        if (nv12.Length < BufferSize(pitch, outHeight))
            throw new ArgumentException("NV12 tamponu küçük.", nameof(nv12));

        var yPlane = nv12[..(pitch * outHeight)];
        var uvPlane = nv12[(pitch * outHeight)..];

        for (int y = 0; y < outHeight; y++)
        {
            var dst = yPlane.Slice(y * pitch, outWidth);
            if (y >= height)
            {
                yPlane.Slice((height - 1) * pitch, outWidth).CopyTo(dst);
                continue;
            }
            var src = bgra.Slice(y * stride, width * 4);
            LumaRow(src, dst[..width]);
            if (outWidth > width)
                dst[width..].Fill(dst[width - 1]);
        }

        for (int cy = 0; cy < outHeight / 2; cy++)
        {
            int y0 = Math.Min(cy * 2, height - 1), y1 = Math.Min(cy * 2 + 1, height - 1);
            var r0 = bgra.Slice(y0 * stride, width * 4);
            var r1 = bgra.Slice(y1 * stride, width * 4);
            var dst = uvPlane.Slice(cy * pitch, outWidth);
            for (int cx = 0; cx < outWidth / 2; cx++)
            {
                int x0 = Math.Min(cx * 2, width - 1) * 4, x1 = Math.Min(cx * 2 + 1, width - 1) * 4;
                int b = r0[x0] + r0[x1] + r1[x0] + r1[x1];
                int g = r0[x0 + 1] + r0[x1 + 1] + r1[x0 + 1] + r1[x1 + 1];
                int r = r0[x0 + 2] + r0[x1 + 2] + r1[x0 + 2] + r1[x1 + 2];
                // Toplamlar 4 pikselin: ×256'lık katsayı ile /1024 (yuvarlamalı).
                dst[cx * 2] = Clamp(((UR * r + UG * g + UB * b + 512) >> 10) + 128);
                dst[cx * 2 + 1] = Clamp(((VR * r + VG * g + VB * b + 512) >> 10) + 128);
            }
        }
    }

    /// <summary>Tek satırın Y değerleri (vektörlü; kalan pikseller skaler).</summary>
    internal static void LumaRow(ReadOnlySpan<byte> bgraRow, Span<byte> yRow)
    {
        int n = yRow.Length, x = 0;
        if (Vector128.IsHardwareAccelerated && n >= 16)
        {
            ref byte src = ref MemoryMarshal.GetReference(bgraRow);
            ref byte dst = ref MemoryMarshal.GetReference(yRow);
            for (; x <= n - 16; x += 16)
            {
                var a = Luma4(Vector128.LoadUnsafe(ref Unsafe.As<byte, uint>(ref Unsafe.Add(ref src, x * 4))));
                var b = Luma4(Vector128.LoadUnsafe(ref Unsafe.As<byte, uint>(ref Unsafe.Add(ref src, x * 4 + 16))));
                var c = Luma4(Vector128.LoadUnsafe(ref Unsafe.As<byte, uint>(ref Unsafe.Add(ref src, x * 4 + 32))));
                var d = Luma4(Vector128.LoadUnsafe(ref Unsafe.As<byte, uint>(ref Unsafe.Add(ref src, x * 4 + 48))));
                // Değerler 16..235: daraltma kayıpsız.
                var packed = Vector128.Narrow(Vector128.Narrow(a, b), Vector128.Narrow(c, d));
                packed.StoreUnsafe(ref Unsafe.Add(ref dst, x));
            }
        }
        for (; x < n; x++)
        {
            int o = x * 4;
            yRow[x] = (byte)(((YR * bgraRow[o + 2] + YG * bgraRow[o + 1] + YB * bgraRow[o] + 128) >> 8) + 16);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> Luma4(Vector128<uint> px)
    {
        var mask = Vector128.Create(0xFFu);
        var b = px & mask;
        var g = (px >>> 8) & mask;
        var r = (px >>> 16) & mask;
        return ((r * (uint)YR + g * (uint)YG + b * (uint)YB + Vector128.Create(128u)) >>> 8) + Vector128.Create(16u);
    }

    /// <summary>
    /// NV12 → BGRA (alfa 255). <paramref name="width"/>×<paramref name="height"/> görünür alan (sol üstten kırpılır);
    /// kaynak düzlemleri <paramref name="pitch"/> satır aralıklı, Y düzlemi <paramref name="planeHeight"/> satır.
    /// </summary>
    public static void ToBgra(ReadOnlySpan<byte> nv12, int pitch, int planeHeight, int width, int height,
                              Span<byte> bgra, int stride)
    {
        if (width < 1 || height < 1 || planeHeight < height || pitch < width)
            throw new ArgumentOutOfRangeException(nameof(width), "Geçersiz NV12 boyutu.");
        if (nv12.Length < (long)pitch * planeHeight + (long)pitch * ((height + 1) / 2 - 1) + ((width + 1) & ~1))
            throw new ArgumentException("NV12 tamponu küçük.", nameof(nv12));
        if (stride < width * 4 || bgra.Length < (long)stride * (height - 1) + width * 4)
            throw new ArgumentException("BGRA tamponu küçük.", nameof(bgra));

        var yPlane = nv12;
        var uvPlane = nv12[(pitch * planeHeight)..];
        for (int y = 0; y < height; y++)
        {
            var yRow = yPlane.Slice(y * pitch, width);
            var uvRow = uvPlane[((y >> 1) * pitch)..];
            var dst = bgra.Slice(y * stride, width * 4);
            for (int x = 0; x < width; x++)
            {
                int c = CY * (yRow[x] - 16);
                int u = uvRow[x & ~1] - 128, v = uvRow[(x & ~1) + 1] - 128;
                int o = x * 4;
                dst[o] = Clamp((c + CBU * u + 128) >> 8);
                dst[o + 1] = Clamp((c + CGU * u + CGV * v + 128) >> 8);
                dst[o + 2] = Clamp((c + CRV * v + 128) >> 8);
                dst[o + 3] = 255;
            }
        }
    }

    private static void Check(int width, int height, int outWidth, int outHeight, int pitch)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "Boyut sıfır.");
        if (outWidth < width || outHeight < height || (outWidth & 1) != 0 || (outHeight & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(outWidth), "Hedef boyut çift ve kaynaktan küçük olmamalı.");
        ArgumentOutOfRangeException.ThrowIfLessThan(pitch, outWidth);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);
}
