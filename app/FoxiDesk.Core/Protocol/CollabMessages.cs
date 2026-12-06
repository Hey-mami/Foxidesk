using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Core.Protocol;

/// <summary>
/// S5-1: CHAT (0x60), ANNOTATE_STATE (0x61), ANNOTATE (0x62) kodlaması (docs/protocol.md §4.4).
/// Decode* ağdan gelen yükü düşman kabul eder: her biçim/sınır hatası <see cref="ProtocolException"/>.
/// </summary>
internal static class CollabMessages
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // ── CHAT ─────────────────────────────────────────────────────────────────
    // u8 n, n bayt gönderen adı (UTF-8, 0 = ad yok, n ≤ 192), kalan: mesaj metni (UTF-8, 1..12000 bayt, ≤ 4000 karakter)
    /// <summary>Gönderen adı alanının bayt sınırı (64 karakter × en fazla 3 bayt).</summary>
    public const int MaxChatNameBytes = 192;

    /// <summary>Temizlenmiş metni (ve isteğe bağlı gönderen adını) kodlar. Boş veya sınırı aşan metin <see cref="ArgumentOutOfRangeException"/>.</summary>
    public static byte[] EncodeChat(string text, string? from = null)
    {
        if (string.IsNullOrEmpty(text) || text.Length > ProtocolLimits.MaxChatChars)
            throw new ArgumentOutOfRangeException(nameof(text), "Sohbet metni uzunluğu geçersiz.");
        var t = StrictUtf8.GetBytes(text);
        if (t.Length > ProtocolLimits.MaxChatBytes)
            throw new ArgumentOutOfRangeException(nameof(text), "Sohbet metni çok büyük.");
        byte[] n = [];
        if (!string.IsNullOrEmpty(from))
        {
            if (from.Length > ProtocolLimits.MaxNameChars)
                throw new ArgumentOutOfRangeException(nameof(from), "Gönderen adı çok uzun.");
            n = StrictUtf8.GetBytes(from);
            if (n.Length > MaxChatNameBytes)
                throw new ArgumentOutOfRangeException(nameof(from), "Gönderen adı çok büyük.");
        }
        var b = new byte[1 + n.Length + t.Length];
        b[0] = (byte)n.Length;
        n.CopyTo(b, 1);
        t.CopyTo(b, 1 + n.Length);
        return b;
    }

    /// <summary>
    /// Ham metni ve gönderen adını döner (henüz temizlenmemiş; çağıran <see cref="ChatText.Sanitize"/> ve
    /// <see cref="TextSanitizer.DisplayName"/> uygular). Ad yoksa <c>null</c>.
    /// </summary>
    public static (string Text, string? From) DecodeChat(ReadOnlySpan<byte> p)
    {
        if (p.Length < 2)
            throw new ProtocolException("CHAT çok kısa.");
        int n = p[0];
        if (n > MaxChatNameBytes || p.Length < 1 + n + 1)
            throw new ProtocolException("CHAT gönderen adı geçersiz.");
        var body = p[(1 + n)..];
        if (body.Length > ProtocolLimits.MaxChatBytes)
            throw new ProtocolException("CHAT çok büyük.");
        string? from = null;
        string text;
        try
        {
            if (n > 0)
                from = StrictUtf8.GetString(p.Slice(1, n));
            text = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException) { throw new ProtocolException("CHAT geçersiz UTF-8."); }
        if (text.Length > ProtocolLimits.MaxChatChars || from?.Length > ProtocolLimits.MaxNameChars)
            throw new ProtocolException("CHAT çok uzun.");
        return (text, from);
    }

    // ── ANNOTATE_STATE ───────────────────────────────────────────────────────
    public static byte[] EncodeAnnotateState(bool enabled) =>
        JsonSerializer.SerializeToUtf8Bytes(new AnnotateStateDto { Enabled = enabled }, CoreJsonContext.Default.AnnotateStateDto);

    public static bool DecodeAnnotateState(ReadOnlySpan<byte> p)
    {
        if (p.Length > 1024)
            throw new ProtocolException("ANNOTATE_STATE çok büyük.");
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.AnnotateStateDto);
        return d.Enabled ?? throw new ProtocolException("ANNOTATE_STATE 'enabled' eksik.");
    }

    // ── ANNOTATE ─────────────────────────────────────────────────────────────
    // BEGIN : u8 op=1, u32 id, u8 tool, u8 color, u8 width, u16 x, u16 y      (12 bayt)
    // POINTS: u8 op=2, u32 id, u16 n, n × (u16 x, u16 y)                       (7 + 4n bayt, 1 ≤ n ≤ 128)
    // END   : u8 op=3, u32 id                                                 (5 bayt)
    // CLEAR : u8 op=4                                                         (1 bayt)
    // UNDO  : u8 op=5                                                         (1 bayt)
    private const int BeginLength = 12;
    private const int PointsHeader = 7;
    private const int EndLength = 5;

    /// <summary>Komutu kodlar; geçersiz alan (araç, renk, kalınlık, nokta sayısı) <see cref="ArgumentException"/>.</summary>
    public static byte[] EncodeAnnotation(AnnotationCommand c)
    {
        ArgumentNullException.ThrowIfNull(c);
        switch (c.Op)
        {
            case AnnotationOp.Begin:
            {
                if (c.Tool > AnnotationTool.Laser || c.Color > AnnotationLimits.MaxColor
                    || c.Width is < AnnotationLimits.MinWidth or > AnnotationLimits.MaxWidth || c.Points.Count != 1)
                    throw new ArgumentException("Geçersiz BEGIN.", nameof(c));
                var b = new byte[BeginLength];
                b[0] = (byte)AnnotationOp.Begin;
                BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(1), c.StrokeId);
                b[5] = (byte)c.Tool;
                b[6] = c.Color;
                b[7] = c.Width;
                BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8), c.Points[0].X);
                BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(10), c.Points[0].Y);
                return b;
            }
            case AnnotationOp.Points:
            {
                int n = c.Points.Count;
                if (n is < 1 or > AnnotationLimits.MaxPointsPerMessage)
                    throw new ArgumentException("Geçersiz nokta sayısı.", nameof(c));
                var b = new byte[PointsHeader + 4 * n];
                b[0] = (byte)AnnotationOp.Points;
                BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(1), c.StrokeId);
                BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(5), (ushort)n);
                for (int i = 0; i < n; i++)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(PointsHeader + 4 * i), c.Points[i].X);
                    BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(PointsHeader + 4 * i + 2), c.Points[i].Y);
                }
                return b;
            }
            case AnnotationOp.End:
            {
                var b = new byte[EndLength];
                b[0] = (byte)AnnotationOp.End;
                BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(1), c.StrokeId);
                return b;
            }
            case AnnotationOp.Clear:
            case AnnotationOp.Undo:
                return [(byte)c.Op];
            default:
                throw new ArgumentException("Bilinmeyen çizim komutu.", nameof(c));
        }
    }

    public static AnnotationCommand DecodeAnnotation(ReadOnlySpan<byte> p)
    {
        if (p.IsEmpty)
            throw new ProtocolException("ANNOTATE boş.");
        switch ((AnnotationOp)p[0])
        {
            case AnnotationOp.Begin:
            {
                if (p.Length != BeginLength)
                    throw new ProtocolException("ANNOTATE BEGIN uzunluğu geçersiz.");
                var tool = (AnnotationTool)p[5];
                byte color = p[6], width = p[7];
                if (tool > AnnotationTool.Laser || color > AnnotationLimits.MaxColor
                    || width is < AnnotationLimits.MinWidth or > AnnotationLimits.MaxWireWidth)
                    throw new ProtocolException("ANNOTATE BEGIN alanı geçersiz.");
                // S6-0: eski viewer'lar 32'ye kadar gönderebilir; ihlal sayılmaz ama MaxWidth'e kırpılır.
                width = Math.Min(width, AnnotationLimits.MaxWidth);
                var start = new AnnotationPoint(BinaryPrimitives.ReadUInt16BigEndian(p[8..]), BinaryPrimitives.ReadUInt16BigEndian(p[10..]));
                return AnnotationCommand.Begin(BinaryPrimitives.ReadUInt32BigEndian(p[1..]), tool, color, width, start);
            }
            case AnnotationOp.Points:
            {
                if (p.Length < PointsHeader + 4)
                    throw new ProtocolException("ANNOTATE POINTS kısa.");
                int n = BinaryPrimitives.ReadUInt16BigEndian(p[5..]);
                if (n is < 1 or > AnnotationLimits.MaxPointsPerMessage || p.Length != PointsHeader + 4 * n)
                    throw new ProtocolException("ANNOTATE POINTS sayısı/uzunluğu geçersiz.");
                var pts = new AnnotationPoint[n];
                for (int i = 0; i < n; i++)
                {
                    int o = PointsHeader + 4 * i;
                    pts[i] = new AnnotationPoint(BinaryPrimitives.ReadUInt16BigEndian(p[o..]), BinaryPrimitives.ReadUInt16BigEndian(p[(o + 2)..]));
                }
                return AnnotationCommand.AddPoints(BinaryPrimitives.ReadUInt32BigEndian(p[1..]), pts);
            }
            case AnnotationOp.End:
                if (p.Length != EndLength)
                    throw new ProtocolException("ANNOTATE END uzunluğu geçersiz.");
                return AnnotationCommand.End(BinaryPrimitives.ReadUInt32BigEndian(p[1..]));
            case AnnotationOp.Clear:
                return p.Length == 1 ? AnnotationCommand.Clear : throw new ProtocolException("ANNOTATE CLEAR uzunluğu geçersiz.");
            case AnnotationOp.Undo:
                return p.Length == 1 ? AnnotationCommand.Undo : throw new ProtocolException("ANNOTATE UNDO uzunluğu geçersiz.");
            default:
                throw new ProtocolException("Bilinmeyen ANNOTATE komutu.");
        }
    }
}

/// <summary>
/// Basit jeton kovası (S5-1): sohbet ve çizim mesajlarının hız sınırı. Aşan mesajlar ATILIR (bağlantı kapatılmaz).
/// İş parçacığı güvenli.
/// </summary>
internal sealed class RateGate(int capacity, double perSecond, Func<long>? clockMs = null)
{
    private readonly Lock _lock = new();
    private readonly Func<long> _clock = clockMs ?? (() => Environment.TickCount64);
    private double _tokens = capacity;
    private long _last = long.MinValue;

    /// <summary>Sohbet: 10 mesajlık ani yük, sonra saniyede 2.</summary>
    public static RateGate Chat(Func<long>? clockMs = null) => new(10, 2, clockMs);

    /// <summary>Çizim: 240 komutluk ani yük, sonra saniyede 120 (viewer noktaları ~30 ms'de bir toplar).</summary>
    public static RateGate Annotation(Func<long>? clockMs = null) => new(240, 120, clockMs);

    public bool TryTake()
    {
        lock (_lock)
        {
            long now = _clock();
            if (_last != long.MinValue && now > _last)
                _tokens = Math.Min(capacity, _tokens + (now - _last) * perSecond / 1000.0);
            _last = now;
            if (_tokens < 1)
                return false;
            _tokens -= 1;
            return true;
        }
    }
}
