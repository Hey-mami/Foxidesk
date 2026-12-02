using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FoxiDesk.Desktop.Screenshots;

/// <summary>Düzen raporu bulgusu: tür (clip, trim, overflow, zero, overlap, contrast, token) + öğe yolu + ayrıntı.</summary>
public sealed record LayoutIssue(string Kind, string Path, string Detail);

/// <summary>
/// Düzen öz denetimi (S3-11, ekran görüntüsü modunun parçası): çizilmiş bir pencerenin görsel ağacını gezer ve şunları bulur:
/// <list type="bullet">
/// <item><c>trim</c>/<c>clip</c>: metnin doğal boyu kutusuna sığmıyor (kırpma "…" veya kesilme), satır sarmalı metin kutudan uzun.</item>
/// <item><c>layoutclip</c>: öğe ayrılan alana sığmadı (WPF düzen kırpması; DesiredSize &gt; yuva).</item>
/// <item><c>overflow</c>: öğe pencere sınırlarının dışında.</item>
/// <item><c>zero</c>: görünür olması gereken öğe (metin, denetim, resim) 0 boyutlu.</item>
/// <item><c>overlap</c>: Grid'de farklı hücrelerdeki / yığın panelde kardeş öğeler üst üste biniyor.</item>
/// <item><c>contrast</c>: metin rengi ile çizilmiş zemin arasındaki WCAG oranı eşiğin altında (zemin, PNG'deki baskın renk).</item>
/// <item><c>token</c>: tasarım belirteçleri dışında yazı boyu / düğme yüksekliği / köşe yarıçapı (design.md §3.5–3.7).</item>
/// </list>
/// Pencereyi değiştirmez (yalnızca okur); ağ/disk kullanmaz.
/// </summary>
public static class LayoutReport
{
    // design.md §3.5 (Type.*) + ID alanı 18 + Mono 13. Simge içi küçük metinler 11 (Small).
    private static readonly double[] FontTokens = [11, 12, 13, 14, 15, 17, 18, 20, 22, 24, 26, 32, 40];
    // §3.7: küçük 28, standart 34, büyük 44; başlık düğmeleri 36 (Windows), metin alanı 36, arama 30, ID 44.
    private static readonly double[] ButtonHeights = [28, 30, 32, 34, 36, 40, 44];
    // §3.6: Chip 6, Control 8, Group/Card 10, Sheet 12, sürükleme çerçevesi 14, onay kutusu 5, iç katman 7 (8-1).
    private static readonly double[] RadiusTokens = [0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14];

    public static List<LayoutIssue> Analyze(FrameworkElement root, RenderTargetBitmap? bitmap)
    {
        var issues = new List<LayoutIssue>();
        byte[]? pixels = null;
        int pw = 0, ph = 0;
        if (bitmap != null)
        {
            pw = bitmap.PixelWidth;
            ph = bitmap.PixelHeight;
            pixels = new byte[pw * ph * 4];
            bitmap.CopyPixels(pixels, pw * 4, 0);
        }
        var scale = bitmap == null ? 1.0 : bitmap.DpiX / 96.0;
        Walk(root, root, issues, inScroll: false, inTextBox: false, pixels, pw, ph, scale);
        return issues;
    }

    private static void Walk(DependencyObject node, FrameworkElement root, List<LayoutIssue> issues, bool inScroll, bool inTextBox,
        byte[]? pixels, int pw, int ph, double scale)
    {
        if (node is UIElement { IsVisible: false }) return;
        if (node is FrameworkElement fe && !inTextBox)
        {
            try
            {
                Check(fe, root, issues, inScroll, pixels, pw, ph, scale);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                // Ağaçtan kopmuş/dönüştürülemeyen öğe: rapor dışı.
            }
        }
        var childInScroll = inScroll || node is ScrollContentPresenter;
        var childInTextBox = inTextBox || node is TextBoxBase || node is PasswordBox;
        var n = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < n; i++)
            Walk(VisualTreeHelper.GetChild(node, i), root, issues, childInScroll, childInTextBox, pixels, pw, ph, scale);
    }

    private static void Check(FrameworkElement fe, FrameworkElement root, List<LayoutIssue> issues, bool inScroll,
        byte[]? pixels, int pw, int ph, double scale)
    {
        var w = fe.ActualWidth;
        var h = fe.ActualHeight;
        var meaningful = fe is TextBlock { Text.Length: > 0 } or Control or Image;

        // Sıfır boyut
        // MaxWidth/MaxHeight 0 = bilerek gizlendi (ör. dar araç çubuğunda kalite çipi; görünürlüğü bağlı olduğu için).
        if (meaningful && (w < 1 || h < 1) && fe is not ContentControl { Content: null } && fe.MaxWidth > 0 && fe.MaxHeight > 0)
        {
            issues.Add(new("zero", PathOf(fe), $"{w:0.#}×{h:0.#}"));
            return;
        }
        if (w < 1 || h < 1) return;

        var bounds = fe.TransformToAncestor(root).TransformBounds(new Rect(0, 0, w, h));

        // Pencere dışı
        if (!inScroll && fe != root &&
            (bounds.Left < -0.5 || bounds.Top < -0.5 || bounds.Right > root.ActualWidth + 0.5 || bounds.Bottom > root.ActualHeight + 0.5)
            && meaningful)
        {
            issues.Add(new("overflow", PathOf(fe),
                $"[{bounds.Left:0.#},{bounds.Top:0.#} {bounds.Width:0.#}×{bounds.Height:0.#}] pencere {root.ActualWidth:0.#}×{root.ActualHeight:0.#}"));
        }

        // Düzen kırpması (öğe yuvasına sığmadı)
        if (!inScroll && meaningful && fe.Parent is not ScrollContentPresenter && !fe.ClipToBounds)
        {
            var clip = LayoutInformation.GetLayoutClip(fe);
            if (clip != null && !clip.Bounds.IsEmpty)
            {
                var cb = clip.Bounds;
                if (cb.Width < w - 0.75 || cb.Height < h - 0.75)
                    issues.Add(new("layoutclip", PathOf(fe), $"çizim {w:0.#}×{h:0.#}, görünen {cb.Width:0.#}×{cb.Height:0.#}"));
            }
        }

        switch (fe)
        {
            case TextBlock tb:
                CheckText(tb, issues, bounds, pixels, pw, ph, scale);
                break;
            case Panel p when p is Grid or StackPanel or DockPanel or WrapPanel:
                CheckOverlap(p, issues);
                break;
            case ButtonBase b when b.Template != null && b is not CheckBox && b is not RadioButton && b.Parent is not ComboBox:
                if (!Near(h, ButtonHeights) && !(h >= 44)) issues.Add(new("token", PathOf(fe), $"düğme yüksekliği {h:0.#} (28/34/44 bekleniyor)"));
                break;
            case Border bd:
                var r = bd.CornerRadius;
                foreach (var v in new[] { r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft })
                {
                    var pill = v >= Math.Min(w, h) / 2 - 1;
                    if (!pill && !Near(v, RadiusTokens))
                    {
                        issues.Add(new("token", PathOf(fe), $"köşe yarıçapı {v:0.#}"));
                        break;
                    }
                }
                break;
        }
    }

    // ───────────────────────────── Metin ─────────────────────────────

    private static void CheckText(TextBlock tb, List<LayoutIssue> issues, Rect bounds, byte[]? pixels, int pw, int ph, double scale)
    {
        var text = PlainText(tb);
        if (text.Trim().Length == 0) return;

        if (!Near(tb.FontSize, FontTokens) && !IsLogo(tb)) issues.Add(new("token", PathOf(tb), $"yazı boyu {tb.FontSize:0.##}"));

        var ft = Format(tb, text);
        if (ft != null)
        {
            var availW = tb.ActualWidth - tb.Padding.Left - tb.Padding.Right;
            var availH = tb.ActualHeight - tb.Padding.Top - tb.Padding.Bottom;
            if (tb.TextWrapping == TextWrapping.NoWrap)
            {
                if (ft.Width > availW + 1.0)
                {
                    var kind = tb.TextTrimming == TextTrimming.None ? "clip" : "trim";
                    issues.Add(new(kind, PathOf(tb), $"doğal genişlik {ft.Width:0.#} > {availW:0.#}"));
                }
            }
            else if (availW > 1)
            {
                // +1,5: FormattedText ile TextBlock ölçümü arasındaki alt piksel farkı, tek satırlık metni yapay olarak sarmasın.
                ft.MaxTextWidth = availW + 1.5;
                if (ft.Height > availH + 1.5)
                    issues.Add(new(tb.TextTrimming == TextTrimming.None ? "clip" : "trim", PathOf(tb),
                        $"sarmalı metin yüksekliği {ft.Height:0.#} > {availH:0.#}"));
            }
        }

        if (pixels != null) CheckContrast(tb, issues, bounds, pixels, pw, ph, scale);
    }

    private static string PlainText(TextBlock tb)
    {
        if (tb.Inlines.Count == 0) return tb.Text ?? "";
        var sb = new StringBuilder();
        foreach (var i in tb.Inlines) AppendInline(i, sb);
        return sb.ToString();
    }

    private static void AppendInline(Inline i, StringBuilder sb)
    {
        switch (i)
        {
            case Run r:
                sb.Append(r.Text);
                break;
            case LineBreak:
                sb.Append('\n');
                break;
            case Span s:
                foreach (var c in s.Inlines) AppendInline(c, sb);
                break;
        }
    }

    private static FormattedText? Format(TextBlock tb, string text)
    {
        var dpi = VisualTreeHelper.GetDpi(tb).PixelsPerDip;
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, tb.FlowDirection,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, null,
            TextOptions.GetTextFormattingMode(tb), dpi);
        if (!double.IsNaN(tb.LineHeight) && tb.LineHeight > 0) ft.LineHeight = tb.LineHeight;
        if (tb.Inlines.Count > 0)
        {
            var pos = 0;
            foreach (var i in tb.Inlines) ApplyInline(i, ft, ref pos);
        }
        return ft;
    }

    private static void ApplyInline(Inline i, FormattedText ft, ref int pos)
    {
        switch (i)
        {
            case Run r:
                var len = r.Text?.Length ?? 0;
                if (len > 0)
                {
                    ft.SetFontWeight(r.FontWeight, pos, len);
                    ft.SetFontSize(r.FontSize, pos, len);
                    ft.SetFontFamily(r.FontFamily, pos, len);
                }
                pos += len;
                break;
            case LineBreak:
                pos += 1;
                break;
            case Span s:
                foreach (var c in s.Inlines) ApplyInline(c, ft, ref pos);
                break;
        }
    }

    // ───────────────────────────── Karşıtlık ─────────────────────────────

    private static void CheckContrast(TextBlock tb, List<LayoutIssue> issues, Rect b, byte[] pixels, int pw, int ph, double scale)
    {
        if (tb.Foreground is not SolidColorBrush fgBrush) return;
        if (IsLogo(tb)) return; // logo/marka işareti WCAG 1.4.3 dışında (marka turuncusu üzerinde beyaz harf)
        var bg = DominantColor(pixels, pw, ph, b, scale);
        if (bg == null) return;
        var opacity = fgBrush.Opacity;
        for (DependencyObject? p = tb; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is UIElement u) opacity *= u.Opacity;
        var fg = fgBrush.Color;
        var a = fg.A / 255.0 * opacity;
        var eff = Color.FromRgb(Blend(fg.R, bg.Value.R, a), Blend(fg.G, bg.Value.G, a), Blend(fg.B, bg.Value.B, a));
        var ratio = Ratio(eff, bg.Value);
        var bold = tb.FontWeight.ToOpenTypeWeight() >= 600;
        var large = tb.FontSize >= 24 || (bold && tb.FontSize >= 18.66);
        var need = large ? 3.0 : 4.5;
        if (ratio + 0.005 >= need) return;
        var disabled = !tb.IsEnabled;
        issues.Add(new(disabled ? "contrast-disabled" : "contrast", PathOf(tb),
            $"{ratio:0.00}:1 < {need:0.#} (metin {Hex(eff)} zemin {Hex(bg.Value)}{(opacity < 0.999 ? $", opaklık {opacity:0.##}" : "")})"));
    }

    private static bool IsLogo(TextBlock tb)
    {
        if (Application.Current?.TryFindResource("Brush.Logo") is not SolidColorBrush logo) return false;
        for (var p = VisualTreeHelper.GetParent(tb); p != null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is Border { Background: SolidColorBrush bg }) return bg.Color == logo.Color;
        }
        return false;
    }

    private static byte Blend(byte f, byte b, double a) => (byte)Math.Round(f * a + b * (1 - a));

    /// <summary>Metin kutusundaki en sık renk (glif pikselleri azınlıktadır) = metnin gerçekten çizildiği zemin.</summary>
    private static Color? DominantColor(byte[] px, int pw, int ph, Rect b, double scale)
    {
        var x0 = Math.Max(0, (int)Math.Floor(b.Left * scale));
        var y0 = Math.Max(0, (int)Math.Floor(b.Top * scale));
        var x1 = Math.Min(pw, (int)Math.Ceiling(b.Right * scale));
        var y1 = Math.Min(ph, (int)Math.Ceiling(b.Bottom * scale));
        if (x1 <= x0 || y1 <= y0) return null;
        var counts = new Dictionary<int, int>();
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = (y * pw + x) * 4;
                var key = (px[i + 2] << 16) | (px[i + 1] << 8) | px[i]; // Pbgra32 (zemin opak çizildi)
                counts[key] = counts.TryGetValue(key, out var c) ? c + 1 : 1;
            }
        }
        var best = counts.MaxBy(kv => kv.Value).Key;
        return Color.FromRgb((byte)(best >> 16), (byte)(best >> 8), (byte)best);
    }

    public static double Ratio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);

    private static double Lin(byte v)
    {
        var s = v / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // ───────────────────────────── Üst üste binme ─────────────────────────────

    private static void CheckOverlap(Panel p, List<LayoutIssue> issues)
    {
        var kids = new List<(FrameworkElement El, Rect R)>();
        foreach (UIElement c in p.Children)
        {
            if (c is not FrameworkElement f || !f.IsVisible || f.ActualWidth < 1 || f.ActualHeight < 1) continue;
            if (f.Opacity < 0.01) continue;
            kids.Add((f, f.TransformToAncestor(p).TransformBounds(new Rect(0, 0, f.ActualWidth, f.ActualHeight))));
        }
        for (var i = 0; i < kids.Count; i++)
        {
            for (var j = i + 1; j < kids.Count; j++)
            {
                if (p is Grid && SameCellRange(kids[i].El, kids[j].El)) continue;
                var x = Rect.Intersect(kids[i].R, kids[j].R);
                if (x.IsEmpty || x.Width <= 1 || x.Height <= 1) continue;
                issues.Add(new("overlap", PathOf(p),
                    $"{Short(kids[i].El)} ∩ {Short(kids[j].El)} = {x.Width:0.#}×{x.Height:0.#}"));
            }
        }
    }

    private static bool SameCellRange(FrameworkElement a, FrameworkElement b)
    {
        static (int r0, int r1, int c0, int c1) Cells(FrameworkElement e)
        {
            var r = Grid.GetRow(e);
            var c = Grid.GetColumn(e);
            return (r, r + Grid.GetRowSpan(e) - 1, c, c + Grid.GetColumnSpan(e) - 1);
        }
        var x = Cells(a);
        var y = Cells(b);
        // Hücre aralıkları kesişiyorsa katmanlama bilinçlidir (ör. zemin + içerik, katman + sheet).
        return x.r0 <= y.r1 && y.r0 <= x.r1 && x.c0 <= y.c1 && y.c0 <= x.c1;
    }

    // ───────────────────────────── Yardımcılar ─────────────────────────────

    private static bool Near(double v, double[] set) => set.Any(s => Math.Abs(s - v) < 0.6);

    private static string Short(FrameworkElement e)
    {
        var name = e.GetType().Name;
        if (!string.IsNullOrEmpty(e.Name)) name += "#" + e.Name;
        if (e is TextBlock tb)
        {
            var t = PlainText(tb).Replace('\n', ' ');
            name += $"'{(t.Length > 28 ? t[..28] + "…" : t)}'";
        }
        else if (e is ContentControl { Content: string s })
        {
            name += $"'{(s.Length > 28 ? s[..28] + "…" : s)}'";
        }
        return name;
    }

    /// <summary>Kısa yol: en yakın adlandırılmış ata (veya 3 tür adı) &gt; öğe.</summary>
    private static string PathOf(FrameworkElement e)
    {
        var parts = new List<string> { Short(e) };
        var hops = 0;
        for (var p = VisualTreeHelper.GetParent(e); p != null && hops < 6; p = VisualTreeHelper.GetParent(p))
        {
            if (p is not FrameworkElement f) continue;
            if (!string.IsNullOrEmpty(f.Name))
            {
                parts.Add(f.GetType().Name + "#" + f.Name);
                break;
            }
            if (f is UserControl or Window || f.TemplatedParent == null && hops < 2)
                parts.Add(f.GetType().Name);
            if (f is UserControl or Window) break;
            hops++;
        }
        parts.Reverse();
        return string.Join(" > ", parts);
    }

    /// <summary>Raporu metin olarak yazar (ekran adı başlığıyla; bulgu yoksa "temiz").</summary>
    public static void Write(TextWriter w, string screen, IReadOnlyList<LayoutIssue> issues)
    {
        if (issues.Count == 0)
        {
            w.WriteLine($"LAYOUT {screen}: temiz");
            return;
        }
        w.WriteLine($"LAYOUT {screen}: {issues.Count} bulgu");
        foreach (var i in issues.Distinct())
            w.WriteLine($"  [{i.Kind}] {i.Path} :: {i.Detail}");
    }
}
