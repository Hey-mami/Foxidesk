using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Session;

/// <summary>Uyarlanabilir kalite sınırları (YOL-HARITASI §7.2).</summary>
internal sealed record AdaptiveLimits
{
    public static readonly AdaptiveLimits Default = new();

    public int MinBitrate { get; init; } = 1_000_000;
    public int MaxBitrate { get; init; } = 20_000_000;
    public int StartBitrate { get; init; } = 4_000_000;
    /// <summary>Toplamsal artış adımı (bit/sn), her <see cref="IncreaseInterval"/>'da bir.</summary>
    public int BitrateStep { get; init; } = 1_000_000;
    public int MinFps { get; init; } = 5;
    /// <summary>Kare hızı tavanı: yazılım kodlayıcı ve JPEG karolar (S7 P7).</summary>
    public int MaxFps { get; init; } = 30;
    /// <summary>S7 (P7): donanım H.264 kodlayıcıda kare hızı tavanı.</summary>
    public int HardwareMaxFps { get; init; } = 60;
    public int FpsStep { get; init; } = 5;
    public int MinJpegQuality { get; init; } = 40;
    public int MaxJpegQuality { get; init; } = 85;
    public int StartJpegQuality { get; init; } = 70;
    public int JpegStep { get; init; } = 5;
    /// <summary>Kuyruk gecikmesi (ACK gecikmesi − taban − kendi aktarım süresi) bunu aşarsa tıkanıklık sayılır.</summary>
    public TimeSpan CongestionDelay { get; init; } = TimeSpan.FromMilliseconds(150);
    /// <summary>Uçuştaki kare bu kadar süre ACK almazsa (takılma) tıkanıklık sayılır.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan IncreaseInterval { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Azaltmadan sonra bu süre artış yapılmaz.</summary>
    public TimeSpan HoldAfterDecrease { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>İki azaltma arasında en az bu kadar (kuyruğun boşalması için) beklenir.</summary>
    public TimeSpan MinDecreaseInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>Taban gecikme (en küçük ACK gecikmesi) bu pencereyle tazelenir (yol değişirse).</summary>
    public TimeSpan BaseWindow { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// AIMD (toplamsal artış, çarpımsal azaltma) kalite denetleyicisi — Faz 7, YOL-HARITASI §7.2.
/// Girdi: gönderilen her karenin numarası/boyutu ve gelen ACK'lar (+ PING RTT). Her ACK için gecikme =
/// ACK zamanı − gönderim zamanı. Taban = penceredeki en küçük gecikme (≈ RTT + çözme). Karenin kendi aktarım süresi
/// (boyut / hedef bit hızı) çıkarıldıktan sonra kalan kuyruk gecikmesi <see cref="AdaptiveLimits.CongestionDelay"/>'i
/// aşarsa ya da uçuştaki kare <see cref="AdaptiveLimits.StallTimeout"/> boyunca onaylanmazsa: bit hızı yarıya, fps ×2/3,
/// JPEG kalitesi −10. Aksi hâlde kareler akarken her saniye: +1 Mbit/sn, +5 fps, +5 kalite (üst sınırlara kadar).
/// Tek iş parçacığından kullanılmaz: ACK okuma iş parçacığından, gönderim yakalama iş parçacığından gelir (kilitli).
/// Yalnızca sayılar tutulur (içerik yok).
/// </summary>
internal sealed class AdaptiveQuality
{
    private readonly AdaptiveLimits _l;
    private readonly Func<long> _clock;
    private readonly Lock _lock = new();
    private readonly Queue<(uint FrameNo, long SentAt, int Bytes)> _inFlight = new();
    private int _bitrate, _fps, _jpeg;
    private long _lastIncrease, _lastDecrease = long.MinValue / 2;
    private long _baseMs = -1, _nextBaseMs = -1, _baseWindowStart;
    private long _lastAckDelayMs = -1;
    private long _throughputWindowStart, _throughputBytes;
    private double _throughputBps;
    private int _decreases, _increases;
    // S5-3: hız/kalite tercihinin uyguladığı etkin sınırlar (varsayılan: _l).
    private int _minBitrate, _maxBitrate, _maxFps, _minJpeg, _maxJpeg;
    // S7 (P7): kodlayıcıya göre kare hızı tavanı (donanım 60, yazılım/JPEG 30); tercih (preset) bunun altında daraltır.
    private int _fpsCeiling;
    private QualityPreset _preset = QualityPreset.Balanced;

    public AdaptiveQuality(AdaptiveLimits? limits = null, Func<long>? clockMs = null)
    {
        _l = limits ?? AdaptiveLimits.Default;
        _clock = clockMs ?? (() => Environment.TickCount64);
        _minBitrate = _l.MinBitrate;
        _maxBitrate = _l.MaxBitrate;
        _fpsCeiling = _l.MaxFps;
        _maxFps = _l.MaxFps;
        _minJpeg = _l.MinJpegQuality;
        _maxJpeg = _l.MaxJpegQuality;
        _bitrate = Math.Clamp(_l.StartBitrate, _l.MinBitrate, _l.MaxBitrate);
        _fps = _l.MaxFps;
        _jpeg = Math.Clamp(_l.StartJpegQuality, _l.MinJpegQuality, _l.MaxJpegQuality);
        long now = _clock();
        _lastIncrease = now;
        _baseWindowStart = now;
        _throughputWindowStart = now;
    }

    public int BitrateBps { get { lock (_lock) return _bitrate; } }
    public int Fps { get { lock (_lock) return _fps; } }
    public int JpegQuality { get { lock (_lock) return _jpeg; } }
    /// <summary>Taban gecikme (ms); henüz ölçüm yoksa null.</summary>
    public long? BaseDelayMs { get { lock (_lock) return _baseMs < 0 ? null : _baseMs; } }
    public long? LastAckDelayMs { get { lock (_lock) return _lastAckDelayMs < 0 ? null : _lastAckDelayMs; } }
    /// <summary>Onaylanan veri hızı (bit/sn, ~1 sn'lik pencereler).</summary>
    public double ThroughputBps { get { lock (_lock) return _throughputBps; } }
    internal int Decreases { get { lock (_lock) return _decreases; } }
    internal int Increases { get { lock (_lock) return _increases; } }

    /// <summary>S5-3: viewer'ın seçtiği hız/kalite tercihi.</summary>
    public QualityPreset Preset { get { lock (_lock) return _preset; } }

    /// <summary>
    /// S5-3: hız/kalite tercihini uygular. AIMD çalışmayı sürdürür; yalnızca sınırları daraltır ve o anki değerleri yeni
    /// sınırlara çeker. En iyi kalite: JPEG ≥ 70 ve bit hızı tabanı ≥ ¼ tavan; En hızlı: JPEG ≤ 55, bit hızı ≤ 4 Mbit/sn,
    /// fps ≤ 20 (az veri, düşük gecikme). Dengeli: varsayılan sınırlar.
    /// </summary>
    public void SetPreset(QualityPreset preset)
    {
        lock (_lock)
        {
            _preset = preset;
            switch (preset)
            {
                case QualityPreset.BestQuality:
                    _minJpeg = Math.Min(_l.MaxJpegQuality, Math.Max(_l.MinJpegQuality, 70));
                    _maxJpeg = Math.Max(_minJpeg, Math.Max(_l.MaxJpegQuality, 90));
                    _minBitrate = Math.Min(_l.MaxBitrate, Math.Max(_l.MinBitrate, _l.MaxBitrate / 4));
                    _maxBitrate = _l.MaxBitrate;
                    break;
                case QualityPreset.Fastest:
                    _minJpeg = Math.Min(_l.MinJpegQuality, 30);
                    _maxJpeg = Math.Max(_minJpeg, Math.Min(_l.MaxJpegQuality, 55));
                    _minBitrate = Math.Min(_l.MinBitrate, 500_000);
                    _maxBitrate = Math.Max(_minBitrate, Math.Min(_l.MaxBitrate, 4_000_000));
                    break;
                default:
                    _minJpeg = _l.MinJpegQuality;
                    _maxJpeg = _l.MaxJpegQuality;
                    _minBitrate = _l.MinBitrate;
                    _maxBitrate = _l.MaxBitrate;
                    break;
            }
            _maxFps = MaxFpsFor(_fpsCeiling, preset);
            _bitrate = Math.Clamp(_bitrate, _minBitrate, _maxBitrate);
            _fps = Math.Clamp(_fps, _l.MinFps, _maxFps);
            _jpeg = Math.Clamp(_jpeg, _minJpeg, _maxJpeg);
        }
    }

    /// <summary>Tercihin (En hızlı: ≤ 20) uygulandığı kare hızı tavanı.</summary>
    private int MaxFpsFor(int ceiling, QualityPreset preset) =>
        preset == QualityPreset.Fastest ? Math.Max(_l.MinFps, Math.Min(ceiling, 20)) : Math.Max(_l.MinFps, ceiling);

    /// <summary>S7 (P7): verilen tavanın, o anki tercihle daraltılmış hâli (ör. kodlayıcıya bildirilecek kare hızı).</summary>
    public int MaxFpsFor(int ceiling)
    {
        lock (_lock)
            return MaxFpsFor(ceiling, _preset);
    }

    /// <summary>
    /// S7 (P7): kodlayıcıya göre kare hızı tavanı (donanım H.264: <see cref="AdaptiveLimits.HardwareMaxFps"/>, yazılım ve
    /// JPEG: <see cref="AdaptiveLimits.MaxFps"/>). Tıkanıklıkla düşürülmemiş kare hızı yeni tavana hemen çıkar; düşürülmüşse
    /// AIMD adım adım artırır. Tavan inerse kare hızı kırpılır.
    /// </summary>
    public void SetFpsCeiling(int ceiling)
    {
        lock (_lock)
        {
            ceiling = Math.Max(_l.MinFps, ceiling);
            if (ceiling == _fpsCeiling)
                return;
            bool atMax = _fps >= _maxFps;
            _fpsCeiling = ceiling;
            _maxFps = MaxFpsFor(ceiling, _preset);
            _fps = atMax ? _maxFps : Math.Min(_fps, _maxFps);
        }
    }

    /// <summary>Kare gönderildi (VIDEO_FRAME veya TILES).</summary>
    public void OnSent(uint frameNo, int bytes)
    {
        lock (_lock)
        {
            _inFlight.Enqueue((frameNo, _clock(), Math.Max(0, bytes)));
            while (_inFlight.Count > 64)
                _inFlight.Dequeue();
        }
    }

    /// <summary>ACK geldi (kümülatif: ≤ frameNo olan her kare onaylanmış sayılır).</summary>
    public void OnAck(uint frameNo)
    {
        lock (_lock)
        {
            long now = _clock();
            (uint FrameNo, long SentAt, int Bytes)? newest = null;
            while (_inFlight.Count > 0 && _inFlight.Peek().FrameNo <= frameNo)
            {
                var f = _inFlight.Dequeue();
                _throughputBytes += f.Bytes;
                newest = f;
            }
            UpdateThroughput(now);
            if (newest is not { } n)
                return;

            long delay = Math.Max(0, now - n.SentAt);
            _lastAckDelayMs = delay;
            UpdateBase(delay, now);
            // Karenin kendi aktarım süresi (hedef bit hızında) beklenen gecikmedir; yalnızca fazlası kuyruktur.
            long serialization = (long)(n.Bytes * 8.0 * 1000.0 / Math.Max(1, _bitrate));
            long queueing = delay - _baseMs - serialization;
            if (queueing > (long)_l.CongestionDelay.TotalMilliseconds)
                Decrease(now);
            else
                MaybeIncrease(now);
        }
    }

    /// <summary>PING RTT ölçümü: taban gecikmenin alt sınırını iyileştirir (ACK gecikmesi ≥ RTT).</summary>
    public void OnRtt(TimeSpan rtt)
    {
        lock (_lock)
            UpdateBase((long)Math.Max(0, rtt.TotalMilliseconds), _clock());
    }

    /// <summary>Yakalama döngüsünde düzenli çağrılır: uzun süre ACK gelmeyen kare = tıkanıklık.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            long now = _clock();
            if (_inFlight.Count > 0 && now - _inFlight.Peek().SentAt > (long)_l.StallTimeout.TotalMilliseconds)
                Decrease(now);
        }
    }

    /// <summary>Uçuşta en eski kare ne zamandır bekliyor (ms); uçuşta kare yoksa 0.</summary>
    public long OldestInFlightMs()
    {
        lock (_lock)
            return _inFlight.Count == 0 ? 0 : _clock() - _inFlight.Peek().SentAt;
    }

    private void UpdateBase(long sample, long now)
    {
        if (_baseMs < 0 || sample < _baseMs)
            _baseMs = sample;
        if (_nextBaseMs < 0 || sample < _nextBaseMs)
            _nextBaseMs = sample;
        if (now - _baseWindowStart >= (long)_l.BaseWindow.TotalMilliseconds)
        {
            // Pencere doldu: yeni taban, son pencerenin en küçüğü (yol yavaşladıysa taban da yükselir).
            _baseMs = _nextBaseMs;
            _nextBaseMs = -1;
            _baseWindowStart = now;
        }
    }

    private void UpdateThroughput(long now)
    {
        long span = now - _throughputWindowStart;
        if (span < 1000)
            return;
        double bps = _throughputBytes * 8.0 * 1000.0 / span;
        _throughputBps = _throughputBps <= 0 ? bps : _throughputBps * 0.5 + bps * 0.5;
        _throughputBytes = 0;
        _throughputWindowStart = now;
    }

    private void Decrease(long now)
    {
        if (now - _lastDecrease < (long)_l.MinDecreaseInterval.TotalMilliseconds)
            return;
        _lastDecrease = now;
        _decreases++;
        _bitrate = Math.Max(_minBitrate, _bitrate / 2);
        _fps = Math.Max(_l.MinFps, _fps * 2 / 3);
        _jpeg = Math.Max(_minJpeg, _jpeg - 2 * _l.JpegStep);
    }

    private void MaybeIncrease(long now)
    {
        if (now - _lastDecrease < (long)_l.HoldAfterDecrease.TotalMilliseconds)
            return;
        if (now - _lastIncrease < (long)_l.IncreaseInterval.TotalMilliseconds)
            return;
        _lastIncrease = now;
        if (_bitrate >= _maxBitrate && _fps >= _maxFps && _jpeg >= _maxJpeg)
            return;
        _increases++;
        _bitrate = Math.Min(_maxBitrate, _bitrate + _l.BitrateStep);
        _fps = Math.Min(_maxFps, _fps + _l.FpsStep);
        _jpeg = Math.Min(_maxJpeg, _jpeg + _l.JpegStep);
    }
}
