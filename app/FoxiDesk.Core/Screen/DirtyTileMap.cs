using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Screen;

/// <summary>
/// Geri basınç sırasında biriken kirli bölge (YOL-HARITASI §2.7). Karo çözünürlüğünde bir bit haritasıdır:
/// birleşim = mantıksal VEYA, bellek ekran boyutuyla sınırlıdır. Tek iş parçacığından kullanılmalıdır.
/// </summary>
internal sealed class DirtyTileMap(int tileSize = 64)
{
    private readonly int _tile = tileSize;
    private bool[] _bits = [];
    private int _w, _h, _tilesX, _tilesY, _count;

    public int Width => _w;
    public int Height => _h;
    public bool IsEmpty => _count == 0;

    /// <summary>Boyut değişirse haritayı temizler.</summary>
    public void EnsureSize(int width, int height)
    {
        if (width == _w && height == _h)
            return;
        _w = width;
        _h = height;
        _tilesX = (width + _tile - 1) / _tile;
        _tilesY = (height + _tile - 1) / _tile;
        _bits = new bool[_tilesX * _tilesY];
        _count = 0;
    }

    public void Clear()
    {
        Array.Clear(_bits);
        _count = 0;
    }

    public void AddAll()
    {
        Array.Fill(_bits, true);
        _count = _bits.Length;
    }

    public void Add(PixelRect r)
    {
        int x0 = Math.Max(r.X, 0), y0 = Math.Max(r.Y, 0);
        int x1 = Math.Min(r.Right, _w), y1 = Math.Min(r.Bottom, _h);
        if (x1 <= x0 || y1 <= y0)
            return;
        for (int ty = y0 / _tile; ty <= (y1 - 1) / _tile; ty++)
        {
            for (int tx = x0 / _tile; tx <= (x1 - 1) / _tile; tx++)
            {
                ref bool b = ref _bits[ty * _tilesX + tx];
                if (!b)
                {
                    b = true;
                    _count++;
                }
            }
        }
    }

    /// <summary>Biriken bölgeyi yatay birleştirilmiş dikdörtgenler olarak döner ve haritayı temizler.</summary>
    public List<PixelRect> Take()
    {
        var result = new List<PixelRect>();
        if (_count == 0)
            return result;
        for (int ty = 0; ty < _tilesY; ty++)
        {
            int py = ty * _tile, ph = Math.Min(_tile, _h - py);
            int start = -1;
            for (int tx = 0; tx <= _tilesX; tx++)
            {
                bool set = tx < _tilesX && _bits[ty * _tilesX + tx];
                if (set && start < 0)
                {
                    start = tx;
                }
                else if (!set && start >= 0)
                {
                    int px = start * _tile;
                    result.Add(new PixelRect(px, py, Math.Min(tx * _tile, _w) - px, ph));
                    start = -1;
                }
            }
        }
        Clear();
        return result;
    }
}
