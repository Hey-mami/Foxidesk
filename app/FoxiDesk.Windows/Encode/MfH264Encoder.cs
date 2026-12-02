using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;

namespace FoxiDesk.Windows.Encode;

/// <summary>
/// Media Foundation H.264 kodlayıcı MFT'si (Faz 7, YOL-HARITASI §7.1). Girdi: BGRA → NV12 (CPU, <see cref="Nv12Converter"/>).
/// Ayarlar: düşük gecikme (CODECAPI_AVLowLatencyMode, VT_BOOL), CBR, ortalama bit hızı, GOP ≈ 2 sn, B-kare yok,
/// main (olmazsa baseline) profil. Donanım MFT'leri asenkrondur: MF_TRANSFORM_ASYNC_UNLOCK ile açılır,
/// METransformNeedInput / METransformHaveOutput olayları beklenir (eşzamanlı bir sarmalayıcıyla: Encode çağrısı
/// çıktıyı en fazla <see cref="AsyncOutputWaitMs"/> bekler). Anahtar karede SPS/PPS yoksa çıktı türünün dizi başlığı eklenir.
/// Yalnızca tek iş parçacığından (host yakalama döngüsü) kullanılır.
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class MfH264Encoder : IVideoEncoder
{
    private const int AsyncOutputWaitMs = 500;
    private const int AsyncInputWaitMs = 500;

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
    private byte[]? _sequenceHeader;
    private int _pendingNeedInput;
    private readonly List<byte[]> _pendingOutput = [];
    private int _outputWaitMs = AsyncOutputWaitMs;
    private bool _disposed;

    public string Codec => VideoCodecs.H264;
    public bool IsHardware { get; }
    public string Profile { get; }
    public string Name => _candidate.Name;
    public int Width { get; }
    public int Height { get; }
    public int BitrateBps { get; private set; }

    /// <exception cref="VideoCodecException">MFT bu ayarlarla yapılandırılamadı.</exception>
    public MfH264Encoder(MftCandidate candidate, VideoEncoderSettings s, bool align16)
    {
        _candidate = candidate;
        IsHardware = candidate.Hardware;
        Width = s.Width;
        Height = s.Height;
        _fps = Math.Clamp(s.Fps, 1, 60);
        _frameDuration = 10_000_000L / _fps;
        int align = align16 ? 16 : 2;
        _encW = (s.Width + align - 1) / align * align;
        _encH = (s.Height + align - 1) / align * align;
        BitrateBps = Math.Max(100_000, s.BitrateBps);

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
            MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonRateControlMode).GUID, MfCommon.RateControlCbr);
            MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncCommonMeanBitRate).GUID, (uint)BitrateBps);
            MfCommon.SetCodecBool(_codecApi, typeof(CODECAPI_AVLowLatencyMode).GUID, true);
            MfCommon.SetCodecUInt32(_codecApi, typeof(CODECAPI_AVEncMPVGOPSize).GUID,
                (uint)Math.Max(1, (int)Math.Round(_fps * Math.Clamp(s.GopSeconds, 0.5, 10))));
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
            BitrateBps = bitrateBps;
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
        ObjectDisposedException.ThrowIf(_disposed, this);
        MfCommon.Startup();
        try
        {
            IMFSample* sample = CreateInputSample(bgra, stride);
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

    private IMFSample* CreateInputSample(ReadOnlySpan<byte> bgra, int stride)
    {
        int size = Nv12Converter.BufferSize(_encW, _encH);
        MfCommon.CreateEmptySample((uint)size, out var sample, out var buffer);
        try
        {
            byte* p;
            uint max;
            buffer->Lock(&p, &max, null);
            try
            {
                Nv12Converter.FromBgra(bgra, stride, Width, Height, new Span<byte>(p, (int)max), _encW, _encW, _encH);
            }
            finally
            {
                buffer->Unlock();
            }
            buffer->SetCurrentLength((uint)size);
            long now = _clock.ElapsedTicks * 10_000_000L / Stopwatch.Frequency;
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
        while (_pendingNeedInput == 0)
        {
            if (!PumpEvent())
            {
                if (sw.ElapsedMilliseconds > AsyncInputWaitMs)
                    return; // kodlayıcı girdi istemiyor: bu kare atlanır (çağıran null alır ve tekrar dener)
                Thread.Sleep(1);
            }
        }
        var hr = _mft->ProcessInput(0, sample, 0);
        if (hr.Failed)
            throw new VideoCodecException($"ProcessInput (async) 0x{hr.Value:X8}");
        _pendingNeedInput--;
        // Bu girdinin çıktısını bekle.
        sw.Restart();
        while (_pendingOutput.Count == 0 && sw.ElapsedMilliseconds < _outputWaitMs)
        {
            if (!PumpEvent())
                Thread.Sleep(1);
        }
        while (PumpEvent()) { }
    }

    /// <summary>Bir olay işler; olay yoksa false.</summary>
    private bool PumpEvent()
    {
        IMFMediaEvent* evt = null;
        var hr = _events->GetEvent(MEDIA_EVENT_GENERATOR_GET_EVENT_FLAGS.MF_EVENT_FLAG_NO_WAIT, &evt);
        if (hr == HRESULT.MF_E_NO_EVENTS_AVAILABLE || evt == null)
            return false;
        if (hr.Failed)
            throw new VideoCodecException($"GetEvent 0x{hr.Value:X8}");
        try
        {
            uint type;
            evt->GetType(&type);
            if (type == MfCommon.METransformNeedInput)
                _pendingNeedInput++;
            else if (type == MfCommon.METransformHaveOutput)
                DrainOutput(single: true);
        }
        finally
        {
            MfCommon.Release(ref evt);
        }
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
        MfCommon.Release(ref _events);
        MfCommon.Release(ref _codecApi);
        MfCommon.Release(ref _mft);
        _candidate.Release(shutdown: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseAll();
    }
}
