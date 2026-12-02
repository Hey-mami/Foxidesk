using System.Buffers.Binary;
using System.Text.Json;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Core.Protocol;

/// <summary>
/// Faz 7 video mesajları (docs/protocol.md §4): VIDEO_CONFIG (0x16), VIDEO_FRAME (0x17), KEYFRAME_REQ (0x18).
/// Decode* yöntemleri ağdan gelen yükü düşman kabul eder: her sınır ve biçim hatası <see cref="ProtocolException"/>.
/// </summary>
internal static class VideoMessages
{
    public static readonly string[] Profiles = ["baseline", "main", "high"];

    /// <summary>
    /// Kodek pazarlığı: viewer'ın tercih sırasındaki ilk, host'un da desteklediği kodek. "jpeg-tiles" her zaman
    /// desteklenir; viewer listesinde hiçbiri yoksa null (host "unsupported" ile reddeder).
    /// </summary>
    public static string? Negotiate(IReadOnlyList<string> viewerCodecs, IReadOnlyList<string> hostCodecs)
    {
        foreach (var c in viewerCodecs)
        {
            if (c == ProtocolLimits.CodecJpegTiles || hostCodecs.Contains(c))
                return c;
        }
        return null;
    }

    /// <summary>HELLO'da ilan edilecek liste: verilenler (bilinen, tekrarsız) + sonda her zaman "jpeg-tiles".</summary>
    public static List<string> AdvertisedCodecs(IEnumerable<string>? preferred)
    {
        var list = new List<string>();
        foreach (var c in preferred ?? [])
        {
            if ((c is ProtocolLimits.CodecH264 or ProtocolLimits.CodecJpegTiles) && !list.Contains(c))
                list.Add(c);
        }
        if (!list.Contains(ProtocolLimits.CodecJpegTiles))
            list.Add(ProtocolLimits.CodecJpegTiles);
        return list;
    }

    // ── VIDEO_CONFIG ─────────────────────────────────────────────────────────
    public static byte[] EncodeConfig(VideoStreamConfig c)
    {
        Validate(c.Codec, c.Width, c.Height, c.Profile, c.BitrateBps, throwArg: true);
        return JsonSerializer.SerializeToUtf8Bytes(new VideoConfigDto
        {
            Codec = c.Codec, Width = c.Width, Height = c.Height, Profile = c.Profile, Bitrate = c.BitrateBps,
            Hw = c.Hardware,
        }, CoreJsonContext.Default.VideoConfigDto);
    }

    public static VideoStreamConfig DecodeConfig(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.VideoConfigDto);
        if (d.Codec is null || d.Width is not int w || d.Height is not int h || d.Profile is null || d.Bitrate is not int br)
            throw new ProtocolException("VIDEO_CONFIG alanı eksik.");
        Validate(d.Codec, w, h, d.Profile, br, throwArg: false);
        return new VideoStreamConfig(d.Codec, w, h, d.Profile, br, d.Hw == true);
    }

    private static void Validate(string codec, int w, int h, string profile, int bitrate, bool throwArg)
    {
        string? error = null;
        if (codec != ProtocolLimits.CodecH264)
            error = "VIDEO_CONFIG kodeği desteklenmiyor.";
        else if (w is < 1 or > ProtocolLimits.MaxVideoDimension || h is < 1 or > ProtocolLimits.MaxVideoDimension)
            error = "VIDEO_CONFIG boyutu geçersiz.";
        else if (!Profiles.Contains(profile))
            error = "VIDEO_CONFIG profili geçersiz.";
        else if (bitrate is < 1 or > ProtocolLimits.MaxVideoBitrate)
            error = "VIDEO_CONFIG bit hızı geçersiz.";
        if (error is null)
            return;
        if (throwArg)
            throw new ArgumentOutOfRangeException(nameof(codec), error);
        throw new ProtocolException(error);
    }

    // ── VIDEO_FRAME ──────────────────────────────────────────────────────────
    public static byte[] EncodeFrame(uint frameNo, bool keyframe, ReadOnlySpan<byte> annexB)
    {
        if (annexB.IsEmpty || annexB.Length > ProtocolLimits.MaxVideoFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(annexB), "VIDEO_FRAME boyutu geçersiz.");
        var buf = new byte[ProtocolLimits.VideoFrameHeaderBytes + annexB.Length];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(s, frameNo);
        s[4] = keyframe ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(s[5..], (uint)annexB.Length);
        annexB.CopyTo(s[ProtocolLimits.VideoFrameHeaderBytes..]);
        return buf;
    }

    public static VideoFrameUpdate DecodeFrame(ReadOnlySpan<byte> p)
    {
        if (p.Length < ProtocolLimits.VideoFrameHeaderBytes)
            throw new ProtocolException("VIDEO_FRAME kısa.");
        uint frameNo = BinaryPrimitives.ReadUInt32BigEndian(p);
        byte flags = p[4];
        if ((flags & ~0x01) != 0)
            throw new ProtocolException("VIDEO_FRAME bayrakları geçersiz.");
        uint len = BinaryPrimitives.ReadUInt32BigEndian(p[5..]);
        if (len == 0 || len > ProtocolLimits.MaxVideoFrameBytes || len != (uint)(p.Length - ProtocolLimits.VideoFrameHeaderBytes))
            throw new ProtocolException("VIDEO_FRAME uzunluğu geçersiz.");
        return new VideoFrameUpdate(frameNo, (flags & 1) != 0, p[ProtocolLimits.VideoFrameHeaderBytes..].ToArray());
    }
}
