using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;

namespace FoxiDesk.Windows.Encode;

/// <summary>
/// Media Foundation ortak yardımcıları (Faz 7): başlatma, MFT bulma, medya türü öznitelikleri, ICodecAPI değerleri,
/// Annex-B NAL tarama. Tüm COM işaretçileri çağıranın sorumluluğundadır (Release).
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal static unsafe class MfCommon
{
    public const uint METransformNeedInput = 601;
    public const uint METransformHaveOutput = 602;
    public const uint MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x100;
    public const uint MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES = 0x200;
    public const uint MFVideoInterlace_Progressive = 2;
    public const uint MFVideoTransferMatrix_BT709 = 1;
    public const uint MFNominalRange_16_235 = 2;
    public const uint ProfileBaseline = 66, ProfileMain = 77;
    public const uint RateControlCbr = 0;

    private static readonly Lock s_startLock = new();
    private static bool s_started;
    [ThreadStatic] private static bool t_comInitialized;

    /// <summary>
    /// CsWin32 başarısız HRESULT'u <see cref="Marshal.ThrowExceptionForHR(int)"/> ile istisnaya çevirir: bilinen kodlar
    /// COMException dışındaki türlere de eşlenir (E_NOTIMPL → NotImplementedException, E_INVALIDARG → ArgumentException …).
    /// </summary>
    public static bool IsComError(Exception e) =>
        e is COMException or ExternalException or NotImplementedException or ArgumentException or InvalidCastException
            or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or FileNotFoundException;

    /// <summary>Bu iş parçacığında COM'u (MTA) ve süreçte MF'yi bir kez başlatır.</summary>
    public static void Startup()
    {
        if (!t_comInitialized)
        {
            // STA iş parçacığında (UI) RPC_E_CHANGED_MODE döner: zararsız, mevcut apartman kullanılır.
            _ = PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED);
            t_comInitialized = true;
        }
        lock (s_startLock)
        {
            if (s_started)
                return;
            var hr = PInvoke.MFStartup(PInvoke.MF_VERSION, PInvoke.MFSTARTUP_FULL);
            if (hr.Failed)
                throw new VideoCodecException($"Media Foundation başlatılamadı (0x{hr.Value:X8}).");
            s_started = true; // süreç boyunca açık kalır (MFShutdown çağrılmaz; sayaçlı ve ucuz)
        }
    }

    /// <summary>Bir kategoride, giriş/çıkış alt türüne uyan MFT etkinleştiricilerini bulur (bayrak sırasına göre).</summary>
    public static List<MftCandidate> Enumerate(Guid category, MFT_ENUM_FLAG flags, Guid inputSubtype, Guid outputSubtype, bool hardware)
    {
        var result = new List<MftCandidate>();
        var input = new MFT_REGISTER_TYPE_INFO { guidMajorType = PInvoke.MFMediaType_Video, guidSubtype = inputSubtype };
        var output = new MFT_REGISTER_TYPE_INFO { guidMajorType = PInvoke.MFMediaType_Video, guidSubtype = outputSubtype };
        IMFActivate** list = null;
        uint count = 0;
        var hr = PInvoke.MFTEnumEx(category, flags, &input, &output, &list, &count);
        if (hr.Failed || list == null)
            return result;
        try
        {
            for (uint i = 0; i < count; i++)
            {
                var a = list[i];
                if (a == null) continue;
                result.Add(new MftCandidate(a, FriendlyName(a), hardware));
            }
        }
        finally
        {
            PInvoke.CoTaskMemFree(list);
        }
        return result;
    }

    private static string FriendlyName(IMFActivate* a)
    {
        try
        {
            var key = PInvoke.MFT_FRIENDLY_NAME_Attribute;
            PWSTR s;
            uint len;
            a->GetAllocatedString(&key, &s, &len);
            try { return new string(s.Value, 0, (int)Math.Min(len, 256)); }
            finally { PInvoke.CoTaskMemFree(s.Value); }
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            return "?";
        }
    }

    public static IMFMediaType* CreateMediaType()
    {
        IMFMediaType* t;
        var hr = PInvoke.MFCreateMediaType(&t);
        if (hr.Failed) throw new VideoCodecException($"MFCreateMediaType 0x{hr.Value:X8}");
        return t;
    }

    public static void SetGuid(IMFAttributes* a, Guid key, Guid value) => a->SetGUID(&key, &value);
    public static void SetUInt32(IMFAttributes* a, Guid key, uint value) => a->SetUINT32(&key, value);
    public static void SetUInt64(IMFAttributes* a, Guid key, ulong value) => a->SetUINT64(&key, value);
    public static void SetRatio(IMFAttributes* a, Guid key, uint hi, uint lo) => a->SetUINT64(&key, ((ulong)hi << 32) | lo);

    public static bool TryGetUInt32(IMFAttributes* a, Guid key, out uint value)
    {
        uint v = 0;
        try
        {
            a->GetUINT32(&key, &v);
            value = v;
            return true;
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            value = 0;
            return false;
        }
    }

    public static bool TryGetRatio(IMFAttributes* a, Guid key, out uint hi, out uint lo)
    {
        ulong v = 0;
        try
        {
            a->GetUINT64(&key, &v);
            hi = (uint)(v >> 32);
            lo = (uint)v;
            return true;
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            hi = lo = 0;
            return false;
        }
    }

    public static byte[]? TryGetBlob(IMFAttributes* a, Guid key)
    {
        try
        {
            byte* buf;
            uint size;
            a->GetAllocatedBlob(&key, &buf, &size);
            try { return new ReadOnlySpan<byte>(buf, (int)Math.Min(size, 64 * 1024)).ToArray(); }
            finally { PInvoke.CoTaskMemFree(buf); }
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            return null;
        }
    }

    /// <summary>ICodecAPI değeri (VT_UI4). Desteklenmiyorsa false (bazı donanım kodlayıcılar her ayarı tanımaz).</summary>
    public static bool SetCodecUInt32(ICodecAPI* api, Guid key, uint value)
    {
        if (api == null) return false;
        VARIANT v = default;
        v.Anonymous.Anonymous.vt = VARENUM.VT_UI4;
        v.Anonymous.Anonymous.Anonymous.ulVal = value;
        return api->SetValue(&key, &v).Succeeded;
    }

    /// <summary>ICodecAPI değeri (VT_BOOL; kodlayıcıda CODECAPI_AVLowLatencyMode bu türdendir).</summary>
    public static bool SetCodecBool(ICodecAPI* api, Guid key, bool value)
    {
        if (api == null) return false;
        VARIANT v = default;
        v.Anonymous.Anonymous.vt = VARENUM.VT_BOOL;
        v.Anonymous.Anonymous.Anonymous.boolVal = value ? VARIANT_BOOL.VARIANT_TRUE : VARIANT_BOOL.VARIANT_FALSE;
        return api->SetValue(&key, &v).Succeeded;
    }

    public static T* QueryInterface<T>(void* unknown, Guid iid) where T : unmanaged
    {
        if (unknown == null) return null;
        void* p = null;
        return ((IUnknown*)unknown)->QueryInterface(&iid, &p).Succeeded ? (T*)p : null;
    }

    public static void Release<T>(ref T* p) where T : unmanaged
    {
        if (p == null) return;
        ((IUnknown*)p)->Release();
        p = null;
    }

    /// <summary>Örneğin tüm verisini kopyalar.</summary>
    public static byte[] CopySample(IMFSample* sample)
    {
        IMFMediaBuffer* buf = null;
        sample->ConvertToContiguousBuffer(&buf);
        try
        {
            byte* p;
            uint max, cur;
            buf->Lock(&p, &max, &cur);
            try { return new ReadOnlySpan<byte>(p, (int)cur).ToArray(); }
            finally { buf->Unlock(); }
        }
        finally
        {
            Release(ref buf);
        }
    }

    /// <summary>Verilen veriden tek tamponlu bir örnek oluşturur.</summary>
    public static IMFSample* CreateSample(ReadOnlySpan<byte> data, long time, long duration)
    {
        IMFSample* sample = null;
        IMFMediaBuffer* buf = null;
        try
        {
            CreateEmptySample((uint)data.Length, out sample, out buf);
            byte* p;
            uint max;
            buf->Lock(&p, &max, null);
            try { data.CopyTo(new Span<byte>(p, (int)max)); }
            finally { buf->Unlock(); }
            buf->SetCurrentLength((uint)data.Length);
            sample->SetSampleTime(time);
            sample->SetSampleDuration(duration);
            var s = sample;
            sample = null;
            return s;
        }
        finally
        {
            Release(ref buf);
            Release(ref sample);
        }
    }

    /// <summary>Boş tamponlu örnek (çıktı için). Tampon işaretçisi ayrıca döner (çağıran Release eder).</summary>
    public static void CreateEmptySample(uint size, out IMFSample* sample, out IMFMediaBuffer* buffer)
    {
        IMFSample* s;
        IMFMediaBuffer* b;
        var hr = PInvoke.MFCreateSample(&s);
        if (hr.Failed) throw new VideoCodecException($"MFCreateSample 0x{hr.Value:X8}");
        hr = PInvoke.MFCreateMemoryBuffer(Math.Max(size, 1), &b);
        if (hr.Failed)
        {
            ((IUnknown*)s)->Release();
            throw new VideoCodecException($"MFCreateMemoryBuffer 0x{hr.Value:X8}");
        }
        s->AddBuffer(b);
        sample = s;
        buffer = b;
    }

    /// <summary>Annex-B veride verilen türde (ör. 5 = IDR, 7 = SPS) NAL var mı?</summary>
    public static bool ContainsNal(ReadOnlySpan<byte> annexB, int nalType)
    {
        for (int i = 0; i + 3 < annexB.Length; i++)
        {
            if (annexB[i] == 0 && annexB[i + 1] == 0 && annexB[i + 2] == 1)
            {
                if ((annexB[i + 3] & 0x1F) == nalType)
                    return true;
                i += 2;
            }
        }
        return false;
    }
}

/// <summary>MFTEnumEx sonucu: etkinleştirici (sahibi bu kayıt; <see cref="Release"/> ile bırakılır).</summary>
[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class MftCandidate(IMFActivate* activate, string name, bool hardware)
{
    private IMFActivate* _activate = activate;
    public string Name { get; } = name;
    public bool Hardware { get; } = hardware;

    /// <summary>MFT'yi oluşturur. Başarısızsa null.</summary>
    public IMFTransform* Activate()
    {
        if (_activate == null) return null;
        try
        {
            var iid = typeof(IMFTransform).GUID;
            return (IMFTransform*)_activate->ActivateObject(&iid);
        }
        catch (Exception e) when (MfCommon.IsComError(e))
        {
            return null;
        }
    }

    /// <summary>Etkinleştirilmiş nesneyi kapatır ve etkinleştiriciyi bırakır.</summary>
    public void Release(bool shutdown)
    {
        if (_activate == null) return;
        if (shutdown)
        {
            try { _activate->ShutdownObject(); }
            catch (Exception e) when (MfCommon.IsComError(e)) { }
        }
        ((IUnknown*)_activate)->Release();
        _activate = null;
    }
}
