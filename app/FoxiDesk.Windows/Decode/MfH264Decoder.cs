using System.Runtime.Versioning;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Windows.Encode;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;

namespace FoxiDesk.Windows.Decode;

/// <summary>
/// Media Foundation H.264 çözücü MFT'si (Faz 7, viewer). Düşük gecikme açık (CODECAPI_AVLowLatencyMode — çözücüde
/// <b>VT_UI4</b> — ve MF_LOW_LATENCY): her girdi karesi hemen bir çıktı verir (yeniden sıralama tamponu yok).
/// Çıktı NV12 → BGRA (CPU, <see cref="Nv12Converter"/>), VIDEO_CONFIG boyutuna kırpılır. Akış değişiminde
/// (MF_E_TRANSFORM_STREAM_CHANGE: ilk SPS, çözünürlük) çıktı türü yeniden seçilir. Ağdan gelen veri düşmandır:
/// çözücü hatası <see cref="VideoCodecException"/> olur (viewer KEYFRAME_REQ gönderir), süreç çökmez.
/// Tek bir (çözme) iş parçacığından, sırayla kullanılır.
/// S7 (P6) bellek: BGRA çıktı tamponu ve MF çıktı örneği kare başına ayrılmaz, çözücü boyunca yeniden kullanılır. Dönen
/// <see cref="DecodedVideo.Bgra"/> bu yüzden yalnızca bir sonraki <see cref="Decode"/> çağrısına kadar geçerlidir. Tampon
/// bu nesneye aittir (paylaşılan havuzdan değil) ve her karede tamamen yazılır: başka akışın/eski karenin verisi görünmez.
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class MfH264Decoder : IVideoDecoder
{
    private readonly MftCandidate _candidate;
    private IMFTransform* _mft;
    private readonly int _width, _height;
    private int _frameW, _frameH, _pitch;
    private uint _outputSize;
    private bool _providesSamples;
    private long _time;
    private bool _disposed;
    private byte[]? _bgra;                 // yeniden kullanılan çıktı (VIDEO_CONFIG boyutu, bu çözücüye özel)
    private IMFSample* _outSample;         // yeniden kullanılan MF çıktı örneği (çözücü örnek sağlamıyorsa)
    private IMFMediaBuffer* _outBuffer;
    private uint _outSampleSize;

    public bool IsHardware => false;
    public string Name => _candidate.Name;

    public MfH264Decoder(MftCandidate candidate, int width, int height)
    {
        _candidate = candidate;
        _width = width;
        _height = height;
        _mft = candidate.Activate();
        if (_mft == null)
            throw new VideoCodecException("Çözücü MFT etkinleştirilemedi: " + candidate.Name);
        bool ok = false;
        try
        {
            IMFAttributes* attrs = null;
            if (_mft->GetAttributes(&attrs).Succeeded && attrs != null)
            {
                try { MfCommon.SetUInt32(attrs, PInvoke.MF_LOW_LATENCY, 1); }
                catch (Exception e) when (MfCommon.IsComError(e)) { }
                finally { MfCommon.Release(ref attrs); }
            }
            var api = MfCommon.QueryInterface<ICodecAPI>(_mft, typeof(ICodecAPI).GUID);
            MfCommon.SetCodecUInt32(api, typeof(CODECAPI_AVLowLatencyMode).GUID, 1); // ⚠️ çözücüde VT_UI4
            MfCommon.Release(ref api);

            var t = MfCommon.CreateMediaType();
            try
            {
                var a = (IMFAttributes*)t;
                MfCommon.SetGuid(a, PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Video);
                MfCommon.SetGuid(a, PInvoke.MF_MT_SUBTYPE, PInvoke.MFVideoFormat_H264);
                MfCommon.SetRatio(a, PInvoke.MF_MT_FRAME_SIZE, (uint)((width + 1) & ~1), (uint)((height + 1) & ~1));
                MfCommon.SetRatio(a, PInvoke.MF_MT_FRAME_RATE, 30, 1);
                MfCommon.SetRatio(a, PInvoke.MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
                MfCommon.SetUInt32(a, PInvoke.MF_MT_INTERLACE_MODE, MfCommon.MFVideoInterlace_Progressive);
                var hr = _mft->SetInputType(0, t, 0);
                if (hr.Failed)
                    throw new VideoCodecException($"H.264 girdi türü kabul edilmedi (0x{hr.Value:X8}).");
            }
            finally
            {
                MfCommon.Release(ref t);
            }
            if (!SelectOutputType())
                throw new VideoCodecException("NV12 çıktı türü yok.");
            _mft->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
            _mft->ProcessMessage(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
            ok = true;
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            throw new VideoCodecException($"Çözücü yapılandırılamadı ({candidate.Name}, 0x{e.HResult:X8}).", e);
        }
        finally
        {
            if (!ok) ReleaseAll();
        }
    }

    /// <summary>NV12 çıktı türünü seçer ve kare düzenini (boyut, satır aralığı, tampon boyutu) okur.</summary>
    private bool SelectOutputType()
    {
        for (uint i = 0; i < 64; i++)
        {
            IMFMediaType* t = null;
            var hr = _mft->GetOutputAvailableType(0, i, &t);
            if (hr.Failed || t == null)
                return false;
            try
            {
                var a = (IMFAttributes*)t;
                Guid sub = default;
                var key = PInvoke.MF_MT_SUBTYPE;
                a->GetGUID(&key, &sub);
                if (sub != PInvoke.MFVideoFormat_NV12)
                    continue;
                if (_mft->SetOutputType(0, t, 0).Failed)
                    return false;
                if (!MfCommon.TryGetRatio(a, PInvoke.MF_MT_FRAME_SIZE, out uint fw, out uint fh) || fw == 0 || fh == 0)
                {
                    fw = (uint)((_width + 15) & ~15);
                    fh = (uint)((_height + 15) & ~15);
                }
                _frameW = (int)Math.Min(fw, 16384);
                _frameH = (int)Math.Min(fh, 16384);
                _pitch = MfCommon.TryGetUInt32(a, PInvoke.MF_MT_DEFAULT_STRIDE, out uint stride) && (int)stride >= _frameW
                    ? (int)stride
                    : _frameW;
                MFT_OUTPUT_STREAM_INFO info;
                _mft->GetOutputStreamInfo(0, &info);
                _providesSamples = (info.dwFlags & (MfCommon.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MfCommon.MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
                _outputSize = Math.Max(info.cbSize, (uint)Nv12Converter.BufferSize(_pitch, _frameH));
                return true;
            }
            finally
            {
                MfCommon.Release(ref t);
            }
        }
        return false;
    }

    public DecodedVideo? Decode(ReadOnlySpan<byte> annexB, bool keyframe)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (annexB.IsEmpty)
            throw new VideoCodecException("Boş kare.");
        MfCommon.Startup();
        DecodedVideo? latest = null;
        try
        {
            var sample = MfCommon.CreateSample(annexB, _time, 333_333);
            _time += 333_333;
            try
            {
                var hr = _mft->ProcessInput(0, sample, 0);
                if (hr == HRESULT.MF_E_NOTACCEPTING)
                {
                    latest = Drain() ?? latest;
                    hr = _mft->ProcessInput(0, sample, 0);
                }
                if (hr.Failed)
                    throw new VideoCodecException($"Çözücü girdiyi reddetti (0x{hr.Value:X8}).");
            }
            finally
            {
                MfCommon.Release(ref sample);
            }
            latest = Drain() ?? latest;
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            throw new VideoCodecException($"H.264 çözme hatası (0x{e.HResult:X8}).", e);
        }
        return latest;
    }

    private DecodedVideo? Drain()
    {
        DecodedVideo? latest = null;
        for (int guard = 0; guard < 16; guard++)
        {
            IMFSample* outSample = null;
            if (!_providesSamples)
            {
                EnsureOutputSample();
                outSample = _outSample;
                _outBuffer->SetCurrentLength(0);
            }
            var data = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = 0, pSample = outSample };
            uint status;
            var hr = _mft->ProcessOutput(0, 1, &data, &status);
            if (data.pEvents != null) MfCommon.Release(ref data.pEvents);
            if (hr == HRESULT.MF_E_TRANSFORM_NEED_MORE_INPUT)
                return latest;
            if (hr == HRESULT.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                if (!SelectOutputType())
                    throw new VideoCodecException("Akış değişiminde NV12 çıktı türü yok.");
                continue;
            }
            if (hr.Failed)
                throw new VideoCodecException($"ProcessOutput 0x{hr.Value:X8}");
            var produced = data.pSample;
            if (produced == null)
                continue;
            try
            {
                latest = Convert(produced);
            }
            finally
            {
                if (_providesSamples) MfCommon.Release(ref produced);
            }
        }
        return latest;
    }

    /// <summary>Çıktı örneğini gerekirse (ilk kez / akış değişiminde daha büyük tampon gerekince) oluşturur.</summary>
    private void EnsureOutputSample()
    {
        if (_outSample != null && _outSampleSize >= _outputSize)
            return;
        ReleaseOutputSample();
        MfCommon.CreateEmptySample(_outputSize, out _outSample, out _outBuffer);
        _outSampleSize = _outputSize;
    }

    private void ReleaseOutputSample()
    {
        MfCommon.Release(ref _outBuffer);
        MfCommon.Release(ref _outSample);
        _outSampleSize = 0;
    }

    private DecodedVideo Convert(IMFSample* sample)
    {
        IMFMediaBuffer* buf = null;
        sample->ConvertToContiguousBuffer(&buf);
        try
        {
            byte* p;
            uint max, cur;
            buf->Lock(&p, &max, &cur);
            try
            {
                int w = Math.Min(_width, _frameW), h = Math.Min(_height, _frameH);
                var src = new ReadOnlySpan<byte>(p, (int)cur);
                // Bazı çözücüler satır aralığını bildirmez: tampon boyutundan çıkar (Y + UV = 1,5 × pitch × satır).
                int pitch = _pitch;
                if ((long)pitch * _frameH * 3 / 2 > cur && _frameH > 0)
                    pitch = (int)(cur * 2 / 3 / (uint)_frameH);
                if (pitch < w)
                    throw new VideoCodecException("Çözülen kare beklenenden küçük.");
                var bgra = _bgra ??= new byte[checked(_width * _height * 4)];
                if (w < _width || h < _height)
                    Array.Clear(bgra); // kare beklenenden küçük: yazılmayan kenarda önceki kare kalmasın
                Nv12Converter.ToBgra(src, pitch, _frameH, w, h, bgra, _width * 4);
                return new DecodedVideo(_width, _height, _width * 4, bgra);
            }
            catch (ArgumentException e)
            {
                throw new VideoCodecException("Çözülen kare düzeni geçersiz.", e);
            }
            finally
            {
                buf->Unlock();
            }
        }
        finally
        {
            MfCommon.Release(ref buf);
        }
    }

    private void ReleaseAll()
    {
        ReleaseOutputSample();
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

/// <summary>Viewer çözücü fabrikası (Faz 7): Windows'un H.264 çözücü MFT'si (eşzamanlı, yazılım/DXVA'sız).</summary>
[SupportedOSPlatform("windows8.0")]
public sealed class MfVideoDecoderFactory : IVideoDecoderFactory
{
    public static readonly MfVideoDecoderFactory Shared = new();
    private readonly Lazy<IReadOnlyList<string>> _codecs;

    public MfVideoDecoderFactory(string? mode = null)
    {
        Mode = (mode ?? Environment.GetEnvironmentVariable("FOXIDESK_VIDEO") ?? "").Trim().ToLowerInvariant();
        _codecs = new(Probe, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string Mode { get; }

    public IReadOnlyList<string> Codecs => _codecs.Value;

    private IReadOnlyList<string> Probe()
    {
        if (Mode == "jpeg")
            return [];
        try
        {
            MfCommon.Startup();
            var list = Find();
            bool any = list.Count > 0;
            foreach (var c in list) c.Release(shutdown: false);
            return any ? [VideoCodecs.H264] : [];
        }
        catch (Exception e) when (e is VideoCodecException || MfCommon.IsComError(e) || e is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    private static List<MftCandidate> Find() =>
        MfCommon.Enumerate(PInvoke.MFT_CATEGORY_VIDEO_DECODER,
            MFT_ENUM_FLAG.MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG.MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER,
            PInvoke.MFVideoFormat_H264, PInvoke.MFVideoFormat_NV12, hardware: false);

    public IVideoDecoder Create(string codec, int width, int height)
    {
        if (codec != VideoCodecs.H264 || Codecs.Count == 0)
            throw new VideoCodecException("H.264 çözücü yok.");
        if (width is < 1 or > 16384 || height is < 1 or > 16384)
            throw new VideoCodecException("Geçersiz boyut.");
        MfCommon.Startup();
        var candidates = Find();
        var errors = new List<string>();
        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                candidates[i] = null!;
                try
                {
                    return new MfH264Decoder(c, width, height);
                }
                catch (VideoCodecException e)
                {
                    errors.Add(c.Name + ": " + e.Message);
                }
            }
        }
        finally
        {
            foreach (var c in candidates) c?.Release(shutdown: false);
        }
        throw new VideoCodecException("Uygun H.264 çözücü bulunamadı: " + string.Join("; ", errors.Take(4)));
    }
}
