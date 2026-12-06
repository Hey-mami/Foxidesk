using System.Diagnostics;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Screen;

/// <summary>
/// S7 (P6): viewer'da çözme ile çizim arasındaki "yalnızca en son kare" posta kutusu.
/// <list type="bullet">
/// <item>Çözme iş parçacığı her çözülen karenin değişen bölgelerini bu nesnenin tamponuna kopyalar (<see cref="Publish"/>)
///   ve bölgeleri karo haritasında biriktirir.</item>
/// <item>UI iş parçacığı çizim sırası gelince birikmiş bölgeyi tek seferde alır (<see cref="Drain"/>). UI yavaşsa ara
///   kareler hiç çizilmez ama değişiklik kaybolmaz: atlanan karenin bölgesi en yeni kareden çizilir.</item>
/// <item>Çözücüye tüm kareler girer (burada yalnızca çizim atlanır): H.264 referans zinciri etkilenmez.</item>
/// </list>
/// Bellek: tek bir tampon, yalnızca boyut değişince yeniden ayrılır (kare başına ayırma yok).
/// Güvenlik: tampon bu nesneye aittir (paylaşılan havuzdan gelmez, başka veriyle karışmaz). Boyut değişince sıfırlanmış
/// yeni tampon ayrılır ve tamamı kirli sayılır: önceki akışın pikselleri yeni görüntüye sızmaz. Bölgeler tampon
/// sınırlarına kırpılır. İş parçacığı güvenlidir (tek yayıncı + tek çizici için tasarlandı).
/// </summary>
public sealed class LatestFrameBuffer
{
    /// <summary>
    /// <see cref="Drain"/> geri çağrısı (kilit altında, UI iş parçacığında): <paramref name="bgra"/> yalnızca çağrı
    /// süresince geçerlidir, saklanmamalıdır. <paramref name="resized"/>: boyut değişti (tamamı kirli).
    /// </summary>
    public delegate void ApplyFrame(byte[] bgra, int width, int height, int stride, IReadOnlyList<PixelRect> rects, bool resized);

    /// <summary>Kabul edilen en büyük kenar (VIDEO_CONFIG sınırıyla aynı mertebede).</summary>
    public const int MaxSide = 16384;

    private readonly Lock _lock = new();
    private readonly DirtyTileMap _dirty;
    private byte[] _pixels = [];
    private int _w, _h;
    private bool _resized, _scheduled;
    private int _unshown;
    private long _publishedAt;

    public LatestFrameBuffer(int tileSize = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tileSize, 1);
        _dirty = new DirtyTileMap(tileSize);
    }

    /// <summary>Şu anki tampon boyutu (test/tanılama).</summary>
    public (int Width, int Height) Size { get { lock (_lock) return (_w, _h); } }

    /// <summary>
    /// Çözme iş parçacığı: <paramref name="rects"/> bölgelerini <paramref name="bgra"/>'dan (satır aralığı
    /// <paramref name="stride"/>) kopyalar. Kaynak tampon çağrı bitince yeniden kullanılabilir.
    /// </summary>
    /// <param name="replaced">Önceki yayımlanan kare henüz çizilmemişti (bu kare onun yerini aldı: "düşen kare").</param>
    /// <returns>true: bekleyen çizim yok, çağıran bir çizim planlamalı (sonra <see cref="Drain"/>).</returns>
    public bool Publish(int width, int height, int stride, ReadOnlySpan<byte> bgra, IReadOnlyList<PixelRect> rects, out bool replaced)
    {
        ArgumentNullException.ThrowIfNull(rects);
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
            throw new ArgumentOutOfRangeException(nameof(width), "Geçersiz kare boyutu.");
        if (stride < width * 4 || bgra.Length < (long)stride * (height - 1) + width * 4)
            throw new ArgumentException("BGRA tamponu küçük.", nameof(bgra));
        lock (_lock)
        {
            if (width != _w || height != _h)
            {
                _pixels = new byte[checked(width * height * 4)]; // sıfır = siyah; eski akışın verisi taşınmaz
                _w = width;
                _h = height;
                _dirty.EnsureSize(width, height);
                _dirty.AddAll();
                _resized = true;
            }
            int dstStride = width * 4;
            foreach (var r in rects)
            {
                int x0 = Math.Max(r.X, 0), y0 = Math.Max(r.Y, 0);
                int x1 = Math.Min(r.Right, width), y1 = Math.Min(r.Bottom, height);
                if (x1 <= x0 || y1 <= y0)
                    continue;
                int rowBytes = (x1 - x0) * 4;
                for (int y = y0; y < y1; y++)
                    bgra.Slice(y * stride + x0 * 4, rowBytes).CopyTo(_pixels.AsSpan(y * dstStride + x0 * 4, rowBytes));
                _dirty.Add(new PixelRect(x0, y0, x1 - x0, y1 - y0));
            }
            replaced = _unshown > 0;
            _unshown++;
            _publishedAt = Stopwatch.GetTimestamp();
            if (_scheduled)
                return false;
            _scheduled = true;
            return true;
        }
    }

    /// <summary>
    /// UI iş parçacığı: biriken bölgeyi <paramref name="apply"/> ile uygular (kilit altında; yayıncı bu sürede bekler,
    /// bu yüzden geri çağrı yalnızca kopyalama yapmalı). Yayımlanmış kare yoksa false.
    /// </summary>
    /// <param name="sincePublish">Son yayından bu yana geçen süre (çözme bitişinden çizime gecikme).</param>
    /// <param name="frames">Bu çizimde birleştirilen kare sayısı (1'den fazlası = atlanan kareler).</param>
    public bool Drain(ApplyFrame apply, out TimeSpan sincePublish, out int frames)
    {
        ArgumentNullException.ThrowIfNull(apply);
        lock (_lock)
        {
            _scheduled = false;
            frames = _unshown;
            _unshown = 0;
            sincePublish = TimeSpan.Zero;
            if (frames == 0)
                return false;
            bool resized = _resized;
            _resized = false;
            var rects = _dirty.Take();
            try
            {
                apply(_pixels, _w, _h, _w * 4, rects, resized);
            }
            catch
            {
                // Uygulanamadı: bir sonraki çizim tamamını yeniden çizsin (bölge kaybolmasın).
                _dirty.AddAll();
                _resized |= resized;
                _unshown += frames;
                throw;
            }
            sincePublish = Stopwatch.GetElapsedTime(_publishedAt);
            return true;
        }
    }

    /// <summary>Planlanan çizim gerçekleşemedi (dağıtıcı kapanıyor): sonraki yayın yeniden planlasın.</summary>
    public void CancelSchedule()
    {
        lock (_lock) _scheduled = false;
    }
}
