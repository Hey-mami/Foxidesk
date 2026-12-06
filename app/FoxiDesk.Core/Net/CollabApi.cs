using System.Globalization;
using System.Text;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

// ─────────────────────────────────────────────────────────────────────────────
// S5-1: oturum içi sohbet ve ekranda çizim (docs/protocol.md §4.4, docs/core-api.md).
// Sohbet yalnızca bellekte tutulur (Core hiçbir şey saklamaz/loglamaz); çizim yalnızca host ekranında,
// tıklama geçirgen bir kaplamada gösterilir.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Karşı taraftan gelen sohbet mesajı. <see cref="Text"/> <see cref="ChatText.Sanitize"/>'dan geçmiştir (düz metin).</summary>
public sealed record ChatMessage(string Text, DateTimeOffset At)
{
    /// <summary>
    /// Gönderenin görünen adı (temizlenmiş, en fazla 64 karakter) veya <c>null</c>. Host tarafında her zaman oturumun
    /// <see cref="SessionInfo.PeerName"/>'idir (viewer'ın yazdığı ad kullanılmaz); viewer tarafında host'un isteğe bağlı
    /// gönderdiği addır (çoklu viewer'da kimin yazdığını ayırmak için). Kimlik kanıtı DEĞİLDİR.
    /// </summary>
    public string? Sender { get; init; }
}

/// <summary>Sohbet gönderiminin sonucu.</summary>
public enum ChatSendStatus
{
    /// <summary>Mesaj gönderildi (yolda).</summary>
    Sent,
    /// <summary>Temizlendikten sonra boş kaldı; gönderilmedi.</summary>
    Empty,
    /// <summary><see cref="ChatText.MaxChars"/> karakterden uzun; gönderilmedi.</summary>
    TooLong,
    /// <summary>Çok hızlı gönderiliyor (kısa sürede çok mesaj); gönderilmedi.</summary>
    RateLimited,
    /// <summary>Oturum yok/onaylanmadı/kapandı veya karşı taraf sohbeti desteklemiyor.</summary>
    Unavailable,
}

/// <summary>Sohbet metni kuralları: düz metin, en fazla 4000 karakter; bağlantılar/biçim yorumlanmaz.</summary>
public static class ChatText
{
    /// <summary>En fazla karakter (UTF-16 kod birimi).</summary>
    public const int MaxChars = 4000;

    /// <summary>Bir mesajda en fazla ardışık satır sonu (en fazla bir boş satır).</summary>
    private const int MaxConsecutiveNewlines = 2;

    /// <summary>Bir harfin üstüne en fazla bu kadar birleşen işaret ("Zalgo" metnine karşı).</summary>
    private const int MaxConsecutiveMarks = 3;

    /// <summary>
    /// Gönderen adını temizler (tek satır, en fazla 64 karakter; bkz. görünen ad kuralları). Boş/yalnızca görünmez
    /// karakterden oluşan ad için <c>null</c>.
    /// </summary>
    public static string? SenderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        // Satır sonları/sekmeler kelimeleri yapıştırmasın: önce boşluğa çevrilir.
        string clean = TextSanitizer.DisplayName(name.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' '));
        return clean is "" or "?" && name.Trim() != "?" ? null : clean;
    }

    /// <summary>
    /// Karşı taraf düşmandır: satır sonları <c>\n</c>'e çevrilir, sekme boşluk olur; denetim, biçim (ör. U+202E sağdan sola
    /// geçersiz kılma, U+200B sıfır genişlikli boşluk; yalnızca birleştiriciler U+200C/U+200D kalır), özel kullanım, eşi
    /// olmayan vekil ve görünmez dolgu karakterleri atılır; en fazla iki ardışık satır sonu ve harf başına üç aksan kalır;
    /// baştaki/sondaki boşluklar kırpılır. Uzunluk KISALTILMAZ (bkz. <see cref="Check"/>).
    /// </summary>
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var sb = new StringBuilder(text.Length);
        int marks = 0, newlines = 0;
        bool afterBase = false;
        bool lastCr = false;
        foreach (var r in text.EnumerateRunes())
        {
            int v = r.Value;
            if (v == '\r' || v == '\n' || v is 0x85 or 0x2028 or 0x2029)
            {
                bool crlf = lastCr && v == '\n';
                lastCr = v == '\r';
                if (crlf)
                    continue;
                if (++newlines <= MaxConsecutiveNewlines)
                    sb.Append('\n');
                marks = 0;
                afterBase = false;
                continue;
            }
            lastCr = false;
            if (v == '\t')
                v = ' ';
            if (r == Rune.ReplacementChar || IsInvisibleFiller(v))
                continue;
            var cat = v == ' ' ? UnicodeCategory.SpaceSeparator : Rune.GetUnicodeCategory(r);
            switch (cat)
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.Surrogate:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                    continue;
                case UnicodeCategory.Format:
                    if (v is 0x200C or 0x200D && afterBase)
                        break; // ZWNJ/ZWJ: yazı sistemleri ve emoji dizileri
                    continue;
                case UnicodeCategory.NonSpacingMark:
                case UnicodeCategory.EnclosingMark:
                case UnicodeCategory.SpacingCombiningMark:
                    if (!afterBase || ++marks > MaxConsecutiveMarks)
                        continue;
                    break;
                case UnicodeCategory.SpaceSeparator:
                    afterBase = false;
                    marks = 0;
                    break;
                default:
                    afterBase = true;
                    marks = 0;
                    break;
            }
            newlines = 0;
            if (v == ' ')
                sb.Append(' ');
            else
                sb.Append(r.ToString());
        }
        return sb.ToString().Trim(' ', '\n', '\u3000', '\u00A0');
    }

    /// <summary>Metni temizler ve gönderilebilir mi bakar: <see cref="ChatSendStatus.Sent"/> = uygun.</summary>
    public static ChatSendStatus Check(string? text, out string clean)
    {
        clean = Sanitize(text);
        if (clean.Length == 0)
            return ChatSendStatus.Empty;
        return clean.Length > MaxChars ? ChatSendStatus.TooLong : ChatSendStatus.Sent;
    }

    private static bool IsInvisibleFiller(int v) => v is
        0x115F or 0x1160 or 0x3164 or 0xFFA0   // Hangul dolgu
        or 0x2800                               // Braille boş desen
        or 0x034F                               // birleştirme engelleyici (CGJ)
        or 0xFFFC;                              // nesne yer tutucu
}

/// <summary>Çizim aracı (ANNOTATE BEGIN).</summary>
public enum AnnotationTool : byte
{
    Pen = 0,
    Arrow = 1,
    Rectangle = 2,
    Ellipse = 3,
    /// <summary>Lazer işaretçi: son ~1,5 sn'nin izi; hareket durunca solar.</summary>
    Laser = 4,
}

/// <summary>ANNOTATE komut türü (ilk bayt).</summary>
public enum AnnotationOp : byte
{
    Begin = 1,
    Points = 2,
    End = 3,
    Clear = 4,
    Undo = 5,
}

/// <summary>Seçili (yakalanan) monitöre göre normalize nokta: 0..65535 (INPUT_MOUSE ile aynı).</summary>
public readonly record struct AnnotationPoint(ushort X, ushort Y);

/// <summary>Çizim sınırları (docs/protocol.md §4.4).</summary>
public static class AnnotationLimits
{
    /// <summary>Renk dizini 0..7 (kırmızı, turuncu, sarı, yeşil, mavi, mor, beyaz, siyah).</summary>
    public const byte MaxColor = 7;
    public const byte MinWidth = 1;
    /// <summary>
    /// Gönderilebilen en kalın çizgi (uzak piksel). S6-0: 32'den 12'ye indi — kalın çizgilerle ekranı örtmek zorlaşsın.
    /// </summary>
    public const byte MaxWidth = 12;
    /// <summary>
    /// Alınırken kabul edilen en büyük kalınlık (eski sürümler 32'ye kadar gönderebilir). <see cref="MaxWidth"/>'ten
    /// kalın değerler hata sayılmaz, <see cref="MaxWidth"/>'e kırpılır; bunun üstü protokol ihlalidir.
    /// </summary>
    public const byte MaxWireWidth = 32;
    /// <summary>
    /// Kaplamadaki tüm çizimlerin TEK grup saydamlığı (S6-0, PLAN §5 kural 1: gizlilik perdesi yok). Çizgiler tek katmanda
    /// birleştirilip bu saydamlıkla basılır: üst üste binen yüzlerce çizgi de ekranı bundan fazla örtemez (lazer dahil).
    /// </summary>
    public const double MaxOverlayOpacity = 0.5;
    public const int MaxPointsPerMessage = 128;
    /// <summary>Bir çizgide en fazla nokta (fazlası yok sayılır).</summary>
    public const int MaxPointsPerStroke = 4096;
    /// <summary>Tahtada en fazla çizgi (fazlasında en eskisi silinir).</summary>
    public const int MaxStrokes = 200;
    /// <summary>Lazer izinin görünür kaldığı süre (son hareketten sonra).</summary>
    public const int LaserFadeMs = 1500;
    /// <summary>Lazer izinde tutulan en fazla nokta.</summary>
    public const int LaserTrailPoints = 32;
}

/// <summary>Bir ANNOTATE komutu. Fabrika yöntemleriyle oluşturun; geçersiz alanlar gönderirken reddedilir.</summary>
public sealed record AnnotationCommand
{
    public AnnotationOp Op { get; init; }
    public uint StrokeId { get; init; }
    public AnnotationTool Tool { get; init; }
    public byte Color { get; init; }
    public byte Width { get; init; }
    public IReadOnlyList<AnnotationPoint> Points { get; init; } = [];

    public static AnnotationCommand Begin(uint strokeId, AnnotationTool tool, byte color, byte width, AnnotationPoint start) =>
        new() { Op = AnnotationOp.Begin, StrokeId = strokeId, Tool = tool, Color = color, Width = width, Points = [start] };

    public static AnnotationCommand AddPoints(uint strokeId, IReadOnlyList<AnnotationPoint> points) =>
        new() { Op = AnnotationOp.Points, StrokeId = strokeId, Points = points };

    public static AnnotationCommand End(uint strokeId) => new() { Op = AnnotationOp.End, StrokeId = strokeId };

    public static readonly AnnotationCommand Clear = new() { Op = AnnotationOp.Clear };

    public static readonly AnnotationCommand Undo = new() { Op = AnnotationOp.Undo };
}

/// <summary>Host'ta alınan çizim komutu + alındığı anda yakalanan monitör (kaplama bu monitörün üstüne konur).</summary>
public sealed record AnnotationEvent(AnnotationCommand Command, MonitorInfo? Monitor);

/// <summary>Tahtadaki bir çizgi. Şekillerde (ok, dikdörtgen, elips) <see cref="Points"/> yalnızca [başlangıç, son] tutar.</summary>
public sealed class AnnotationStroke
{
    internal AnnotationStroke(uint id, AnnotationTool tool, byte color, byte width, long nowMs)
    {
        Id = id;
        Tool = tool;
        Color = color;
        Width = width;
        LastActivityMs = nowMs;
    }

    public uint Id { get; }
    public AnnotationTool Tool { get; }
    public byte Color { get; }
    public byte Width { get; }
    public bool Ended { get; internal set; }
    public long LastActivityMs { get; internal set; }
    internal List<AnnotationPoint> PointList { get; } = [];
    public IReadOnlyList<AnnotationPoint> Points => PointList;
}

/// <summary>
/// Çizim tahtası (saf mantık; host kaplaması ve viewer'ın yerel yankısı kullanır). Tek iş parçacığından kullanılmalı.
/// Sınırlar: en fazla <see cref="AnnotationLimits.MaxStrokes"/> çizgi (en eskisi silinir), çizgi başına
/// <see cref="AnnotationLimits.MaxPointsPerStroke"/> nokta; bilinmeyen çizgiye nokta yok sayılır.
/// </summary>
public sealed class AnnotationBoard
{
    private readonly List<AnnotationStroke> _strokes = [];

    public IReadOnlyList<AnnotationStroke> Strokes => _strokes;

    public bool IsEmpty => _strokes.Count == 0;

    /// <summary>Komutu uygular; görünüm değiştiyse true.</summary>
    public bool Apply(AnnotationCommand c, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(c);
        switch (c.Op)
        {
            case AnnotationOp.Begin:
            {
                if (c.Points.Count == 0 || Find(c.StrokeId) is not null)
                    return false;
                foreach (var open in _strokes)
                    open.Ended = true; // tek etkin çizgi
                byte width = Math.Clamp(c.Width, AnnotationLimits.MinWidth, AnnotationLimits.MaxWidth); // S6-0: savunma
                var s = new AnnotationStroke(c.StrokeId, c.Tool, c.Color, width, nowMs);
                s.PointList.Add(c.Points[0]);
                _strokes.Add(s);
                if (_strokes.Count > AnnotationLimits.MaxStrokes)
                    _strokes.RemoveAt(0);
                return true;
            }
            case AnnotationOp.Points:
            {
                if (Find(c.StrokeId) is not { Ended: false } s || c.Points.Count == 0)
                    return false;
                s.LastActivityMs = nowMs;
                if (IsShape(s.Tool))
                {
                    var last = c.Points[^1];
                    if (s.PointList.Count == 1)
                        s.PointList.Add(last);
                    else
                        s.PointList[1] = last;
                    return true;
                }
                foreach (var p in c.Points)
                {
                    if (s.PointList.Count >= AnnotationLimits.MaxPointsPerStroke)
                        break;
                    s.PointList.Add(p);
                }
                if (s.Tool == AnnotationTool.Laser && s.PointList.Count > AnnotationLimits.LaserTrailPoints)
                    s.PointList.RemoveRange(0, s.PointList.Count - AnnotationLimits.LaserTrailPoints);
                return true;
            }
            case AnnotationOp.End:
            {
                if (Find(c.StrokeId) is not { Ended: false } s)
                    return false;
                s.Ended = true;
                s.LastActivityMs = nowMs;
                return true;
            }
            case AnnotationOp.Clear:
                return Clear();
            case AnnotationOp.Undo:
                for (int i = _strokes.Count - 1; i >= 0; i--)
                {
                    if (_strokes[i].Tool == AnnotationTool.Laser)
                        continue;
                    _strokes.RemoveAt(i);
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    /// <summary>Tüm çizgileri siler; bir şey silindiyse true.</summary>
    public bool Clear()
    {
        if (_strokes.Count == 0)
            return false;
        _strokes.Clear();
        return true;
    }

    /// <summary>Sönmüş lazer izlerini siler; bir şey silindiyse true.</summary>
    public bool RemoveExpired(long nowMs) =>
        _strokes.RemoveAll(s => s.Tool == AnnotationTool.Laser && nowMs - s.LastActivityMs >= AnnotationLimits.LaserFadeMs) > 0;

    /// <summary>Tahtada (sönmekte olan) lazer izi var mı — kaplama animasyon zamanlayıcısını yalnızca o zaman çalıştırır.</summary>
    public bool HasLaser => _strokes.Exists(s => s.Tool == AnnotationTool.Laser);

    /// <summary>Çizginin saydamlığı (0..1): lazer son hareketten sonra <see cref="AnnotationLimits.LaserFadeMs"/> içinde solar.</summary>
    public static double Opacity(AnnotationStroke stroke, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(stroke);
        if (stroke.Tool != AnnotationTool.Laser)
            return 1;
        double age = nowMs - stroke.LastActivityMs;
        const double hold = AnnotationLimits.LaserFadeMs / 3.0; // önce bir süre tam görünür, sonra solar
        if (age <= hold)
            return 1;
        return Math.Clamp(1 - (age - hold) / (AnnotationLimits.LaserFadeMs - hold), 0, 1);
    }

    /// <summary>Ok/dikdörtgen/elips: yalnızca başlangıç ve son nokta tutulur.</summary>
    public static bool IsShape(AnnotationTool tool) => tool is AnnotationTool.Arrow or AnnotationTool.Rectangle or AnnotationTool.Ellipse;

    private AnnotationStroke? Find(uint id)
    {
        for (int i = _strokes.Count - 1; i >= 0; i--)
        {
            if (_strokes[i].Id == id)
                return _strokes[i];
        }
        return null;
    }
}
