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

    // ── VIDEO_STATS (S7) ─────────────────────────────────────────────────────
    private const byte StatsVersion = 1;

    /// <summary>
    /// <c>u8 sürüm(1), u8 bayrak (bit0 donanım, bit1 video), u16 fps, u32 kodlamaOrt µs, u32 kodlamaEnÇok µs,
    /// u32 gönderilen bit/sn, u32 hedef bit/sn, u16 atlanan, u16 anahtar, u16 pencere, u16 uçuştaEnÇok, u16 rtt ms
    /// (0xFFFF = bilinmiyor), u32 ortalama kare bayt</c> — 34 bayt, büyük endian. Değerler alan sınırına kırpılır.
    /// </summary>
    public static byte[] EncodeStats(VideoStats v)
    {
        var buf = new byte[ProtocolLimits.VideoStatsBytes];
        var s = buf.AsSpan();
        s[0] = StatsVersion;
        s[1] = (byte)((v.HardwareEncoder ? 1 : 0) | (v.Video ? 2 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], U16(v.Fps));
        BinaryPrimitives.WriteUInt32BigEndian(s[4..], U32(v.EncodeAvgUs));
        BinaryPrimitives.WriteUInt32BigEndian(s[8..], U32(v.EncodeMaxUs));
        BinaryPrimitives.WriteUInt32BigEndian(s[12..], U32(v.SentBitrateBps));
        BinaryPrimitives.WriteUInt32BigEndian(s[16..], U32(v.TargetBitrateBps));
        BinaryPrimitives.WriteUInt16BigEndian(s[20..], U16(v.Skipped));
        BinaryPrimitives.WriteUInt16BigEndian(s[22..], U16(v.Keyframes));
        BinaryPrimitives.WriteUInt16BigEndian(s[24..], U16(v.Window));
        BinaryPrimitives.WriteUInt16BigEndian(s[26..], U16(v.InFlightMax));
        BinaryPrimitives.WriteUInt16BigEndian(s[28..], v.RttMs < 0 ? ushort.MaxValue : (ushort)Math.Min(v.RttMs, ushort.MaxValue - 1));
        BinaryPrimitives.WriteUInt32BigEndian(s[30..], U32(v.AvgFrameBytes));
        return buf;
    }

    /// <summary>Bilinmeyen sürüm: null (yok sayılır). Kısa yük veya tanımsız bayrak: ihlal. Fazla baytlar yok sayılır.</summary>
    public static VideoStats? DecodeStats(ReadOnlySpan<byte> p)
    {
        if (p.Length < ProtocolLimits.VideoStatsBytes || p.Length > ProtocolLimits.MaxJsonBytes)
            throw new ProtocolException("VIDEO_STATS uzunluğu geçersiz.");
        if (p[0] != StatsVersion)
            return null;
        if ((p[1] & ~0x03) != 0)
            throw new ProtocolException("VIDEO_STATS bayrakları geçersiz.");
        ushort rtt = BinaryPrimitives.ReadUInt16BigEndian(p[28..]);
        return new VideoStats(
            (p[1] & 1) != 0, (p[1] & 2) != 0,
            BinaryPrimitives.ReadUInt16BigEndian(p[2..]),
            I32(BinaryPrimitives.ReadUInt32BigEndian(p[4..])),
            I32(BinaryPrimitives.ReadUInt32BigEndian(p[8..])),
            I32(BinaryPrimitives.ReadUInt32BigEndian(p[12..])),
            I32(BinaryPrimitives.ReadUInt32BigEndian(p[16..])),
            BinaryPrimitives.ReadUInt16BigEndian(p[20..]),
            BinaryPrimitives.ReadUInt16BigEndian(p[22..]),
            BinaryPrimitives.ReadUInt16BigEndian(p[24..]),
            BinaryPrimitives.ReadUInt16BigEndian(p[26..]),
            rtt == ushort.MaxValue ? -1 : rtt,
            I32(BinaryPrimitives.ReadUInt32BigEndian(p[30..])));
    }

    private static ushort U16(int v) => (ushort)Math.Clamp(v, 0, ushort.MaxValue);
    private static uint U32(int v) => (uint)Math.Max(0, v);
    private static int I32(uint v) => (int)Math.Min(v, int.MaxValue);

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
