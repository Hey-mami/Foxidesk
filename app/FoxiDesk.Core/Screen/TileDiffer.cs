using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Screen;

/// <summary>
/// Değişen karoları bulur (YOL-HARITASI §2.6). Önceki karenin sıkıştırılmış (stride = genişlik*4) bir
/// kopyasını tutar; yalnızca yakalayıcının bildirdiği kirli dikdörtgenlere değen karolar satır satır
/// <see cref="MemoryExtensions.SequenceEqual{T}(Span{T}, ReadOnlySpan{T})"/> ile karşılaştırılır.
/// Tek iş parçacığından kullanılmalıdır.
/// </summary>
public sealed class TileDiffer
{
    private readonly int _tile;
    private byte[]? _prev;
    private int _width, _height;
    private bool[] _marks = [];

    public TileDiffer(int tileSize = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tileSize, 8);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(tileSize, 1024);
        _tile = tileSize;
    }

    public int TileSize => _tile;

    /// <summary>Son karenin kopyası (BGRA, stride = <see cref="Width"/>*4). Henüz kare yoksa null.</summary>
    internal byte[]? Buffer => _prev;
    internal int Width => _width;
    internal int Height => _height;
    internal int Stride => _width * 4;

    /// <summary>Önceki kareyi unutur; bir sonraki çağrı tüm ekranı döndürür.</summary>
    internal void Reset() => _prev = null;

    /// <summary>
    /// Önceki kare yoksa, boyut değiştiyse veya <see cref="CapturedFrame.FullFrame"/> ise tüm ekranı döner.
    /// Dönen dikdörtgenler karo hizalıdır (ekran kenarlarında kırpılır) ve aynı karo satırında yatayda
    /// bitişik değişen karolar tek dikdörtgende birleştirilir.
    /// </summary>
    public IReadOnlyList<PixelRect> FindChanged(CapturedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        int w = frame.Width, h = frame.Height, stride = frame.Stride;
        if (w <= 0 || h <= 0 || stride < w * 4L || (long)stride * (h - 1) + w * 4L > frame.Bgra.Length)
            throw new ArgumentException("Kare boyutları tamponla uyuşmuyor.", nameof(frame));

        int rowBytes = w * 4;
        if (_prev is null || w != _width || h != _height || frame.FullFrame)
        {
            if (_prev is null || _prev.Length != rowBytes * h)
                _prev = new byte[rowBytes * h];
            _width = w;
            _height = h;
            for (int y = 0; y < h; y++)
                frame.Bgra.AsSpan(y * stride, rowBytes).CopyTo(_prev.AsSpan(y * rowBytes));
            return [new PixelRect(0, 0, w, h)];
        }

        int tilesX = (w + _tile - 1) / _tile, tilesY = (h + _tile - 1) / _tile;
        if (_marks.Length < tilesX * tilesY)
            _marks = new bool[tilesX * tilesY];
        var marks = _marks.AsSpan(0, tilesX * tilesY);
        marks.Clear();

        bool any = false;
        foreach (var d in frame.DirtyRects)
        {
            int x0 = Math.Max(d.X, 0), y0 = Math.Max(d.Y, 0);
            int x1 = Math.Min(d.Right, w), y1 = Math.Min(d.Bottom, h);
            if (x1 <= x0 || y1 <= y0)
                continue;
            for (int ty = y0 / _tile; ty <= (y1 - 1) / _tile; ty++)
                for (int tx = x0 / _tile; tx <= (x1 - 1) / _tile; tx++)
                    marks[ty * tilesX + tx] = true;
            any = true;
        }
        if (!any)
            return [];

        var result = new List<PixelRect>();
        for (int ty = 0; ty < tilesY; ty++)
        {
            int py = ty * _tile, ph = Math.Min(_tile, h - py);
            int runStart = -1;
            for (int tx = 0; tx <= tilesX; tx++)
            {
                bool changed = tx < tilesX && marks[ty * tilesX + tx]
                    && CompareAndCopyTile(frame.Bgra, stride, tx * _tile, py, Math.Min(_tile, w - tx * _tile), ph, rowBytes);
                if (changed && runStart < 0)
                {
                    runStart = tx;
                }
                else if (!changed && runStart >= 0)
                {
                    int px = runStart * _tile;
                    result.Add(new PixelRect(px, py, Math.Min(tx * _tile, w) - px, ph));
                    runStart = -1;
                }
            }
        }
        return result;
    }

    /// <summary>Karo farklıysa önceki tampona kopyalar ve true döner.</summary>
    private bool CompareAndCopyTile(byte[] src, int stride, int px, int py, int pw, int ph, int rowBytes)
    {
        var prev = _prev!;
        int bytes = pw * 4;
        int y = 0;
        for (; y < ph; y++)
        {
            var a = src.AsSpan((py + y) * stride + px * 4, bytes);
            var b = prev.AsSpan((py + y) * rowBytes + px * 4, bytes);
            if (!a.SequenceEqual(b))
                break;
        }
        if (y == ph)
            return false;
        for (; y < ph; y++)
            src.AsSpan((py + y) * stride + px * 4, bytes).CopyTo(prev.AsSpan((py + y) * rowBytes + px * 4));
        return true;
    }
}
