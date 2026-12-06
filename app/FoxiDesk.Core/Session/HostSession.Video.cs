using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Screen;

namespace FoxiDesk.Core.Session;

/// <summary>
/// Faz 7 (S4-1): H.264 video akışı, hibrit netlik ve uyarlanabilir kalite (docs/protocol.md §4, YOL-HARITASI §7.1–7.2).
/// <list type="bullet">
/// <item>Kodek HELLO <c>caps.codecs</c> ile seçilir: viewer'ın tercih sırasındaki ilk, host'un da desteklediği kodek.
///   "jpeg-tiles" her zaman yedektir; kodlayıcı oluşturulamaz/bozulursa oturum JPEG karolara düşer (tam ekran).</item>
/// <item>Geri basınç TILES ile aynıdır (ACK 0x13, en fazla 2 kare uçuşta). Beklerken ara kareler kodlanmaz: ACK gelince
///   en yeni ekran kodlanır (P-kare zinciri bozulmaz). Uzun takılmadan (≥ <see cref="Timings.KeyframeAfterStall"/>)
///   sonra ilk kare anahtar karedir.</item>
/// <item>KEYFRAME_REQ: bir sonraki kare anahtar kare (en fazla <see cref="Timings.KeyframeMinInterval"/>'da bir).</item>
/// <item>Hibrit: video ile gönderilen karolar "bulanık" işaretlenir; ekran <see cref="Timings.HybridRefreshDelay"/>
///   boyunca değişmezse bu karolar yüksek kaliteli JPEG (TILES) olarak videonun üstüne gönderilir (yazı netliği).</item>
/// </list>
/// Kodlayıcı yalnızca yakalama iş parçacığında kullanılır.
/// </summary>
internal sealed partial class HostSession
{
    private const int MaxConsecutiveEmptyEncodes = 30;

    private readonly AdaptiveQuality _adaptive;
    private readonly IReadOnlyList<string> _hostCodecs;
    private string _codec = ProtocolLimits.CodecJpegTiles;
    private int _keyframeRequested;

    // Yalnızca yakalama iş parçacığı:
    private IVideoEncoder? _encoder;
    private bool _videoDisabled;
    private bool _forceKeyframe;
    private bool _repeatFrame;
    private int _emptyEncodes;
    private long _lastEncodeAt = long.MinValue / 2;
    private long _lastKeyframeServed = long.MinValue / 2;
    private long _lastChangeAt;
    private long _blockedSince = -1;
    private DirtyTileMap? _blurry;
    private int _videoFrames, _keyframes, _hybridRefreshes, _videoConfigs;
    // S7 (P1): VIDEO_STATS — viewer HELLO'da caps.stats dediyse saniyede bir (yalnızca sayılar).
    private bool _viewerStats;
    private readonly VideoStatsMeter _meter = new();

    // Test/tanılama.
    internal string NegotiatedCodec => _codec;
    internal bool VideoFellBack => Volatile.Read(ref _videoDisabled);
    internal int VideoFramesSent => Volatile.Read(ref _videoFrames);
    internal int KeyframesSent => Volatile.Read(ref _keyframes);
    internal int HybridRefreshesSent => Volatile.Read(ref _hybridRefreshes);
    internal int VideoConfigsSent => Volatile.Read(ref _videoConfigs);
    internal AdaptiveQuality Adaptive => _adaptive;

    private bool VideoActive => _codec == ProtocolLimits.CodecH264 && !_videoDisabled;

    private static List<string> HostCodecs(IHostPlatform platform)
    {
        IReadOnlyList<string>? codecs = null;
        try { codecs = platform.Video?.Codecs; }
        catch (Exception ex) { CoreLog.Warn("video codec probe failed", ex); }
        return VideoMessages.AdvertisedCodecs(codecs);
    }

    private void CaptureLoopWithVideo(CancellationToken ct)
    {
        try
        {
            CaptureLoop(ct);
        }
        finally
        {
            DisposeEncoder();
        }
    }

    private void DisposeEncoder()
    {
        var e = _encoder;
        _encoder = null;
        if (e is null)
            return;
        try { e.Dispose(); }
        catch (Exception ex) { CoreLog.Warn("video encoder dispose failed", ex); }
    }

    /// <summary>Bekleyen iş varsa yakalama kısa beklesin (ACK/fps zamanı gelince hemen gönderilsin).</summary>
    private TimeSpan NextCaptureTimeout(DirtyTileMap dirty)
    {
        bool pending = !dirty.IsEmpty || (VideoActive && (_repeatFrame || _forceKeyframe
                       || Volatile.Read(ref _keyframeRequested) == 1 || _blurry is { IsEmpty: false }));
        var shortWait = TimeSpan.FromMilliseconds(10);
        return pending && _t.CaptureTimeout > shortWait ? shortWait : _t.CaptureTimeout;
    }

    /// <summary>Monitör değişti: aynı boyutta olsa da yeni görüntü anahtar kareyle başlasın.</summary>
    private void OnVideoSourceChanged()
    {
        _forceKeyframe = true;
        _blurry?.Clear();
    }

    private void PumpVideo(TileDiffer differ, DirtyTileMap dirty, CancellationToken ct)
    {
        if (differ.Buffer is not { } buffer)
            return;
        _adaptive.Tick();
        long now = Environment.TickCount64;
        int w = differ.Width, h = differ.Height;

        _blurry ??= new DirtyTileMap(differ.TileSize);
        if (_encoder is null || _encoder.Width != w || _encoder.Height != h)
        {
            if (!StartEncoder(w, h, ct))
            {
                FallBackToJpeg(dirty, w, h);
                return;
            }
        }
        var encoder = _encoder!;
        _blurry.EnsureSize(w, h);

        bool keyRequested = Volatile.Read(ref _keyframeRequested) == 1
                            && now - _lastKeyframeServed >= (long)_t.KeyframeMinInterval.TotalMilliseconds;
        bool want = !dirty.IsEmpty || _repeatFrame || _forceKeyframe || keyRequested;
        if (!want)
        {
            // Hibrit netlik: ekran durgun → video ile gönderilmiş bölgeleri yüksek kaliteli JPEG ile yenile.
            if (!_blurry.IsEmpty && now - _lastChangeAt >= (long)_t.HybridRefreshDelay.TotalMilliseconds && CanSendFrame())
            {
                int before = FramesSent;
                SendTiles(differ, _blurry, _t.HybridJpegQuality, _t.HybridMaxBytes, ct);
                if (FramesSent != before)
                    Interlocked.Increment(ref _hybridRefreshes);
            }
            return;
        }

        if (!CanSendFrame())
        {
            if (_blockedSince < 0)
                _blockedSince = now;
            _meter.OnBlocked(1000 / Math.Max(1, _adaptive.Fps));
            return; // ara kareler atlanır: ACK gelince en yeni ekran kodlanır
        }
        if (now - _lastEncodeAt < 1000 / Math.Max(1, _adaptive.Fps))
            return; // fps sınırı (değişiklikler birikir)

        bool force = _forceKeyframe || keyRequested
                     || (_blockedSince >= 0 && now - _blockedSince >= (long)_t.KeyframeAfterStall.TotalMilliseconds);
        _blockedSince = -1;

        var rects = dirty.Take();
        foreach (var r in rects)
            _blurry.Add(r);

        int bitrate = _adaptive.BitrateBps;
        if (bitrate != encoder.BitrateBps)
        {
            try { encoder.SetBitrate(bitrate); }
            catch (Exception ex) when (ex is not OperationCanceledException) { CoreLog.Warn("video bitrate change failed", ex); }
        }

        EncodedVideo? encoded;
        long encodeStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            encoded = encoder.Encode(buffer, differ.Stride, force);
            _meter.OnEncoded((long)System.Diagnostics.Stopwatch.GetElapsedTime(encodeStart).TotalMicroseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CoreLog.Warn("video encode failed; falling back to jpeg-tiles", ex);
            FallBackToJpeg(dirty, w, h);
            return;
        }
        _lastEncodeAt = now;
        if (force)
        {
            _forceKeyframe = false;
            _lastKeyframeServed = now;
            Interlocked.Exchange(ref _keyframeRequested, 0);
        }
        if (rects.Count > 0 || force)
            _lastChangeAt = now;

        if (encoded is null)
        {
            // Kodlayıcı bu girdi için henüz çıktı vermedi (asenkron/donanım): aynı ekranı tekrar ver.
            _repeatFrame = true;
            if (force)
                _forceKeyframe = true;
            if (++_emptyEncodes > MaxConsecutiveEmptyEncodes)
            {
                CoreLog.Warn("video encoder produces no output; falling back to jpeg-tiles");
                FallBackToJpeg(dirty, w, h);
            }
            return;
        }
        _emptyEncodes = 0;
        _repeatFrame = false;
        if (encoded.AnnexB.Length is 0 or > ProtocolLimits.MaxVideoFrameBytes)
        {
            CoreLog.Warn("encoded video frame has invalid size; falling back to jpeg-tiles");
            FallBackToJpeg(dirty, w, h);
            return;
        }

        uint frameNo;
        int inFlightNow;
        lock (_ackLock)
        {
            frameNo = ++_lastSent;
            inFlightNow = (int)(_lastSent - _lastAcked);
            if (inFlightNow > _maxInFlight)
                _maxInFlight = inFlightNow;
        }
        var payload = VideoMessages.EncodeFrame(frameNo, encoded.Keyframe, encoded.AnnexB);
        _adaptive.OnSent(frameNo, payload.Length);
        _meter.OnSent(payload.Length, encoded.Keyframe, inFlightNow);
        SendSync(MessageType.VideoFrame, payload, ct);
        Interlocked.Increment(ref _framesSent);
        Interlocked.Increment(ref _videoFrames);
        if (encoded.Keyframe)
            Interlocked.Increment(ref _keyframes);
    }

    private bool StartEncoder(int w, int h, CancellationToken ct)
    {
        DisposeEncoder();
        var factory = _platform.Video;
        if (factory is null)
            return false;
        IVideoEncoder encoder;
        try
        {
            encoder = factory.Create(ProtocolLimits.CodecH264,
                new VideoEncoderSettings(w, h, _adaptive.BitrateBps, _adaptive.Fps));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CoreLog.Warn("video encoder unavailable; falling back to jpeg-tiles", ex);
            return false;
        }
        if (encoder.Width != w || encoder.Height != h)
        {
            encoder.Dispose();
            CoreLog.Warn("video encoder size mismatch; falling back to jpeg-tiles");
            return false;
        }
        _encoder = encoder;
        var config = new VideoStreamConfig(ProtocolLimits.CodecH264, w, h, encoder.Profile, encoder.BitrateBps, encoder.IsHardware);
        SendSync(MessageType.VideoConfig, VideoMessages.EncodeConfig(config), ct);
        Interlocked.Increment(ref _videoConfigs);
        _forceKeyframe = true;
        _repeatFrame = true; // ekran değişmese de ilk (anahtar) kare gönderilsin
        if (_blurry is { } blurry)
        {
            blurry.EnsureSize(w, h);
            blurry.AddAll();
        } // yeni akışta her yer videodan gelir: durgunlukta hepsi netleştirilir
        _blockedSince = -1;
        return true;
    }

    /// <summary>S7 (P1): ölçüm penceresi dolduysa VIDEO_STATS gönderir (yalnızca viewer <c>caps.stats</c> dediyse).</summary>
    private void MaybeSendStats(CancellationToken ct)
    {
        if (!_viewerStats)
            return;
        long? baseDelay = _adaptive.BaseDelayMs;
        var stats = _meter.Take(VideoActive && _encoder?.IsHardware == true, VideoActive, _adaptive.BitrateBps,
            CurrentWindow(), baseDelay is long b ? (int)Math.Min(b, int.MaxValue) : -1);
        if (stats is not null)
            SendSync(MessageType.VideoStats, VideoMessages.EncodeStats(stats), ct);
    }

    /// <summary>Uçuştaki kare penceresi (en fazla bu kadar onaysız kare).</summary>
    private int CurrentWindow() => _t.MaxUnackedFrames;

    private void NoteTilesSent(int bytes, int inFlight) => _meter.OnSent(bytes, keyframe: false, inFlight);

    private void FallBackToJpeg(DirtyTileMap dirty, int w, int h)
    {
        DisposeEncoder();
        Volatile.Write(ref _videoDisabled, true);
        _blurry = null;
        // JPEG yolu bir sonraki karede tüm ekranı gönderir (viewer'daki video görüntüsünün üstüne).
        dirty.EnsureSize(w, h);
        dirty.AddAll();
    }
}
