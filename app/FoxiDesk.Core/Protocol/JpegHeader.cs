using System.Buffers.Binary;

namespace FoxiDesk.Core.Protocol;

/// <summary>
/// JPEG başlığının (SOF) en az ayrıştırması. Viewer, host'tan gelen karoları arayüzün kod çözücüsüne
/// (GDI+) vermeden önce bunu kullanır: kötü niyetli bir host, 64×64'lük karo içine 60000×60000 piksellik
/// bir JPEG başlığı koyarak viewer'a gigabaytlarca bellek ayırtabilir ("decompression bomb").
/// Yalnızca temel (baseline, SOF0), genişletilmiş (SOF1) ve aşamalı (progressive, SOF2) Huffman JPEG kabul edilir;
/// kayıpsız/hiyerarşik/aritmetik türler reddedilir (kod çözücünün saldırı yüzeyini daraltır).
/// Bu bir JPEG kod çözücü değildir; yalnızca bildirilen boyutları okur.
/// </summary>
internal static class JpegHeader
{
    /// <summary>SOF segmentinden genişlik/yüksekliği okur. Desteklenmeyen veya bozuk başlıkta false döner.</summary>
    public static bool TryReadFrameSize(ReadOnlySpan<byte> d, out int width, out int height)
    {
        width = height = 0;
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8)
            return false; // SOI yok
        int i = 2;
        while (i < d.Length)
        {
            if (d[i] != 0xFF)
                return false;
            while (i < d.Length && d[i] == 0xFF)
                i++; // dolgu baytları
            if (i >= d.Length)
                return false;
            byte m = d[i++];
            if (m == 0x01 || m is >= 0xD0 and <= 0xD7)
                continue; // uzunluksuz işaretler
            if (m is 0x00 or 0xD8 or 0xD9 or 0xDA)
                return false; // SOF'tan önce SOI/EOI/SOS: geçersiz
            if (d.Length - i < 2)
                return false;
            int len = BinaryPrimitives.ReadUInt16BigEndian(d[i..]);
            if (len < 2 || len > d.Length - i)
                return false;
            if (m is 0xC0 or 0xC1 or 0xC2)
            {
                // P(1) Y(2) X(2) Nf(1) + Nf × 3
                if (len < 8)
                    return false;
                int nf = d[i + 7];
                if (nf is < 1 or > 4 || len != 8 + 3 * nf)
                    return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 3)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 5)..]);
                return width > 0 && height > 0;
            }
            if (m is 0xC3 or >= 0xC5 and <= 0xC7 or >= 0xC9 and <= 0xCB or >= 0xCD and <= 0xCF)
                return false; // desteklenmeyen SOF türü
            i += len;
        }
        return false;
    }
}
