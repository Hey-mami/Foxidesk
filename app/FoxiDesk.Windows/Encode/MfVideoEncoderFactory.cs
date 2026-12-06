using System.Runtime.Versioning;
using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace FoxiDesk.Windows.Encode;

/// <summary>
/// Media Foundation H.264 kodlayıcı fabrikası (Faz 7). Önce donanım kodlayıcılar
/// (<c>MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, HARDWARE | SORTANDFILTER)</c>: Intel/NVIDIA/AMD), olmazsa Windows'un
/// yazılım kodlayıcısı (SYNCMFT). Her aday bir deneme karesiyle doğrulanır; çalışmayan atlanır.
/// <c>FOXIDESK_VIDEO</c> ortam değişkeni: <c>jpeg</c> = H.264 kapalı, <c>software</c> = yalnızca yazılım kodlayıcı
/// (sorun giderme).
/// </summary>
[SupportedOSPlatform("windows8.0")]
public sealed class MfVideoEncoderFactory : IVideoEncoderFactory
{
    public static readonly MfVideoEncoderFactory Shared = new();

    private readonly Lazy<IReadOnlyList<string>> _codecs;

    /// <param name="mode">null: ortam değişkeni; "software": yalnızca yazılım; "jpeg": kapalı.</param>
    public MfVideoEncoderFactory(string? mode = null)
    {
        Mode = (mode ?? Environment.GetEnvironmentVariable("FOXIDESK_VIDEO") ?? "").Trim().ToLowerInvariant();
        _codecs = new(Probe, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string Mode { get; }

    /// <summary>Son oluşturulan kodlayıcının adı (tanılama; içerik değil).</summary>
    public string? LastEncoderName { get; private set; }

    public IReadOnlyList<string> Codecs => _codecs.Value;

    private IReadOnlyList<string> Probe()
    {
        if (Mode == "jpeg")
            return [];
        try
        {
            MfCommon.Startup();
            foreach (var hw in Mode == "software" ? [false] : new[] { true, false })
            {
                var list = Find(hw);
                bool any = list.Count > 0;
                foreach (var c in list) c.Release(shutdown: false);
                if (any) return [VideoCodecs.H264];
            }
        }
        catch (Exception e) when (e is VideoCodecException || MfCommon.IsComError(e) || e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Media Foundation yok (ör. N sürümü, sunucu çekirdeği): yalnızca JPEG.
        }
        return [];
    }

    private static List<MftCandidate> Find(bool hardware)
    {
        var flags = hardware
            ? MFT_ENUM_FLAG.MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER
            : MFT_ENUM_FLAG.MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG.MFT_ENUM_FLAG_LOCALMFT | MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER;
        return MfCommon.Enumerate(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, flags, PInvoke.MFVideoFormat_NV12, PInvoke.MFVideoFormat_H264, hardware);
    }

    public IVideoEncoder Create(string codec, VideoEncoderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (codec != VideoCodecs.H264 || Codecs.Count == 0)
            throw new VideoCodecException("H.264 kodlayıcı yok.");
        return Create(settings, preferHardware: Mode != "software");
    }

    /// <summary>Test/tanılama: donanım tercihini açıkça seçer.</summary>
    internal IVideoEncoder Create(VideoEncoderSettings settings, bool preferHardware, int vbvMs = MfH264Encoder.DefaultVbvMs)
    {
        MfCommon.Startup();
        var errors = new List<string>();
        foreach (var hw in preferHardware ? new[] { true, false } : [false])
        {
            foreach (var align16 in new[] { false, true })
            {
                var candidates = Find(hw);
                try
                {
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        var c = candidates[i];
                        candidates[i] = null!; // sahiplik kodlayıcıya geçer (başarısızsa kodlayıcı bırakır)
                        MfH264Encoder? enc = null;
                        try
                        {
                            enc = new MfH264Encoder(c, settings, align16, vbvMs);
                            if (!Validate(enc))
                                throw new VideoCodecException("deneme karesi kodlanamadı");
                            LastEncoderName = enc.Name;
                            return enc;
                        }
                        catch (VideoCodecException e)
                        {
                            errors.Add(c.Name + ": " + e.Message);
                            enc?.Dispose();
                        }
                    }
                }
                finally
                {
                    foreach (var c in candidates) c?.Release(shutdown: false);
                }
                if (!hw) break; // yazılım kodlayıcı hizalama istemez
            }
        }
        throw new VideoCodecException("Uygun H.264 kodlayıcı bulunamadı: " + string.Join("; ", errors.Take(4)));
    }

    /// <summary>Gri bir deneme karesi kodlar (bazı donanım MFT'leri ancak ilk girdide hata verir).</summary>
    private static bool Validate(MfH264Encoder enc)
    {
        var gray = new byte[enc.Width * enc.Height * 4];
        Array.Fill(gray, (byte)128);
        for (int i = 0; i < 4; i++)
        {
            if (enc.EncodeProbe(gray, enc.Width * 4) is { AnnexB.Length: > 0 })
                return true;
        }
        return false;
    }
}
