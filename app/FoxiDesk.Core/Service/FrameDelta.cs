using System.Buffers.Binary;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S4-2: ajan → servis kare aktarımı. Ajan yalnızca değişen dikdörtgenlerin ham BGRA piksellerini gönderir; servis
/// tam ekran tamponunu kendisi tutar (<see cref="FrameAssembler"/>) ve <c>HostSession</c>'a sıradan bir
/// <see cref="CapturedFrame"/> verir. Böylece 1080p'de her karede 8 MB kopyalanmaz.
/// <code>
/// u16 w, u16 h, u8 bayrak (bit0 tam kare, bit1 imleç), u16 n, n × (u16 x, y, w, h),
/// [bit1: u32 len + CURSOR yükü (docs/protocol.md 0x12)], sonra her dikdörtgenin satır satır BGRA pikselleri.
/// </code>
/// </summary>
internal static class FrameDelta
{
    private const byte FlagFull = 1, FlagCursor = 2;

    /// <summary>Kareyi kodlar. <paramref name="forceFull"/> veya çok fazla dikdörtgen → tüm ekran.</summary>
    public static byte[] Encode(CapturedFrame f, bool forceFull)
    {
        ArgumentNullException.ThrowIfNull(f);
        if (f.Width is < 1 or > AgentLimits.MaxScreenEdge || f.Height is < 1 or > AgentLimits.MaxScreenEdge)
            throw new ArgumentOutOfRangeException(nameof(f), "Desteklenmeyen ekran boyutu.");
        if (f.Stride < f.Width * 4 || (long)f.Stride * f.Height > f.Bgra.Length)
            throw new ArgumentOutOfRangeException(nameof(f), "Geçersiz tampon.");

        bool full = forceFull || f.FullFrame || f.DirtyRects.Count == 0 || f.DirtyRects.Count > AgentLimits.MaxDirtyRects;
        var rects = new List<PixelRect>();
        if (full)
        {
            rects.Add(new PixelRect(0, 0, f.Width, f.Height));
        }
        else
        {
            foreach (var r in f.DirtyRects)
            {
                int x0 = Math.Clamp(r.X, 0, f.Width), y0 = Math.Clamp(r.Y, 0, f.Height);
                int x1 = Math.Clamp(r.Right, 0, f.Width), y1 = Math.Clamp(r.Bottom, 0, f.Height);
                if (x1 > x0 && y1 > y0)
                    rects.Add(new PixelRect(x0, y0, x1 - x0, y1 - y0));
            }
            if (rects.Count == 0)
            {
                full = true;
                rects.Add(new PixelRect(0, 0, f.Width, f.Height));
            }
        }

        byte[]? cursor = null;
        if (f.Cursor is { } c)
        {
            try { cursor = Messages.EncodeCursor(c); }
            catch (ArgumentOutOfRangeException) { cursor = Messages.EncodeCursor(c with { Shape = null }); }
        }

        long pixels = 0;
        foreach (var r in rects)
            pixels += (long)r.Width * r.Height * 4;
        long size = 7 + rects.Count * 8L + (cursor is null ? 0 : 4 + cursor.Length) + pixels;
        if (size > AgentLimits.MaxFrameLength - 5)
            throw new ArgumentOutOfRangeException(nameof(f), "Kare çok büyük.");

        var buf = new byte[size];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(s, (ushort)f.Width);
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], (ushort)f.Height);
        s[4] = (byte)((full ? FlagFull : 0) | (cursor is null ? 0 : FlagCursor));
        BinaryPrimitives.WriteUInt16BigEndian(s[5..], (ushort)rects.Count);
        int o = 7;
        foreach (var r in rects)
        {
            BinaryPrimitives.WriteUInt16BigEndian(s[o..], (ushort)r.X);
            BinaryPrimitives.WriteUInt16BigEndian(s[(o + 2)..], (ushort)r.Y);
            BinaryPrimitives.WriteUInt16BigEndian(s[(o + 4)..], (ushort)r.Width);
            BinaryPrimitives.WriteUInt16BigEndian(s[(o + 6)..], (ushort)r.Height);
            o += 8;
        }
        if (cursor is not null)
        {
            BinaryPrimitives.WriteUInt32BigEndian(s[o..], (uint)cursor.Length);
            cursor.CopyTo(s[(o + 4)..]);
            o += 4 + cursor.Length;
        }
        var src = f.Bgra.AsSpan();
        foreach (var r in rects)
        {
            int row = r.Width * 4;
            for (int y = 0; y < r.Height; y++)
            {
                src.Slice((r.Y + y) * f.Stride + r.X * 4, row).CopyTo(s[o..]);
                o += row;
            }
        }
        return buf;
    }
}

/// <summary>
/// Servis tarafı: <see cref="FrameDelta"/> mesajlarını tam ekran tamponuna uygular. Ajandan gelen her şey doğrulanır
/// (boyut, dikdörtgen sınırları, uzunluk); hata <see cref="AgentProtocolException"/>.
/// </summary>
internal sealed class FrameAssembler
{
    private byte[] _buf = [];
    private int _w, _h;

    /// <summary>Sonraki kare tam kare olmalı (ajan değişti / yakalayıcı yeniden açıldı).</summary>
    public void Reset()
    {
        _w = 0;
        _h = 0;
    }

    public CapturedFrame Apply(ReadOnlySpan<byte> p)
    {
        if (p.Length < 7)
            throw new AgentProtocolException("Kare kısa.");
        int w = BinaryPrimitives.ReadUInt16BigEndian(p);
        int h = BinaryPrimitives.ReadUInt16BigEndian(p[2..]);
        byte flags = p[4];
        int n = BinaryPrimitives.ReadUInt16BigEndian(p[5..]);
        if (w is < 1 or > AgentLimits.MaxScreenEdge || h is < 1 or > AgentLimits.MaxScreenEdge
            || (flags & ~3) != 0 || n is < 1 or > AgentLimits.MaxDirtyRects)
            throw new AgentProtocolException("Kare başlığı geçersiz.");
        bool full = (flags & 1) != 0;
        if (!full && (w != _w || h != _h))
            throw new AgentProtocolException("Tam kare bekleniyordu.");
        if ((long)n * 8 > p.Length - 7)
            throw new AgentProtocolException("Kare dikdörtgen sayısı geçersiz.");

        var rects = new PixelRect[n];
        long pixels = 0;
        int o = 7;
        for (int i = 0; i < n; i++)
        {
            int x = BinaryPrimitives.ReadUInt16BigEndian(p[o..]);
            int y = BinaryPrimitives.ReadUInt16BigEndian(p[(o + 2)..]);
            int rw = BinaryPrimitives.ReadUInt16BigEndian(p[(o + 4)..]);
            int rh = BinaryPrimitives.ReadUInt16BigEndian(p[(o + 6)..]);
            o += 8;
            if (rw == 0 || rh == 0 || x + rw > w || y + rh > h)
                throw new AgentProtocolException("Dikdörtgen ekran dışında.");
            rects[i] = new PixelRect(x, y, rw, rh);
            pixels += (long)rw * rh * 4;
        }
        if (full && (n != 1 || rects[0] != new PixelRect(0, 0, w, h)))
            throw new AgentProtocolException("Tam kare tüm ekranı kapsamalı.");

        CursorState? cursor = null;
        if ((flags & 2) != 0)
        {
            if (p.Length - o < 4)
                throw new AgentProtocolException("İmleç başlığı kısa.");
            uint clen = BinaryPrimitives.ReadUInt32BigEndian(p[o..]);
            o += 4;
            if (clen > (uint)(p.Length - o))
                throw new AgentProtocolException("İmleç uzunluğu geçersiz.");
            try { cursor = Messages.DecodeCursor(p.Slice(o, (int)clen)); }
            catch (ProtocolException) { throw new AgentProtocolException("İmleç geçersiz."); }
            o += (int)clen;
        }
        if (p.Length - o != pixels)
            throw new AgentProtocolException("Kare piksel uzunluğu geçersiz.");

        if (full && (w != _w || h != _h || _buf.Length != w * h * 4))
        {
            _buf = new byte[w * h * 4];
            _w = w;
            _h = h;
        }
        int stride = w * 4;
        foreach (var r in rects)
        {
            int row = r.Width * 4;
            for (int y = 0; y < r.Height; y++)
            {
                p.Slice(o, row).CopyTo(_buf.AsSpan((r.Y + y) * stride + r.X * 4, row));
                o += row;
            }
        }
        return new CapturedFrame
        {
            Width = w,
            Height = h,
            Stride = stride,
            Bgra = _buf,
            DirtyRects = full ? [] : rects,
            FullFrame = full,
            Cursor = cursor,
        };
    }
}
