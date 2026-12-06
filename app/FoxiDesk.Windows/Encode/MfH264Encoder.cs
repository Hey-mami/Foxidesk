using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;

namespace FoxiDesk.Windows.Encode;

/// <summary>
/// Media Foundation H.264 kodlayıcı MFT'si (Faz 7, YOL-HARITASI §7.1). Girdi: BGRA → NV12 (CPU, <see cref="Nv12Frame"/>:
/// S7 P7 — kalıcı tampon, yalnızca değişen bölgeler dönüştürülür; <see cref="Stage"/> ekran kilidi altında,
/// <see cref="EncodeStaged"/> kilit dışında).
/// Ayarlar: düşük gecikme (CODECAPI_AVLowLatencyMode, VT_BOOL), CBR, ortalama bit hızı, B-kare yok, main (olmazsa
/// baseline) profil. S7 (P4): GOP 600 sn (≈ sonsuz; reddedilirse 60/10 sn) — anahtar kare yalnızca başlangıçta ve
/// istek üzerine; "varsa" CODECAPI_AVScenarioInfo = DisplayRemoting ve CODECAPI_AVEncCommonBufferSize ≈ 100 ms
/// (reddedilirse sessizce geçilir, <see cref="Tuning"/>); kodlayıcı ömrü boyunca timeBeginPeriod(1) (Dispose'ta
/// timeEndPeriod, dengeli). Kare hızı tavanı: donanım 60, yazılım 30 (S7 P7).
/// <para>Donanım MFT'leri asenkrondur: MF_TRANSFORM_ASYNC_UNLOCK ile açılır, METransformNeedInput /
/// METransformHaveOutput olayları ayrı bir olay iş parçacığında engelleyici <c>GetEvent</c> ile alınır; kodlama iş
/// parçacığı bir olay tutamacında bekler (Sleep yok; Encode çıktıyı en fazla <see cref="AsyncOutputWaitMs"/> bekler).
/// MFT IMFShutdown sunmuyorsa (engelleyici bekleme sonlandırılamaz) 1 ms'lik yoklamaya düşülür. Eşzamanlı (yazılım)
/// MFT'de bekleme yoktur: ProcessInput/ProcessOutput doğrudan çağrılır.</para>
/// Anahtar karede SPS/PPS yoksa çıktı türünün dizi başlığı eklenir. Yalnızca tek iş parçacığından (host oturum döngüsü)
/// kullanılır.
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class MfH264Encoder : IVideoEncoder
{
    private const int AsyncOutputWaitMs = 500;
    private const int AsyncInputWaitMs = 500;
    private const int PumpJoinMs = 2000;

    private readonly MftCandidate _candidate;
    private IMFTransform* _mft;
    private ICodecAPI* _codecApi;
    private IMFMediaEventGenerator* _events;
    private readonly bool _async;
    private readonly int _encW, _encH, _fps;
    private readonly long _frameDuration;
    private readonly bool _providesSamples;
    private readonly uint _outputSize;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _nextSampleTime; // tekdüze zaman damgası: bir sonraki örnek en erken bu anda (100 ns)
    private readonly int _vbvMs;
    private readonly Nv12Frame _nv12;
    private byte[]? _sequenceHeader;
    private int _pendingNeedInput;
    private readonly List<byte[]> _pendingOutput = [];
    private int _outputWaitMs = AsyncOutputWaitMs;
    private bool _disposed;
    private int _timerPeriod; // 1: timeBeginPeriod(1) başarılı → Dispose'ta timeEndPeriod(1)
    // Asenkron MFT olay iş parçacığı: yalnızca GetEvent çağırır; MFT'nin diğer yöntemleri kodlama iş parçacığında.
    private IMFShutdown* _shutdown;
    private Thread? _pump;
    private volatile bool _pumpStop;
    private volatile Exception? _pumpError;
    private readonly ConcurrentQueue<uint> _eventQueue = new();
    private readonly AutoResetEvent _eventSignal = new(false);

    public string Codec => VideoCodecs.H264;
    public bool IsHardware { get; }
    public string Profile { get; }
    public string Name => _candidate.Name;
    public int Width { get; }
    public int Height { get; }
    public int BitrateBps { get; private set; }
    /// <summary>Kare hızı (MF_MT_FRAME_RATE): donanım ≤ 60, yazılım ≤ 30.</summary>
    public int Fps => _fps;
    /// <summary>Uygulanan isteğe bağlı ayarlar (tanılama; ör. "scenario=ok vbv=no gop=600s events=thread").</summary>
    public string Tuning { get; } = "";

    /// <exception cref="VideoCodecException">MFT bu ayarlarla yapılandırılamadı.</exception>
    /// <param name="vbvMs">Kodlayıcı tamponu (CODECAPI_AVEncCommonBufferSize) milisaniye cinsinden; 0 = kodlayıcının
    /// varsayılanı (ayarlanmaz). Ürün <see cref="DefaultVbvMs"/> kullanır; farklı değerler yalnızca ölçüm testi içindir.</param>
    public MfH264Encoder(MftCandidate candidate, VideoEncoderSettings s, bool align16, int vbvMs = DefaultVbvMs)
    {
        _candidate = candidate;
        _vbvMs = Math.Max(0, vbvMs);
        IsHardware = candidate.Hardware;
        Width = s.Width;
        Height = s.Height;
        _fps = Math.Clamp(s.Fps, 1, candidate.Hardware ? 60 : 30);
        _frameDuration = 10_000_000L / _fps;
        int align = align16 ? 16 : 2;
        _encW = (s.Width + align - 1) / align * align;
        _encH = (s.Height + align - 1) / align * align;
        BitrateBps = Math.Max(100_000, s.BitrateBps);
        _nv12 = new Nv12Frame(s.Width, s.Height, _encW, _encH);

        _mft = candidate.Activate();
        if (_mft == null)
            throw new VideoCodecException("Kodlayıcı MFT etkinleştirilemedi: " + candidate.Name);
        bool ok = false;
        try
        {
            IMFAttributes* attrs = null;
            if (_mft->GetAttributes(&attrs).Succeeded && attrs != null)
            {
                try
                {
                    if (MfCommon.TryGetUInt32(attrs, PInvoke.MF_TRANSFORM_ASYNC, out uint isAsync) && isAsync != 0)
                    {
                        MfCommon.SetUInt32(attrs, PInvoke.MF_TRANSFORM_ASYNC_UNLOCK, 1);
                        _async = true;
                    }
                    try { MfCommon.SetUInt32(attrs, PInvoke.MF_LOW_LATENCY, 1); }
                    catch (Exception e) when (MfCommon.IsComError(e)) { /* isteğe bağlı */ }
                }
                finally
                {
                    MfCommon.Release(ref attrs);
                }
            }
            if (_async)
            {
                _events = MfCommon.QueryInterface<IMFMediaEventGenerator>(_mft, typeof(IMFMediaEventGenerator).GUID);
                if (_events == null)
                    throw new VideoCodecException("Asenkron MFT olay üreteci yok.");
            }

            _codecApi = MfCommon.QueryInterface<ICodecAPI>(_mft, typeof(ICodecAPI).GUID);
            var tuning = new List<string>(4);
            // S7 (P4): senaryo ipucu önce (bazı sürücüler diğer varsayılanları buna göre seçer). Desteklenmezse geçilir.
            tuning.Add("scenario=" + (MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVScenarioInfo).GUID,
                (uint)eAVScenarioInfo.eAVScenarioInfo_DisplayRemoting) ? "ok" : "no"));
            MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonRateControlMode).GUID, MfCommon.RateControlCbr);
            MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonMeanBitRate).GUID, (uint)BitrateBps);
            tuning.Add("vbv=" + (_vbvMs == 0 ? "default"
                : MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonBufferSize).GUID, VbvBits(BitrateBps))
                    ? _vbvMs.ToString(CultureInfo.InvariantCulture) + "ms" : "no"));
            MfCommon.SetCodecBool(_codecApi, typeof(CODECAPI_AVLowLatencyMode).GUID, true);
            tuning.Add("gop=" + SetGop(s.GopSeconds));
            MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncMPVDefaultBPictureCount).GUID, 0);
            // 0 = en hızlı … 100 = en kaliteli. Ekran paylaşımı: gecikme önemli.
            MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonQualityVsSpeed).GUID, 33);

            // Kodlayıcıda önce çıktı, sonra girdi türü.
            Profile = SetOutputType(MfCommon.ProfileMain) ? "main"
                : SetOutputType(MfCommon.ProfileBaseline) ? "baseline"
                : throw new VideoCodecException("H.264 çıktı türü kabul edilmedi.");
            if (!SetInputType())
                throw new VideoCodecException("NV12 girdi türü kabul edilmedi.");

            MFT_OUTPUT_STREAM_INFO info;
            _mft->GetOutputStreamInfo(0, &info);
            _providesSamples = (info.dwFlags & (MfCommon.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MfCommon.MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
            _outputSize = Math.Max(info.cbSize, (uint)Math.Max(64 * 1024, _encW * _encH * 3 / 2));

            _mft->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
            _mft->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
            _sequenceHeader = ReadSequenceHeader();
            if (_async)
                tuning.Add("events=" + (StartEventPump() ? "thread" : "poll"));
            // S7 (P4): 1 ms zamanlayıcı çözünürlüğü yalnızca kodlayıcı (= video oturumu) yaşadıkça; Dispose'ta geri alınır.
            if (PInvoke.timeBeginPeriod(1) == PInvoke.TIMERR_NOERROR)
                _timerPeriod = 1;
            Tuning = string.Join(' ', tuning);
            ok = true;
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            throw new VideoCodecException($"Kodlayıcı yapılandırılamadı ({candidate.Name}, 0x{e.HResult:X8}).", e);
        }
        finally
        {
            if (!ok) ReleaseAll();
        }
    }

    /// <summary>Ürünün kodlayıcı tamponu (VBV), milisaniye veri.</summary>
    internal const int DefaultVbvMs = 100;

    /// <summary>Kodlayıcı tamponu (VBV, bit) = bit hızı × <see cref="_vbvMs"/>.</summary>
    private uint VbvBits(int bitrateBps) => (uint)Math.Max(64_000, (long)bitrateBps * _vbvMs / 1000);

    /// <summary>GOP'u önce istenen değerle (600 sn ≈ sonsuz), reddedilirse 60 ve 10 sn ile dener. Sonuç tanılama metni.</summary>
    private string SetGop(double gopSeconds)
    {
        double want = Math.Max(0.5, gopSeconds);
        foreach (double secs in new[] { want, 60.0, 10.0 })
        {
            if (secs > want)
                continue;
            long frames = Math.Clamp((long)Math.Round(_fps * secs), 1, int.MaxValue);
            if (MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncMPVGOPSize).GUID, (uint)frames))
                return secs.ToString("0.#", CultureInfo.InvariantCulture) + "s";
        }
        return "default";
    }

    private bool SetOutputType(uint profile)
    {
        var t = MfCommon.CreateMediaType();
        try
        {
            var a = (IMFAttributes*)t;
            MfCommon.SetGuid(a, PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Video);
            MfCommon.SetGuid(a, PInvoke.MF_MT_SUBTYPE, PInvoke.MFVideoFormat_H264);
            MfCommon.SetUInt32(a, PInvoke.MF_MT_AVG_BITRATE, (uint)BitrateBps);
            MfCommon.SetRatio(a, PInvoke.MF_MT_FRAME_SIZE, (uint)_encW, (uint)_encH);
            MfCommon.SetRatio(a, PInvoke.MF_MT_FRAME_RATE, (uint)_fps, 1);
            MfCommon.SetRatio(a, PInvoke.MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
            MfCommon.SetUInt32(a, PInvoke.MF_MT_INTERLACE_MODE, MfCommon.MFVideoInterlace_Progressive);
            MfCommon.SetUInt32(a, PInvoke.MF_MT_MPEG2_PROFILE, profile);
            return _mft->SetOutputType(0, t, 0).Succeeded;
        }
        finally
        {
            MfCommon.Release(ref t);
        }
    }

    private bool SetInputType()
    {
        var t = MfCommon.CreateMediaType();
        try
        {
            var a = (IMFAttributes*)t;
            MfCommon.SetGuid(a, PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Video);
            MfCommon.SetGuid(a, PInvoke.MF_MT_SUBTYPE, PInvoke.MFVideoFormat_NV12);
            MfCommon.SetRatio(a, PInvoke.MF_MT_FRAME_SIZE, (uint)_encW, (uint)_encH);
            MfCommon.SetRatio(a, PInvoke.MF_MT_FRAME_RATE, (uint)_fps, 1);
            MfCommon.SetRatio(a, PInvoke.MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
            MfCommon.SetUInt32(a, PInvoke.MF_MT_INTERLACE_MODE, MfCommon.MFVideoInterlace_Progressive);
            MfCommon.SetUInt32(a, PInvoke.MF_MT_YUV_MATRIX, MfCommon.MFVideoTransferMatrix_BT709);
            MfCommon.SetUInt32(a, PInvoke.MF_MT_VIDEO_NOMINAL_RANGE, MfCommon.MFNominalRange_16_235);
            MfCommon.SetUInt32(a, PInvoke.MF_MT_DEFAULT_STRIDE, (uint)_encW);
            return _mft->SetInputType(0, t, 0).Succeeded;
        }
        finally
        {
            MfCommon.Release(ref t);
        }
    }

    private byte[]? ReadSequenceHeader()
    {
        IMFMediaType* t = null;
        try
        {
            _mft->GetOutputCurrentType(0, &t);
            return MfCommon.TryGetBlob((IMFAttributes*)t, PInvoke.MF_MT_MPEG_SEQUENCE_HEADER);
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            return null;
        }
        finally
        {
            MfCommon.Release(ref t);
        }
    }

    public void SetBitrate(int bitrateBps)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bitrateBps = Math.Max(100_000, bitrateBps);
        if (bitrateBps == BitrateBps) return;
        // Çalışırken değiştirilebilir (MS kodlayıcı ve çoğu donanım kodlayıcı); olmazsa eski değer kalır.
        if (MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonMeanBitRate).GUID, (uint)bitrateBps))
        {
            BitrateBps = bitrateBps;
            if (_vbvMs > 0)
                MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonBufferSize).GUID, VbvBits(bitrateBps)); // isteğe bağlı
        }
    }

    /// <summary>Fabrikanın deneme karesi: asenkron kodlayıcının ilk çıktısı (başlatma) daha uzun beklenir.</summary>
    internal EncodedVideo? EncodeProbe(ReadOnlySpan<byte> bgra, int stride)
    {
        _outputWaitMs = 2000;
        try { return Encode(bgra, stride, forceKeyframe: true); }
        finally { _outputWaitMs = AsyncOutputWaitMs; }
    }

    public EncodedVideo? Encode(ReadOnlySpan<byte> bgra, int stride, bool forceKeyframe)
    {
        Stage(bgra, stride, null);
        return EncodeStaged(forceKeyframe);
    }

    public void Stage(ReadOnlySpan<byte> bgra, int stride, IReadOnlyList<PixelRect>? dirty)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            _nv12.Stage(bgra, stride, dirty);
        }
        catch (ArgumentException e)
        {
            throw new VideoCodecException("Kare kodlayıcıya hazırlanamadı.", e);
        }
    }

    public EncodedVideo? EncodeStaged(bool forceKeyframe)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_nv12.HasFrame)
            throw new VideoCodecException("Kodlanacak kare hazırlanmadı.");
        MfCommon.Startup();
        try
        {
            IMFSample* sample = CreateInputSample();
            try
            {
                if (forceKeyframe)
                    MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncVideoForceKeyFrame).GUID, 1);
                if (_async)
                    EncodeAsync(sample);
                else
                    EncodeSync(sample);
            }
            finally
            {
                MfCommon.Release(ref sample);
            }
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            throw new VideoCodecException($"H.264 kodlama hatası (0x{e.HResult:X8}).", e);
        }
        return TakeOutput();
    }

    /// <summary>Hazırlanan NV12'yi yeni bir MF örneğine kopyalar (asenkron MFT girdiyi çıktıya kadar tutabilir).</summary>
    private IMFSample* CreateInputSample()
    {
        int size = _nv12.Buffer.Length;
        MfCommon.CreateEmptySample((uint)size, out var sample, out var buffer);
        try
        {
            byte* p;
            uint max;
            buffer->Lock(&p, &max, null);
            try
            {
                if (max < (uint)size)
                    throw new VideoCodecException("MF girdi tamponu küçük.");
                _nv12.Buffer.AsSpan().CopyTo(new Span<byte>(p, size));
            }
            finally
            {
                buffer->Unlock();
            }
            buffer->SetCurrentLength((uint)size);
            // Zaman damgası duvar saatinden (değişken kare hızı: hız denetimi gerçek süreyi görsün) ama tekdüze ve
            // kare süresinden sık değil: art arda hızlı gelen kareler (ör. ACK sonrası birikmiş kare, testler) üst üste
            // binen örnek süreleri oluşturmaz, hız denetiminin kare bütçesi koşudan koşuya değişmez.
            long now = Math.Max(_clock.ElapsedTicks * 10_000_000L / Stopwatch.Frequency, _nextSampleTime);
            _nextSampleTime = now + _frameDuration;
            sample->SetSampleTime(now);
            sample->SetSampleDuration(_frameDuration);
            var s = sample;
            sample = null;
            return s;
        }
        finally
        {
            MfCommon.Release(ref buffer);
            MfCommon.Release(ref sample);
        }
    }

    private void EncodeSync(IMFSample* sample)
    {
        var hr = _mft->ProcessInput(0, sample, 0);
        if (hr == HRESULT.MF_E_NOTACCEPTING)
        {
            DrainOutput();
            hr = _mft->ProcessInput(0, sample, 0);
        }
        if (hr.Failed)
            throw new VideoCodecException($"ProcessInput 0x{hr.Value:X8}");
        DrainOutput();
    }

    private void EncodeAsync(IMFSample* sample)
    {
        // Girdi isteği gelene kadar bekle (bu arada gelen çıktıları topla).
        var sw = Stopwatch.StartNew();
        ProcessEvents();
        while (_pendingNeedInput == 0)
        {
            long left = AsyncInputWaitMs - sw.ElapsedMilliseconds;
            if (left <= 0)
                return; // kodlayıcı girdi istemiyor: bu kare atlanır (çağıran null alır ve tekrar dener)
            WaitForEvent((int)left);
            ProcessEvents();
        }
        var hr = _mft->ProcessInput(0, sample, 0);
        if (hr.Failed)
            throw new VideoCodecException($"ProcessInput (async) 0x{hr.Value:X8}");
        _pendingNeedInput--;
        // Bu girdinin çıktısını bekle.
        sw.Restart();
        ProcessEvents();
        while (_pendingOutput.Count == 0)
        {
            long left = _outputWaitMs - sw.ElapsedMilliseconds;
            if (left <= 0)
                break;
            WaitForEvent((int)left);
            ProcessEvents();
        }
    }

    /// <summary>
    /// Asenkron MFT olay iş parçacığını başlatır. Engelleyici GetEvent yalnızca IMFShutdown ile sonlandırılabildiğinden,
    /// MFT bunu sunmuyorsa false (yoklama kullanılır).
    /// </summary>
    private bool StartEventPump()
    {
        _shutdown = MfCommon.QueryInterface<IMFShutdown>(_mft, typeof(IMFShutdown).GUID);
        if (_shutdown == null)
            return false;
        try
        {
            var t = new Thread(PumpLoop) { IsBackground = true, Name = "FoxiDesk MFT events" };
            t.Start();
            _pump = t;
            return true;
        }
        catch (Exception e) when (e is OutOfMemoryException or ThreadStartException)
        {
            MfCommon.Release(ref _shutdown);
            return false;
        }
    }

    /// <summary>Olay iş parçacığı: engelleyici GetEvent → olay türü kuyruğa, kodlama iş parçacığı uyandırılır.</summary>
    private void PumpLoop()
    {
        try
        {
            MfCommon.Startup();
            while (!_pumpStop)
            {
                IMFMediaEvent* evt = null;
                var hr = _events->GetEvent(0, &evt);
                if (hr.Failed || evt == null)
                {
                    if (!_pumpStop && hr != HRESULT.MF_E_SHUTDOWN)
                        _pumpError = new VideoCodecException($"GetEvent 0x{hr.Value:X8}");
                    break;
                }
                try
                {
                    uint type;
                    evt->GetType(&type);
                    _eventQueue.Enqueue(type);
                }
                finally
                {
                    MfCommon.Release(ref evt);
                }
                _eventSignal.Set();
            }
        }
        catch (Exception e)
        {
            if (!_pumpStop)
                _pumpError = e;
        }
        finally
        {
            try { _eventSignal.Set(); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Yeni olay gelene (veya süre dolana) kadar bekler. Olay iş parçacığı yoksa 1 ms'lik yoklama.</summary>
    private void WaitForEvent(int timeoutMs)
    {
        if (_pumpError is { } err)
            throw new VideoCodecException("Kodlayıcı olay akışı kesildi.", err);
        _eventSignal.WaitOne(_pump is null ? Math.Min(timeoutMs, 1) : timeoutMs);
    }

    /// <summary>Bekleyen tüm olayları işler (olay iş parçacığının kuyruğu ya da yoklama).</summary>
    private void ProcessEvents()
    {
        if (_pump is null)
        {
            while (PollEvent()) { }
            return;
        }
        while (_eventQueue.TryDequeue(out uint type))
            HandleEvent(type);
    }

    private void HandleEvent(uint type)
    {
        if (type == MfCommon.METransformNeedInput)
            _pendingNeedInput++;
        else if (type == MfCommon.METransformHaveOutput)
            DrainOutput(single: true);
    }

    /// <summary>Yoklama (IMFShutdown yoksa): bir olay işler; olay yoksa false.</summary>
    private bool PollEvent()
    {
        IMFMediaEvent* evt = null;
        var hr = _events->GetEvent(MEDIA_EVENT_GENERATOR_GET_EVENT_FLAGS.MF_EVENT_FLAG_NO_WAIT, &evt);
        if (hr == HRESULT.MF_E_NO_EVENTS_AVAILABLE || evt == null)
            return false;
        if (hr.Failed)
            throw new VideoCodecException($"GetEvent 0x{hr.Value:X8}");
        uint type;
        try
        {
            evt->GetType(&type);
        }
        finally
        {
            MfCommon.Release(ref evt);
        }
        HandleEvent(type);
        return true;
    }

    /// <summary>Hazır çıktıları alır (eşzamanlı MFT: NEED_MORE_INPUT'a kadar; asenkron: tek çıktı).</summary>
    private void DrainOutput(bool single = false)
    {
        for (int guard = 0; guard < 16; guard++)
        {
            IMFSample* outSample = null;
            IMFMediaBuffer* outBuffer = null;
            if (!_providesSamples)
                MfCommon.CreateEmptySample(_outputSize, out outSample, out outBuffer);
            try
            {
                var data = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = 0, pSample = outSample };
                uint status;
                var hr = _mft->ProcessOutput(0, 1, &data, &status);
                if (data.pEvents != null) MfCommon.Release(ref data.pEvents);
                if (hr == HRESULT.MF_E_TRANSFORM_NEED_MORE_INPUT)
                    return;
                if (hr == HRESULT.MF_E_TRANSFORM_STREAM_CHANGE)
                {
                    // Çıktı türü yeniden seçilmeli (bazı donanım kodlayıcılar ilk karede yapar).
                    IMFMediaType* t = null;
                    if (_mft->GetOutputAvailableType(0, 0, &t).Succeeded && t != null)
                    {
                        _mft->SetOutputType(0, t, 0);
                        MfCommon.Release(ref t);
                    }
                    _sequenceHeader = ReadSequenceHeader() ?? _sequenceHeader;
                    continue;
                }
                if (hr.Failed)
                    throw new VideoCodecException($"ProcessOutput 0x{hr.Value:X8}");
                var produced = data.pSample;
                if (produced != null)
                {
                    var bytes = MfCommon.CopySample(produced);
                    if (_providesSamples)
                        MfCommon.Release(ref produced);
                    if (bytes.Length > 0)
                        _pendingOutput.Add(bytes);
                }
                if (single)
                    return;
            }
            finally
            {
                MfCommon.Release(ref outBuffer);
                MfCommon.Release(ref outSample);
            }
        }
    }

    private EncodedVideo? TakeOutput()
    {
        if (_pendingOutput.Count == 0)
            return null;
        int total = _pendingOutput.Sum(b => b.Length);
        var all = new byte[total];
        int o = 0;
        foreach (var b in _pendingOutput)
        {
            b.CopyTo(all, o);
            o += b.Length;
        }
        _pendingOutput.Clear();
        bool key = MfCommon.ContainsNal(all, 5);
        if (key && !MfCommon.ContainsNal(all, 7))
        {
            // SPS/PPS bant içinde değil: dizi başlığını öne ekle (çözücü her anahtar karede yeniden başlayabilsin).
            _sequenceHeader ??= ReadSequenceHeader();
            if (_sequenceHeader is { Length: > 0 } sh)
                all = [.. sh, .. all];
        }
        return new EncodedVideo(all, key);
    }

    private void ReleaseAll()
    {
        if (_mft != null)
        {
            try { _mft->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0); }
            catch (Exception e) when (MfCommon.IsComError(e)) { }
        }
        bool pumpStopped = StopEventPump();
        if (Interlocked.Exchange(ref _timerPeriod, 0) == 1)
            _ = PInvoke.timeEndPeriod(1);
        if (pumpStopped)
            MfCommon.Release(ref _events);
        else
            _events = null; // olay iş parçacığı hâlâ GetEvent içinde: işaretçi bırakılmaz (sızıntı, çökme değil)
        MfCommon.Release(ref _codecApi);
        MfCommon.Release(ref _mft);
        _candidate.Release(shutdown: true);
    }

    /// <summary>Olay iş parçacığını IMFShutdown ile uyandırıp bekler. İş parçacığı bitmediyse false.</summary>
    private bool StopEventPump()
    {
        var pump = _pump;
        _pumpStop = true;
        if (_shutdown != null)
        {
            try { _shutdown->Shutdown(); }
            catch (Exception e) when (MfCommon.IsComError(e)) { }
        }
        bool stopped = pump is null || pump.Join(PumpJoinMs);
        if (stopped)
        {
            MfCommon.Release(ref _shutdown);
            _eventSignal.Dispose();
        }
        else
        {
            _shutdown = null; // iş parçacığı yaşıyor: MFT'ye dokunan işaretçiler bırakılmaz
        }
        _pump = null;
        return stopped;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseAll();
    }
}
