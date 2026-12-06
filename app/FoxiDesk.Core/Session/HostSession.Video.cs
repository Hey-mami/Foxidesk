using System.Diagnostics;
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
/// <item>Geri basınç TILES ile aynıdır (ACK 0x13). S7 (P5): uçuştaki kare penceresi uyarlanır —
///   clamp(⌈bit hızı × taban RTT / ortalama kare boyutu⌉, <see cref="Timings.MinUnackedFrames"/>,
///   <see cref="Timings.MaxUnackedFrames"/>) (<see cref="FlightWindow"/>). Beklerken ara kareler kodlanmaz: ACK gelince
///   (ACK yakalama döngüsünü uyandırır) en yeni ekran kodlanır (P-kare zinciri bozulmaz).</item>
/// <item>S7 (P4): anahtar kare yalnızca akış başında, monitör değişince ve KEYFRAME_REQ ile (en fazla
///   <see cref="Timings.KeyframeMinInterval"/>'da bir). Takılmadan sonra anahtar kare gönderilmez (bant patlaması yok).</item>
/// <item>S7 (P7): kare hızı tavanı donanım kodlayıcıda 60, yazılım/JPEG'de 30. Kare paylaşılan ekran kilidi altında
///   yalnızca değişen bölgeleriyle kodlayıcıya hazırlanır (<see cref="IVideoEncoder.Stage"/>); kodlama ve gönderim kilit
///   dışında yapılır (<see cref="IVideoEncoder.EncodeStaged"/>): yavaş kodlama yakalamayı ve diğer izleyicileri bekletmez.</item>
/// <item>Hibrit: video ile gönderilen karolar "bulanık" işaretlenir; ekran <see cref="Timings.HybridRefreshDelay"/>
///   boyunca değişmezse bu karolar yüksek kaliteli JPEG (TILES) olarak videonun üstüne gönderilir (yazı netliği).</item>
/// </list>
/// Kodlayıcı yalnızca oturumun yakalama iş parçacığında kullanılır.
/// </summary>
internal sealed partial class HostSession
{
    private const int MaxConsecutiveEmptyEncodes = 30;

    private readonly AdaptiveQuality _adaptive;
    private readonly IReadOnlyList<string> _hostCodecs;
    private readonly long _clockStart = Stopwatch.GetTimestamp();
    private string _codec = ProtocolLimits.CodecJpegTiles;
    private int _keyframeRequested;

    // Yalnızca yakalama iş parçacığı:
    private IVideoEncoder? _encoder;
    private bool _videoDisabled;
    private bool _forceKeyframe;
    private bool _repeatFrame;
    private bool _stageAll;
    private int _emptyEncodes;
    private double _lastEncodeAt = double.MinValue / 2;
    private double _fpsWaitMs = -1;
    private double _lastKeyframeServed = double.MinValue / 2;
    private double _lastChangeAt;
    private DirtyTileMap? _blurry;
    private bool _sendingHybrid;
    private double _avgFrameBytes;
    // Kilit altında hazırlanıp kilit dışında kodlanacak kare.
    private bool _encodePending, _pendingForce, _pendingChanged;
    private double _pendingAt;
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
    /// <summary>S7 (P5): yakalama iş parçacığının son hesapladığı uçuş penceresi.</summary>
    internal int LastWindow => Volatile.Read(ref _lastWindow);
    private int _lastWindow;

    private bool VideoActive => _codec == ProtocolLimits.CodecH264 && !_videoDisabled;

    /// <summary>Tekdüze saat (ms, alt-milisaniye çözünürlüklü): kare hızı adımlaması için TickCount64 (~15,6 ms) yetmez.</summary>
    private double NowMs() => Stopwatch.GetElapsedTime(_clockStart).TotalMilliseconds;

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
        _encodePending = false;
        if (e is null)
            return;
        try { e.Dispose(); }
        catch (Exception ex) { CoreLog.Warn("video encoder dispose failed", ex); }
    }

    /// <summary>
    /// Bekleyen iş varsa yakalama kısa beklesin (fps zamanı gelince hemen gönderilsin; ACK zaten döngüyü uyandırır).
    /// <paramref name="dirtyPending"/>: ekran kilidi altında alınmış "değişen bölge var" bilgisi.
    /// </summary>
    private TimeSpan NextCaptureTimeout(bool dirtyPending)
    {
        bool pending = dirtyPending || (VideoActive && (_repeatFrame || _forceKeyframe
                       || Volatile.Read(ref _keyframeRequested) == 1 || _blurry is { IsEmpty: false }));
        if (!pending)
            return _t.CaptureTimeout;
        double ms = 10;
        if (_fpsWaitMs >= 0)
            ms = Math.Clamp(_fpsWaitMs, 1, ms); // kare hızı adımı: tam zamanında uyan
        var shortWait = TimeSpan.FromMilliseconds(ms);
        return _t.CaptureTimeout > shortWait ? shortWait : _t.CaptureTimeout;
    }

    /// <summary>Monitör değişti: aynı boyutta olsa da yeni görüntü anahtar kareyle başlasın (tam dönüşümle).</summary>
    private void OnVideoSourceChanged()
    {
        _forceKeyframe = true;
        _stageAll = true;
        _blurry?.Clear();
    }

    /// <summary>
    /// Ekran okuma kilidi altında: kodlanacak kare var mı karar verir ve varsa değişen bölgeleri kodlayıcıya hazırlar
    /// (<see cref="IVideoEncoder.Stage"/>). true dönerse <see cref="EncodePrepared"/> kilit bırakıldıktan sonra çağrılmalı.
    /// </summary>
    private bool PrepareVideo(TileDiffer differ, DirtyTileMap dirty, CancellationToken ct)
    {
        _fpsWaitMs = -1;
        _encodePending = false;
        if (differ.Buffer is not { } buffer)
            return false;
        _adaptive.Tick();
        double now = NowMs();
        int w = differ.Width, h = differ.Height;

        _blurry ??= new DirtyTileMap(differ.TileSize);
        if (_encoder is null || _encoder.Width != w || _encoder.Height != h)
        {
            if (!StartEncoder(w, h, ct))
            {
                FallBackToJpeg(dirty, w, h);
                return false;
            }
        }
        var encoder = _encoder!;
        _blurry.EnsureSize(w, h);

        bool keyRequested = Volatile.Read(ref _keyframeRequested) == 1
                            && now - _lastKeyframeServed >= _t.KeyframeMinInterval.TotalMilliseconds;
        bool want = !dirty.IsEmpty || _repeatFrame || _forceKeyframe || keyRequested;
        if (!want)
        {
            // Hibrit netlik: ekran durgun → video ile gönderilmiş bölgeleri yüksek kaliteli JPEG ile yenile.
            if (!_blurry.IsEmpty && now - _lastChangeAt >= _t.HybridRefreshDelay.TotalMilliseconds && CanSendFrame())
            {
                int before = FramesSent;
                _sendingHybrid = true;
                try { SendTiles(differ, _blurry, _t.HybridJpegQuality, _t.HybridMaxBytes, ct); }
                finally { _sendingHybrid = false; }
                if (FramesSent != before)
                    Interlocked.Increment(ref _hybridRefreshes);
            }
            return false;
        }

        double interval = 1000.0 / Math.Max(1, _adaptive.Fps);
        if (!CanSendFrame())
        {
            _meter.OnBlocked((int)interval);
            return false; // ara kareler atlanır: ACK gelince en yeni ekran kodlanır (takılma sonrası anahtar kare YOK)
        }
        double since = now - _lastEncodeAt;
        if (since < interval)
        {
            _fpsWaitMs = interval - since; // fps sınırı (değişiklikler birikir)
            return false;
        }

        var rects = dirty.Take();
        foreach (var r in rects)
            _blurry.Add(r);
        try
        {
            // Yalnızca son hazırlamadan beri değişen bölgeler (tekrarda boş liste: kodlayıcı tamponu zaten güncel).
            encoder.Stage(buffer, differ.Stride, _stageAll ? null : rects);
            _stageAll = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CoreLog.Warn("video stage failed; falling back to jpeg-tiles", ex);
            FallBackToJpeg(dirty, w, h);
            return false;
        }
        _encodePending = true;
        _pendingForce = _forceKeyframe || keyRequested;
        _pendingChanged = rects.Count > 0;
        _pendingAt = now;
        _lastEncodeAt = now;
        return true;
    }

    /// <summary>
    /// Ekran kilidi DIŞINDA: <see cref="PrepareVideo"/>'nun hazırladığı kareyi kodlar ve gönderir. Hata olursa JPEG'e düşer
    /// (tam ekran yenileme bir sonraki turda kilit altında istenir).
    /// </summary>
    private void EncodePrepared(CancellationToken ct)
    {
        if (!_encodePending || _encoder is not { } encoder)
            return;
        _encodePending = false;
        bool force = _pendingForce;
        double now = _pendingAt;

        int bitrate = _adaptive.BitrateBps;
        if (bitrate != encoder.BitrateBps)
        {
            try { encoder.SetBitrate(bitrate); }
            catch (Exception ex) when (ex is not OperationCanceledException) { CoreLog.Warn("video bitrate change failed", ex); }
        }

        EncodedVideo? encoded;
        long encodeStart = Stopwatch.GetTimestamp();
        try
        {
            encoded = encoder.EncodeStaged(force);
            _meter.OnEncoded((long)Stopwatch.GetElapsedTime(encodeStart).TotalMicroseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CoreLog.Warn("video encode failed; falling back to jpeg-tiles", ex);
            FallBackToJpeg(null, 0, 0);
            return;
        }
        if (force)
        {
            _forceKeyframe = false;
            _lastKeyframeServed = now;
            Interlocked.Exchange(ref _keyframeRequested, 0);
        }
        if (_pendingChanged || force)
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
                FallBackToJpeg(null, 0, 0);
            }
            return;
        }
        _emptyEncodes = 0;
        _repeatFrame = false;
        if (encoded.AnnexB.Length is 0 or > ProtocolLimits.MaxVideoFrameBytes)
        {
            CoreLog.Warn("encoded video frame has invalid size; falling back to jpeg-tiles");
            FallBackToJpeg(null, 0, 0);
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
        if (!encoded.Keyframe)
            NoteFrameSize(payload.Length); // anahtar kareler nadir ve büyük: pencere ortalamasına katılmaz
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
            // Kodlayıcıya bildirilen kare hızı tavanı: donanımda 60 (yazılım kodlayıcı kendisi 30'a kırpar).
            encoder = factory.Create(ProtocolLimits.CodecH264,
                new VideoEncoderSettings(w, h, _adaptive.BitrateBps, _adaptive.MaxFpsFor(_t.Adaptive.HardwareMaxFps)));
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
        // S7 (P7): kare hızı tavanı kodlayıcıya göre (donanım 60, yazılım 30).
        _adaptive.SetFpsCeiling(encoder.IsHardware ? _t.Adaptive.HardwareMaxFps : _t.Adaptive.MaxFps);
        var config = new VideoStreamConfig(ProtocolLimits.CodecH264, w, h, encoder.Profile, encoder.BitrateBps, encoder.IsHardware);
        SendSync(MessageType.VideoConfig, VideoMessages.EncodeConfig(config), ct);
        Interlocked.Increment(ref _videoConfigs);
        _forceKeyframe = true;
        _repeatFrame = true; // ekran değişmese de ilk (anahtar) kare gönderilsin
        _stageAll = true;
        if (_blurry is { } blurry)
        {
            blurry.EnsureSize(w, h);
            blurry.AddAll();
        } // yeni akışta her yer videodan gelir: durgunlukta hepsi netleştirilir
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

    /// <summary>
    /// S7 (P5): uçuştaki kare penceresi (en fazla bu kadar onaysız kare): bant genişliği × gecikme çarpımını
    /// karşılayacak kadar kare, <see cref="Timings.MinUnackedFrames"/>..<see cref="Timings.MaxUnackedFrames"/> arasında.
    /// RTT olarak taban gecikme (son 10 sn'nin en küçük PING RTT / ACK gecikmesi) kullanılır: kuyruk büyüdükçe pencere
    /// büyümez (kendini besleyen gecikme yok).
    /// </summary>
    private int CurrentWindow()
    {
        int window = FlightWindow.Compute(_adaptive.BitrateBps, _adaptive.BaseDelayMs, _avgFrameBytes,
            _t.MinUnackedFrames, _t.MaxUnackedFrames);
        Volatile.Write(ref _lastWindow, window);
        return window;
    }

    /// <summary>Ortalama kare boyutu (üstel ortalama, α = 1/8): P-kareler ve olağan TILES (hibrit yenileme hariç).</summary>
    private void NoteFrameSize(int bytes) =>
        _avgFrameBytes = _avgFrameBytes <= 0 ? bytes : _avgFrameBytes + (bytes - _avgFrameBytes) / 8;

    private void NoteTilesSent(int bytes, int inFlight)
    {
        _meter.OnSent(bytes, keyframe: false, inFlight);
        if (!_sendingHybrid)
            NoteFrameSize(bytes);
    }

    /// <summary>
    /// JPEG karolara düşer. <paramref name="dirty"/> verilirse (ekran kilidi altında) tüm ekran hemen işaretlenir; null ise
    /// (kilit dışında) tam yenileme bir sonraki turda kilit altında yapılır (<c>_refresh</c>).
    /// </summary>
    private void FallBackToJpeg(DirtyTileMap? dirty, int w, int h)
    {
        DisposeEncoder();
        Volatile.Write(ref _videoDisabled, true);
        _blurry = null;
        _adaptive.SetFpsCeiling(_t.Adaptive.MaxFps);
        // JPEG yolu bir sonraki karede tüm ekranı gönderir (viewer'daki video görüntüsünün üstüne).
        if (dirty is not null)
        {
            dirty.EnsureSize(w, h);
            dirty.AddAll();
        }
        else
        {
            Interlocked.Exchange(ref _refresh, 1);
        }
    }
}

/// <summary>S7 (P5): uyarlanır uçuş penceresi hesabı (saf işlev; birim testli).</summary>
internal static class FlightWindow
{
    /// <summary>
    /// clamp(⌈(bit hızı / 8) × RTT / ortalama kare boyutu⌉, min, max). RTT veya ortalama yoksa <paramref name="min"/>.
    /// </summary>
    public static int Compute(int bitrateBps, long? rttMs, double avgFrameBytes, int min, int max)
    {
        min = Math.Max(1, min);
        max = Math.Max(min, max);
        if (rttMs is not long rtt || rtt <= 0 || avgFrameBytes <= 0 || bitrateBps <= 0)
            return min;
        double bdpBytes = bitrateBps / 8.0 * rtt / 1000.0;
        double frames = Math.Ceiling(bdpBytes / avgFrameBytes);
        return (int)Math.Clamp(frames, min, max);
    }
}
