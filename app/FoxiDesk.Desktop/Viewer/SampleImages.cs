using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>Örnek kip için üretilmiş görüntüler (ağ yok, dosya yok): sahte uzak masaüstü ve ok imleci.</summary>
internal static class SampleImages
{
    private static readonly Typeface Ui = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface UiBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>1920×1080 örnek masaüstü: arka plan, bir tablo penceresi (maket 6a), görev çubuğu.</summary>
    public static BitmapSource CreateDesktop()
    {
        const int w = 1920, h = 1080;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new LinearGradientBrush(Color.FromRgb(0x1D, 0x4E, 0x89), Color.FromRgb(0x5B, 0x8F, 0xC7), 35);
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            var glow = new RadialGradientBrush(Color.FromArgb(0x80, 0x9F, 0xC9, 0xF0), Color.FromArgb(0, 0x9F, 0xC9, 0xF0));
            dc.DrawEllipse(glow, null, new Point(1500, 380), 700, 520);

            // Masaüstü simgeleri
            for (var i = 0; i < 4; i++)
            {
                var r = new Rect(28, 28 + i * 104, 56, 56);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xCC, 0xF3, 0xF3, 0xF3)), null, r, 8, 8);
                Text(dc, i switch { 0 => "Bu bilgisayar", 1 => "Belgeler", 2 => "Geri Dönüşüm", _ => "Muhasebe" }, 12, Brushes.White, 56 - 40 + 0, 90 + i * 104, false, 80);
            }

            // Tablo penceresi
            var win = new Rect(180, 90, 1240, 720);
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 8), win);
            dc.DrawRectangle(Brushes.White, null, win);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x21, 0x73, 0x46)), null, new Rect(win.X, win.Y, win.Width, 40));
            Text(dc, "Muhasebe_Kasım.xlsx — Excel", 15, Brushes.White, win.X + 16, win.Y + 10, false);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, new Rect(win.X, win.Y + 40, win.Width, 96));
            string[] tabs = ["Dosya", "Giriş", "Ekle", "Sayfa Düzeni", "Formüller", "Veri", "Gözden Geçir", "Görünüm"];
            for (var i = 0; i < tabs.Length; i++)
                Text(dc, tabs[i], 13, new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)), win.X + 16 + i * 110, win.Y + 50, i == 1);
            for (var i = 0; i < 14; i++)
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xDD, 0xE3, 0xE8)), null, new Rect(win.X + 16 + i * 64, win.Y + 82, 52, 42), 4, 4);

            // Hücre ızgarası
            var gx = win.X;
            var gy = win.Y + 136;
            double[] cols = [48, 170, 220, 150, 160, 150, 170];
            string[] heads = ["", "A", "B", "C", "D", "E", "F"];
            string[][] rows =
            [
                ["1", "Fatura No", "Firma", "Tarih", "Tutar (₺)", "KDV", "Durum"],
                ["2", "2026-1182", "Kaya Gıda", "03.11.2026", "12.450,00", "2.490,00", "Ödendi"],
                ["3", "2026-1183", "Demir Yapı", "05.11.2026", "8.900,00", "1.780,00", "Bekliyor"],
                ["4", "2026-1184", "Öz Tekstil", "09.11.2026", "#DEĞER!", "", "Hata"],
                ["5", "2026-1185", "Ak Lojistik", "12.11.2026", "4.320,00", "864,00", "Ödendi"],
                ["6", "2026-1186", "Yıldız Mobilya", "15.11.2026", "21.780,00", "4.356,00", "Bekliyor"],
                ["7", "2026-1187", "Ece Kırtasiye", "18.11.2026", "1.150,00", "230,00", "Ödendi"],
            ];
            var grid = new Pen(new SolidColorBrush(Color.FromRgb(0xD4, 0xD4, 0xD4)), 1);
            var headBg = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));
            var hl = new SolidColorBrush(Color.FromRgb(0xFF, 0xE8, 0xE0));
            const double rh = 30;
            for (var r = -1; r < 18; r++)
            {
                double x = gx;
                for (var c = 0; c < cols.Length; c++)
                {
                    var cell = new Rect(x, gy + (r + 1) * rh, cols[c], rh);
                    Brush? fill = r < 0 || c == 0 ? headBg : r == 3 ? hl : null;
                    dc.DrawRectangle(fill, grid, cell);
                    var text = r < 0 ? heads[c] : r < rows.Length ? rows[r][c] : c == 0 ? (r + 1).ToString(CultureInfo.InvariantCulture) : "";
                    if (text.Length > 0)
                        Text(dc, text, 13, text == "#DEĞER!" ? Brushes.Firebrick : Brushes.Black, cell.X + 8, cell.Y + 6, r == 0 || r < 0);
                    x += cols[c];
                }
            }
            // Seçili hücre
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0x21, 0x73, 0x46)), 2),
                             new Rect(gx + cols[0] + cols[1] + cols[2] + cols[3], gy + 4 * rh + rh, cols[4], rh));

            // Görev çubuğu
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xF0, 0x20, 0x24, 0x2A)), null, new Rect(0, h - 48, w, 48));
            for (var i = 0; i < 6; i++)
            {
                var r = new Rect(w / 2 - 170 + i * 56, h - 42, 36, 36);
                dc.DrawRoundedRectangle(new SolidColorBrush(i == 0 ? Color.FromRgb(0x4C, 0xC2, 0xFF) : Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), null, r, 6, 6);
            }
            Text(dc, "14:32", 13, Brushes.White, w - 90, h - 40, false);
            Text(dc, "01.12.2026", 12, Brushes.White, w - 98, h - 22, false);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static void Text(DrawingContext dc, string s, double size, Brush brush, double x, double y, bool bold, double maxWidth = 0)
    {
        var ft = new FormattedText(s, CultureInfo.GetCultureInfo("tr-TR"), FlowDirection.LeftToRight, bold ? UiBold : Ui, size, brush, 1.0);
        if (maxWidth > 0)
        {
            ft.MaxTextWidth = maxWidth;
            ft.TextAlignment = TextAlignment.Center;
        }
        dc.DrawText(ft, new Point(x, y));
    }

    /// <summary>Klasik ok imleci (BGRA, ön çarpımsız), sıcak nokta sol üst.</summary>
    public static CursorShape CreateArrowCursor()
    {
        const int cw = 20, ch = 28;
        var geo = Geometry.Parse("M 1,1 L 1,22 L 6,17 L 10,26 L 13,25 L 9,16 L 16,16 Z");
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.2) { LineJoin = PenLineJoin.Round }, geo);
        var rtb = new RenderTargetBitmap(cw, ch, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var conv = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
        var px = new byte[cw * ch * 4];
        conv.CopyPixels(px, cw * 4, 0);
        return new CursorShape(cw, ch, 1, 1, px);
    }
}
