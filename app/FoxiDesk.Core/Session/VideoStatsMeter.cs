using FoxiDesk.Core.Net;

namespace FoxiDesk.Core.Session;

/// <summary>
/// S7 (P1): host'un saniyelik görüntü ölçümleri → VIDEO_STATS. Yalnızca sayılar tutulur (ekran içeriği yok).
/// Yalnızca yakalama iş parçacığından kullanılır (kilit yok).
/// </summary>
internal sealed class VideoStatsMeter(Func<long>? clockMs = null)
{
    private readonly Func<long> _clock = clockMs ?? (() => Environment.TickCount64);
    private long _windowStart = -1;
    private int _frames, _keys, _skipped, _inFlightMax, _encodes;
    private long _bytes, _encodeUsSum, _encodeUsMax;
    private long _lastSkipAt = long.MinValue / 2;

    /// <summary>Bir kare kodlandı (renk dönüşümü + kodlayıcı; çıktı vermese de).</summary>
    public void OnEncoded(long microseconds)
    {
        Start();
        _encodes++;
        _encodeUsSum += Math.Max(0, microseconds);
        _encodeUsMax = Math.Max(_encodeUsMax, microseconds);
    }

    /// <summary>Bir görüntü karesi (VIDEO_FRAME veya TILES) gönderildi.</summary>
    public void OnSent(int bytes, bool keyframe, int inFlight)
    {
        Start();
        _frames++;
        _bytes += Math.Max(0, bytes);
        if (keyframe)
            _keys++;
        _inFlightMax = Math.Max(_inFlightMax, inFlight);
    }

    /// <summary>
    /// Gönderilecek değişiklik var ama pencere dolu (geri basınç). En fazla bir kare aralığında bir sayılır: "kaçan kare
    /// fırsatı" (aynı bekleme için tekrar tekrar sayılmaz).
    /// </summary>
    public void OnBlocked(int frameIntervalMs)
    {
        Start();
        long now = _clock();
        if (now - _lastSkipAt < Math.Max(1, frameIntervalMs))
            return;
        _lastSkipAt = now;
        _skipped++;
    }

    /// <summary>Pencere ≥ 1 sn dolduysa ölçümü döner ve sıfırlar; aksi hâlde null.</summary>
    public VideoStats? Take(bool hardware, bool video, int targetBitrate, int window, int rttMs)
    {
        long now = _clock();
        if (_windowStart < 0)
        {
            _windowStart = now;
            return null;
        }
        long span = now - _windowStart;
        if (span < 1000)
            return null;
        var stats = new VideoStats(
            hardware, video,
            Fps: (int)Math.Round(_frames * 1000.0 / span),
            EncodeAvgUs: _encodes == 0 ? 0 : (int)Math.Min(int.MaxValue, _encodeUsSum / _encodes),
            EncodeMaxUs: (int)Math.Min(int.MaxValue, _encodeUsMax),
            SentBitrateBps: (int)Math.Min(int.MaxValue, _bytes * 8000 / span),
            TargetBitrateBps: targetBitrate,
            Skipped: _skipped,
            Keyframes: _keys,
            Window: window,
            InFlightMax: _inFlightMax,
            RttMs: rttMs,
            AvgFrameBytes: _frames == 0 ? 0 : (int)Math.Min(int.MaxValue, _bytes / _frames));
        _windowStart = now;
        _frames = _keys = _skipped = _inFlightMax = _encodes = 0;
        _bytes = _encodeUsSum = _encodeUsMax = 0;
        return stats;
    }

    private void Start()
    {
        if (_windowStart < 0)
            _windowStart = _clock();
    }
}
