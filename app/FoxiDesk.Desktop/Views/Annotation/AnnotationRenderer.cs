using System.Windows;
using System.Windows.Media;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Views.Annotation;

/// <summary>
/// S5-1: çizimleri çizer (viewer'daki anlık önizleme ve host'taki kaplama aynı kodu kullanır). Koordinatlar normalize
/// (0..65535) gelir ve verilen alana ölçeklenir. Yalnızca yarı saydam ÇİZGİ çizilir — dolgu yoktur: kaplama hiçbir zaman
/// ekranı örten bir "gizlilik perdesi" olarak kullanılamaz (PLAN §5).
/// <para>S6-0: tüm çizgiler TEK katmanda (grup) opak çizilir ve katman bir kez <see cref="GroupOpacity"/> ile basılır.
/// Böylece üst üste binen yüzlerce çizgi (lazer dahil) hiçbir noktada altındaki ekranı bu orandan fazla örtemez.</para>
/// </summary>
internal static class AnnotationRenderer
{
    /// <summary>Katman içindeki çizgi saydamlığı (katmanın kendisi <see cref="GroupOpacity"/> ile basılır).</summary>
    public const double StrokeAlpha = 1.0;

    /// <summary>Tüm çizim katmanının tek saydamlığı (≤ 0,5): altındaki ekran her zaman en az yarı görünür kalır.</summary>
    public const double GroupOpacity = AnnotationLimits.MaxOverlayOpacity;

    /// <summary>Renk paleti (renk numarası 0..7, protokolde <c>color</c>).</summary>
    public static readonly Color[] Palette =
    [
        Color.FromRgb(0xFF, 0x3B, 0x30), // kırmızı
        Color.FromRgb(0xFF, 0x95, 0x00), // turuncu
        Color.FromRgb(0xFF, 0xCC, 0x00), // sarı
        Color.FromRgb(0x34, 0xC7, 0x59), // yeşil
        Color.FromRgb(0x00, 0x7A, 0xFF), // mavi
        Color.FromRgb(0xAF, 0x52, 0xDE), // mor
        Color.FromRgb(0xFF, 0xFF, 0xFF), // beyaz
        Color.FromRgb(0x1C, 0x1C, 0x1E), // siyah
    ];

    public static readonly string[] ColorNames = ["Kırmızı", "Turuncu", "Sarı", "Yeşil", "Mavi", "Mor", "Beyaz", "Siyah"];

    public static Color ColorOf(byte index) => Palette[Math.Min(index, (byte)(Palette.Length - 1))];

    /// <summary>Normalize noktayı <paramref name="size"/> alanına çevirir.</summary>
    public static Point Map(AnnotationPoint p, Size size) => new(p.X / 65535.0 * size.Width, p.Y / 65535.0 * size.Height);

    /// <summary>
    /// Tüm çizgileri çizer. <paramref name="pixelScale"/>: bir uzak ekran pikselinin bu alandaki DIP karşılığı
    /// (çizgi kalınlığı uzak piksel cinsindendir; küçültülmüş görüntüde de orantılı görünsün).
    /// </summary>
    /// <summary>Hata avı 2: birden fazla oturum tahtasının çizgilerini tek listede (tek grup katmanında çizilsin diye).</summary>
    public static IReadOnlyList<AnnotationStroke> Combine(IReadOnlyList<AnnotationBoard> boards) => boards.Count switch
    {
        0 => [],
        1 => boards[0].Strokes,
        _ => boards.SelectMany(b => b.Strokes).ToList(),
    };

    public static void Draw(DrawingContext dc, IReadOnlyList<AnnotationStroke> strokes, Size size, double pixelScale, long nowMs)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        BeginLayer(dc);
        foreach (var s in strokes)
        {
            var opacity = AnnotationBoard.Opacity(s, nowMs);
            if (opacity <= 0 || s.Points.Count == 0) continue;
            DrawStroke(dc, s.Tool, s.Color, s.Width, s.Points, size, pixelScale, opacity);
        }
        dc.Pop();
    }

    /// <summary>
    /// Grup katmanını açar: bundan sonra çizilen her şey tek yüzeyde birleşir ve <see cref="GroupOpacity"/> ile BİR KEZ
    /// basılır (WPF grup saydamlığı; çizgiler birbirinin üstünde yığılıp koyulaşmaz). <c>dc.Pop()</c> ile kapatılmalı.
    /// </summary>
    public static void BeginLayer(DrawingContext dc) => dc.PushOpacity(GroupOpacity);

    private static Pen MakePen(Color c, double thickness, double opacity)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * StrokeAlpha * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B));
        brush.Freeze();
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    /// <summary>Tek çizgi; <see cref="BeginLayer"/> içinde çağrılmalı (viewer'ın yerel önizlemesi de kullanır).</summary>
    public static void DrawStroke(DrawingContext dc, AnnotationTool tool, byte colorIndex, byte width, IReadOnlyList<AnnotationPoint> pts,
                                  Size size, double pixelScale, double opacity)
    {
        if (pts.Count == 0 || opacity <= 0) return;
        var color = ColorOf(colorIndex);
        width = Math.Clamp(width, AnnotationLimits.MinWidth, AnnotationLimits.MaxWidth); // S6-0: savunma
        var thickness = Math.Max(1, width * Math.Max(0.25, pixelScale));
        switch (tool)
        {
            case AnnotationTool.Pen:
                DrawPolyline(dc, pts, size, MakePen(color, thickness, opacity));
                break;
            case AnnotationTool.Laser:
                DrawLaser(dc, pts, size, color, Math.Max(3, thickness), opacity);
                break;
            case AnnotationTool.Arrow:
            {
                var a = Map(pts[0], size);
                var b = Map(pts[^1], size);
                var pen = MakePen(color, thickness, opacity);
                dc.DrawLine(pen, a, b);
                var v = a - b;
                if (v.Length < 1) break;
                v.Normalize();
                var head = Math.Max(10, thickness * 4);
                var left = b + Rotate(v, 28) * head;
                var right = b + Rotate(v, -28) * head;
                dc.DrawLine(pen, b, left);
                dc.DrawLine(pen, b, right);
                break;
            }
            case AnnotationTool.Rectangle:
                dc.DrawRectangle(null, MakePen(color, thickness, opacity), new Rect(Map(pts[0], size), Map(pts[^1], size)));
                break;
            case AnnotationTool.Ellipse:
            {
                var r = new Rect(Map(pts[0], size), Map(pts[^1], size));
                dc.DrawEllipse(null, MakePen(color, thickness, opacity), new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
                break;
            }
        }
    }

    private static Vector Rotate(Vector v, double degrees)
    {
        var rad = degrees * Math.PI / 180;
        var (sin, cos) = Math.SinCos(rad);
        return new Vector(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    private static void DrawPolyline(DrawingContext dc, IReadOnlyList<AnnotationPoint> pts, Size size, Pen pen)
    {
        if (pts.Count == 1)
        {
            var p = Map(pts[0], size);
            dc.DrawEllipse(pen.Brush, null, p, pen.Thickness / 2, pen.Thickness / 2);
            return;
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(Map(pts[0], size), false, false);
            for (var i = 1; i < pts.Count; i++) ctx.LineTo(Map(pts[i], size), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    /// <summary>Lazer: incelerek kaybolan iz + uçta parlak nokta.</summary>
    private static void DrawLaser(DrawingContext dc, IReadOnlyList<AnnotationPoint> pts, Size size, Color color, double thickness, double opacity)
    {
        var n = pts.Count;
        for (var i = 1; i < n; i++)
        {
            var t = (double)i / n; // eski → yeni
            dc.DrawLine(MakePen(color, thickness * (0.3 + 0.7 * t), opacity * t), Map(pts[i - 1], size), Map(pts[i], size));
        }
        var tip = Map(pts[^1], size);
        var glow = new SolidColorBrush(Color.FromArgb((byte)(90 * opacity), color.R, color.G, color.B));
        glow.Freeze();
        dc.DrawEllipse(glow, null, tip, thickness * 2.2, thickness * 2.2);
        var core = new SolidColorBrush(Color.FromArgb((byte)(255 * StrokeAlpha * opacity), color.R, color.G, color.B));
        core.Freeze();
        dc.DrawEllipse(core, null, tip, thickness * 0.9, thickness * 0.9);
    }
}
