using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using FoxiDesk.Core;
using Forms = System.Windows.Forms;

namespace FoxiDesk.Desktop.Services;

/// <summary>Uygulama simgesi: marka turuncusu yuvarlak kare + ürün adının baş harfi (vurgudan bağımsız, §3.1). Süreç ömrü boyunca.</summary>
public static class AppIcons
{
    private static Icon? _normal;
    private static Icon? _session;
    private static BitmapSource? _window;

    public static Icon Normal => _normal ??= Draw(sessionDot: false);

    /// <summary>Oturumda: kırmızı noktalı simge (§5.4).</summary>
    public static Icon Session => _session ??= Draw(sessionDot: true);

    public static BitmapSource Window => _window ??= CreateWindowIcon();

    private static BitmapSource CreateWindowIcon()
    {
        var src = Imaging.CreateBitmapSourceFromHIcon(Normal.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }

    private static Color Brand(string name, Color fallback)
    {
        try
        {
            return ColorTranslator.FromHtml(FoxiDesk.Core.Brand.Color(name));
        }
        catch (Exception e) when (e is ArgumentException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return fallback;
        }
    }

    private static Icon Draw(bool sessionDot)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            const int r = 8;
            path.AddArc(1, 1, r * 2, r * 2, 180, 90);
            path.AddArc(size - 1 - r * 2, 1, r * 2, r * 2, 270, 90);
            path.AddArc(size - 1 - r * 2, size - 1 - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(1, size - 1 - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using var bg = new SolidBrush(Brand("primary", Color.FromArgb(0xE8, 0x64, 0x1B)));
            g.FillPath(bg, path);
            using var font = new Font("Segoe UI", 15, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var fg = new SolidBrush(Color.White);
            var product = FoxiDesk.Core.Brand.ProductName;
            var letter = product.Length > 0 ? product[..1] : "?";
            var m = g.MeasureString(letter, font);
            g.DrawString(letter, font, fg, (size - m.Width) / 2, (size - m.Height) / 2);
            if (sessionDot)
            {
                using var ring = new SolidBrush(Color.White);
                using var dot = new SolidBrush(Brand("danger", Color.FromArgb(0xD1, 0x24, 0x2F)));
                g.FillEllipse(ring, 18, 18, 14, 14);
                g.FillEllipse(dot, 20, 20, 10, 10);
            }
        }
        // Tutamaç süreç ömrü boyunca bilerek açık tutulur (iki simge).
        return Icon.FromHandle(bmp.GetHicon());
    }
}

/// <summary>
/// Bildirim alanı simgesi (WPF'te yok → WinForms NotifyIcon). Oturum sürerken görünür (§8 kural 8):
/// sağ tık "Bağlantıyı kes", "… penceresini göster"; oturum başı bildirimi; gelen dosya bildirimi.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private static readonly List<TrayIcon> Live = [];
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private int _disposed;

    /// <summary>Açık simgeleri kaldırır (çıkış, işlenmemiş hata): bildirim alanında hayalet simge kalmaz. Her iş parçacığından çağrılabilir.</summary>
    public static void DisposeAll()
    {
        TrayIcon[] all;
        lock (Live) all = [.. Live];
        foreach (var t in all)
        {
            try
            {
                t.Dispose();
            }
            catch (Exception)
            {
                // Çıkışta en iyi çaba.
            }
        }
    }

    public TrayIcon(string tooltip, Action disconnect, Action showMain)
    {
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Bağlantıyı kes", null, (_, _) => disconnect());
        _menu.Items.Add($"{Brand.ProductName} penceresini göster", null, (_, _) => showMain());
        _icon = new Forms.NotifyIcon
        {
            Icon = AppIcons.Session,
            Text = tooltip.Length > 60 ? tooltip[..60] : tooltip,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => showMain();
        lock (Live) Live.Add(this);
    }

    /// <summary>S5-4: ipucu metnini günceller ("2 kişi bağlı"); menüdeki "Bağlantıyı kes" hepsini keser.</summary>
    public void SetText(string tooltip, bool multiple)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _icon.Text = tooltip.Length > 60 ? tooltip[..60] : tooltip;
        if (_menu.Items.Count > 0)
            _menu.Items[0].Text = multiple ? "Hepsini kes" : "Bağlantıyı kes";
    }

    public void Balloon(string text, bool warning) =>
        _icon.ShowBalloonTip(5000, Brand.ProductName, text, warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        lock (Live) Live.Remove(this);
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
