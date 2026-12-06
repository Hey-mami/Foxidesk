using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>Bir video karesinin yüzeye uygulanacak kısmı.</summary>
/// <param name="Frame">Çözülen tam kare (BGRA); null = çizilecek bir şey yok.</param>
/// <param name="Rects">Kareden yüzeye kopyalanacak dikdörtgenler (değişen, net olmayan karolar).</param>
/// <param name="NeedKeyframe">Çözücü hata verdi: KEYFRAME_REQ gönderilmeli.</param>
internal readonly record struct VideoResult(DecodedVideo? Frame, IReadOnlyList<PixelRect> Rects, bool NeedKeyframe);

/// <summary>
/// Viewer'ın video hattı (Faz 7): VIDEO_CONFIG'te çözücüyü (yeniden) oluşturur, VIDEO_FRAME'leri çözme iş parçacığında
/// (S7 P6: <see cref="VideoPipeline"/>) çözer ve hibrit netlik için kompozisyonu hesaplar:
/// <list type="bullet">
/// <item>Host durgun ekranda video üzerine yüksek kaliteli JPEG karolar gönderir (<see cref="MarkSharp"/>): bu karolar
///   "net" işaretlenir.</item>
/// <item>Sonraki video karelerinde net karolar, video o bölgede gerçekten değişmedikçe (piksel farkı &gt;
///   <see cref="SignificantDiff"/>) korunur — kodlayıcının küçük kalite dalgalanmaları yazıyı yeniden bulanıklaştırmaz.
///   Gerçek değişimde karo videodan çizilir ve net işareti kalkar; host bir süre sonra yeniden netleştirir.</item>
/// <item>Net olmayan karolar yalnızca değiştiyse kopyalanır (UI iş parçacığı işi azalır).</item>
/// </list>
/// Çözücü hatasında bir anahtar kare istenir ve gelene kadar P kareler atlanır (bozuk görüntü çizilmez).
/// Ağdan gelen veri düşmandır: boyutlar VIDEO_CONFIG ile sınırlıdır, çözücü istisnası oturumu düşürmez.
/// </summary>
internal sealed class VideoPresenter(IVideoDecoderFactory? factory, int tileSize = 64) : IDisposable
{
    /// <summary>Net bir karoyu geçersiz kılan en küçük piksel farkı (B+G+R mutlak farkı toplamı).</summary>
    public const int SignificantDiff = 48;
    private static readonly TimeSpan KeyframeRetry = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private IVideoDecoder? _decoder;
    private VideoStreamConfig? _config;
    private byte[]? _prev;
    private bool[] _sharp = [];
    private int _tilesX, _tilesY;
    private bool _awaitKey;
    private long _lastKeyRequest = long.MinValue / 2;
    private bool _disposed;

    public VideoStreamConfig? Config { get { lock (_lock) return _config; } }
    public bool DecoderAvailable { get { lock (_lock) return _decoder != null; } }
    public bool DecoderIsHardware { get { lock (_lock) return _decoder?.IsHardware == true; } }
    public int DecodeErrors { get; private set; }
    /// <summary>Şu an net (JPEG ile yenilenmiş) karo sayısı — test/tanılama.</summary>
    public int SharpTiles { get { lock (_lock) return _sharp.Count(b => b); } }
    /// <summary>Test için saat (ms).</summary>
    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;

    /// <summary>VIDEO_CONFIG: çözücüyü yeniden oluşturur. Çözücü oluşturulamazsa false (görüntü yalnızca karolarla gelir).</summary>
    public bool OnConfig(VideoStreamConfig config)
    {
        lock (_lock)
        {
            if (_disposed) return false;
            _decoder?.Dispose();
            _decoder = null;
            _config = config;
            _prev = null;
            _tilesX = (config.Width + tileSize - 1) / tileSize;
            _tilesY = (config.Height + tileSize - 1) / tileSize;
            _sharp = new bool[_tilesX * _tilesY];
            _awaitKey = false;
            if (factory == null) return false;
            try
            {
                _decoder = factory.Create(config.Codec, config.Width, config.Height);
                return true;
            }
            catch (VideoCodecException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// VIDEO_FRAME (çözme iş parçacığı): çözer ve kopyalanacak bölgeleri hesaplar. Dönen <see cref="VideoResult.Frame"/>
    /// tamponu çözücüye aittir ve yalnızca bir sonraki <see cref="Decode"/> çağrısına kadar geçerlidir.
    /// </summary>
    public VideoResult Decode(VideoFrameUpdate frame)
    {
        lock (_lock)
        {
            if (_disposed || _decoder == null || _config is not { } cfg)
                return new VideoResult(null, [], false);
            if (_awaitKey && !frame.Keyframe)
            {
                // Referans kare yok: anahtar kare beklenir (istek kaybolduysa/host yoğunsa saniyede bir yinelenir).
                return new VideoResult(null, [], ShouldRequestKey());
            }
            DecodedVideo? d;
            try
            {
                d = _decoder.Decode(frame.Data, frame.Keyframe);
            }
            catch (VideoCodecException)
            {
                DecodeErrors++;
                _awaitKey = true;
                return new VideoResult(null, [], ShouldRequestKey());
            }
            _awaitKey = false;
            if (d == null)
                return new VideoResult(null, [], false);
            if (d.Width != cfg.Width || d.Height != cfg.Height || d.Stride < d.Width * 4
                || d.Bgra.Length < (long)d.Stride * (d.Height - 1) + d.Width * 4)
                return new VideoResult(null, [], false); // çözücü sözleşmeyi bozdu: çizme
            var rects = ChangedRects(d);
            return new VideoResult(d, rects, false);
        }
    }

    private bool ShouldRequestKey()
    {
        long now = Clock();
        if (now - _lastKeyRequest < (long)KeyframeRetry.TotalMilliseconds)
            return false;
        _lastKeyRequest = now;
        return true;
    }

    /// <summary>TILES (UI'ya uygulandıktan sonra): tamamen kapsanan karolar net sayılır.</summary>
    public void MarkSharp(TileUpdate update)
    {
        lock (_lock)
        {
            if (_config is not { } cfg || update.ScreenWidth != cfg.Width || update.ScreenHeight != cfg.Height)
                return;
            foreach (var (r, _) in update.Tiles)
            {
                for (int ty = r.Y / tileSize; ty < _tilesY && ty * tileSize < r.Bottom; ty++)
                {
                    for (int tx = r.X / tileSize; tx < _tilesX && tx * tileSize < r.Right; tx++)
                    {
                        int x0 = tx * tileSize, y0 = ty * tileSize;
                        int x1 = Math.Min(x0 + tileSize, cfg.Width), y1 = Math.Min(y0 + tileSize, cfg.Height);
                        if (r.X <= x0 && r.Y <= y0 && r.Right >= x1 && r.Bottom >= y1)
                            _sharp[ty * _tilesX + tx] = true;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Değişen karoları bulur ve önceki kare kopyasını (<see cref="_prev"/>) günceller. S7 (P6): çözücü çıktı tamponunu
    /// yeniden kullanır (yalnızca bir sonraki Decode'a kadar geçerli), bu yüzden önceki kare kendi tamponumuzda tutulur;
    /// her karede yalnızca değişen karolar kopyalanır (kare başına 8 MB ayırma yok). Tampon bu nesneye aittir, boyut
    /// değişince (VIDEO_CONFIG) sıfırdan ayrılır.
    /// </summary>
    private List<PixelRect> ChangedRects(DecodedVideo d)
    {
        var rects = new List<PixelRect>();
        int frameBytes = d.Stride * d.Height;
        if (_prev == null || _prev.Length != frameBytes)
        {
            _prev = new byte[frameBytes];
            d.Bgra.AsSpan(0, Math.Min(frameBytes, d.Bgra.Length)).CopyTo(_prev);
            Array.Clear(_sharp);
            for (int ty = 0; ty < _tilesY; ty++)
                for (int tx = 0; tx < _tilesX; tx++)
                    rects.Add(TileRect(d, tx, ty));
            return rects;
        }
        var prev = _prev;
        for (int ty = 0; ty < _tilesY; ty++)
        {
            for (int tx = 0; tx < _tilesX; tx++)
            {
                var r = TileRect(d, tx, ty);
                if (!Differs(prev, d, r, 0))
                    continue; // aynı: ne çizilir ne kopyalanır
                ref bool sharp = ref _sharp[ty * _tilesX + tx];
                if (sharp)
                {
                    if (Differs(prev, d, r, SignificantDiff))
                    {
                        sharp = false;
                        rects.Add(r);
                    }
                    // eşik altı: net karo korunur (önceki kare yine de güncellenir: kıyas hep son video karesiyle)
                }
                else
                {
                    rects.Add(r);
                }
                CopyTile(d, prev, r);
            }
        }
        return rects;
    }

    private PixelRect TileRect(DecodedVideo d, int tx, int ty)
    {
        int x = tx * tileSize, y = ty * tileSize;
        return new PixelRect(x, y, Math.Min(tileSize, d.Width - x), Math.Min(tileSize, d.Height - y));
    }

    private static void CopyTile(DecodedVideo d, byte[] prev, PixelRect r)
    {
        int stride = d.Stride, rowBytes = r.Width * 4;
        for (int y = r.Y; y < r.Bottom; y++)
            d.Bgra.AsSpan(y * stride + r.X * 4, rowBytes).CopyTo(prev.AsSpan(y * stride + r.X * 4, rowBytes));
    }

    /// <summary>Herhangi bir pikselde B+G+R mutlak farkı <paramref name="threshold"/>'u aşıyor mu?</summary>
    private static bool Differs(byte[] prev, DecodedVideo d, PixelRect r, int threshold)
    {
        int stride = d.Stride, rowBytes = r.Width * 4;
        for (int y = r.Y; y < r.Bottom; y++)
        {
            var a = prev.AsSpan(y * stride + r.X * 4, rowBytes);
            var b = d.Bgra.AsSpan(y * stride + r.X * 4, rowBytes);
            if (threshold == 0)
            {
                if (!a.SequenceEqual(b)) return true;
                continue;
            }
            if (a.SequenceEqual(b)) continue;
            for (int i = 0; i < rowBytes; i += 4)
            {
                int diff = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
                if (diff > threshold) return true;
            }
        }
        return false;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _decoder?.Dispose();
            _decoder = null;
        }
    }
}
