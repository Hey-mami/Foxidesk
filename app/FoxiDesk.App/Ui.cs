using System.Drawing.Drawing2D;
using System.Text;
using FoxiDesk.Core;

namespace FoxiDesk.App;

/// <summary>Marka renkleri, yazı tipleri ve küçük biçimlendirme yardımcıları.</summary>
internal static class Ui
{
    public static readonly Color Primary = FromBrand("primary", Color.DarkOrange);
    public static readonly Color Dark = FromBrand("dark", Color.FromArgb(0x1F, 0x23, 0x28));
    public static readonly Color Light = FromBrand("light", Color.White);
    public static readonly Color Danger = FromBrand("danger", Color.Firebrick);

    public static string Product => Brand.ProductName;

    private static Color FromBrand(string name, Color fallback)
    {
        try
        {
            return ColorTranslator.FromHtml(Brand.Color(name));
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Family, float Size, FontStyle Style), Font> Fonts = new();

    /// <summary>
    /// Paylaşılan (önbellekli) yazı tipi. Süreç ömrü boyunca yaşar; çağıran DISPOSE ETMEMELİDİR.
    /// Denetimler atanan yazı tipini dispose etmez; her çağrıda yeni Font üretmek GDI nesnesi sızdırıyordu.
    /// </summary>
    public static Font Font(float size, FontStyle style = FontStyle.Regular) =>
        Fonts.GetOrAdd(("Segoe UI", size, style), k => new Font(k.Family, k.Size, k.Style, GraphicsUnit.Point));

    /// <summary>Paylaşılan eş aralıklı yazı tipi (parmak izleri vb.). Dispose edilmez.</summary>
    public static Font MonoFont(float size) =>
        Fonts.GetOrAdd((FontFamily.GenericMonospace.Name, size, FontStyle.Regular),
            k => new Font(FontFamily.GenericMonospace, k.Size, k.Style, GraphicsUnit.Point));

    /// <summary>
    /// Karşı tarafın görünen adı; ad paylaşılmadıysa null. Core boş adı "?" olarak temizler (W-6: host'un varsayılan adı boş).
    /// </summary>
    public static string? PeerNameOrNull(string? name)
    {
        var n = name?.Trim();
        return string.IsNullOrEmpty(n) || n == "?" ? null : n;
    }

    /// <summary>
    /// ToolStrip öğeleri (UseMnemonic özelliği yok) için: karşı tarafın metnindeki '&amp;' kısayol öneki sayılmasın (W-5).
    /// Label/Button/LinkLabel'da bunun yerine <c>UseMnemonic = false</c> kullanılır.
    /// </summary>
    public static string EscapeMnemonic(string s) => s.Replace("&", "&&", StringComparison.Ordinal);

    /// <summary>"482913075" → "482 913 075".</summary>
    public static string FormatId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "— — —";
        var digits = new string(id.Where(char.IsAsciiDigit).ToArray());
        var sb = new StringBuilder();
        for (var i = 0; i < digits.Length; i++)
        {
            if (i > 0 && i % 3 == 0) sb.Append(' ');
            sb.Append(digits[i]);
        }
        return sb.ToString();
    }

    /// <summary>Kullanıcı girişinden 9 haneli ID çıkarır (boşluk/tire yok sayılır). Geçersizse null.</summary>
    public static string? ParseId(string input)
    {
        var digits = new string(input.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        return digits.Length == 9 && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    /// <summary>Parmak izinin kısa, okunur hâli: "ab12 cd34 ef56 7890 …".</summary>
    public static string ShortFingerprint(string hex)
    {
        if (string.IsNullOrEmpty(hex)) return "?";
        var take = hex[..Math.Min(16, hex.Length)];
        var sb = new StringBuilder();
        for (var i = 0; i < take.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(' ');
            sb.Append(take[i]);
        }
        if (hex.Length > 16) sb.Append(" …");
        return sb.ToString();
    }

    /// <summary>Tam parmak izi, 4'lü gruplar halinde.</summary>
    public static string GroupedFingerprint(string hex)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < hex.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(i % 32 == 0 ? Environment.NewLine : " ");
            sb.Append(hex[i]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Relay hata kodunun (<see cref="FoxiDesk.Core.Net.RelayException.Code"/>) kullanıcı metni. Viewer bağlantı
    /// penceresi ve ana penceredeki host durumu aynı metinleri kullanır. <paramref name="hostSide"/>: host'un kendi
    /// kaydı (karşı cihaz yok; "timeout" yalnızca relay'i anlatır).
    /// </summary>
    public static string RelayMessage(string code, bool hostSide = false) => code switch
    {
        "offline" => "Cihaz çevrimiçi değil.",
        "rate_limited" => "Çok fazla deneme yapıldı. Lütfen biraz bekleyip tekrar deneyin.",
        "timeout" => hostSide
            ? "Relay sunucusu zamanında yanıt vermedi."
            : "Relay sunucusu veya karşı cihaz zamanında yanıt vermedi.",
        "pin" => "Relay sunucusunun kimliği doğrulanamadı. Ayarlardaki relay pinini kontrol edin.",
        "busy" => "Cihaz şu anda meşgul. Daha sonra tekrar deneyin.",
        "version" => "Relay sunucusunun sürümü uyumsuz. Uygulamayı güncelleyin.",
        "bad_request" => "Relay sunucusu isteği reddetti.",
        "unreachable" => "Relay sunucusuna ulaşılamadı. Relay'in çalıştığını, adresi/portu ve güvenlik duvarını kontrol edin.",
        "io" => "Relay sunucusuyla bağlantı kurulamadı veya koptu. Relay adresini ve portunu kontrol edin.",
        "tls" => "Karşı cihazla güvenli bağlantı kurulamadı.",
        "protocol" => "Karşı cihaz beklenmeyen veri gönderdi.",
        "error" => "Relay sunucusuna bağlanırken beklenmeyen bir hata oluştu (ayrıntı: app.log).",
        _ => $"Bağlantı hatası ({code}).",
    };

    /// <summary>
    /// Yerel ağ modu metinleri: host dinleyici/keşif kodları (<see cref="FoxiDesk.Core.Net.LanErrorCodes"/>) ve viewer'ın
    /// doğrudan bağlantı hataları (<see cref="FoxiDesk.Core.Net.RelayException.Code"/>; relay'den söz edilmez).
    /// </summary>
    public static string LanMessage(string code) => code switch
    {
        "lan_port_in_use" => $"Bağlantı portu (45000–45009) başka bir program tarafından kullanılıyor. Diğer {Product} pencerelerini kapatıp tekrar deneyin.",
        "lan_listen" => "Yerel ağda bağlantı kabul etme başlatılamadı (ayrıntı: app.log).",
        "lan_discovery_port_in_use" => "Ağdaki cihazlar otomatik bulunamayabilir (UDP 45100 başka programda). Karşı bilgisayarın IP adresini yazarak bağlanabilirsiniz.",
        "lan_discovery_blocked" => "Ağdaki cihazlar aranamıyor (ağ veya güvenlik duvarı engelliyor). Karşı bilgisayarın IP adresini yazarak bağlanabilirsiniz.",
        "unreachable" => "Cihaza ulaşılamadı. İki bilgisayarın aynı ağda olduğunu ve karşı tarafta güvenlik duvarının izin verdiğini kontrol edin.",
        "timeout" => "Karşı cihaz zamanında yanıt vermedi.",
        "io" => "Bağlantı kurulamadı veya koptu. Karşı cihaz meşgul olabilir; biraz sonra tekrar deneyin.",
        "bad_request" => "Geçersiz ID.",
        _ => RelayMessage(code),
    };

    public static string FormatDuration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    private static Icon? _appIcon;

    /// <summary>Marka renginde basit uygulama simgesi (ürün adının baş harfi). Süreç ömrü boyunca tek örnek.</summary>
    public static Icon AppIcon
    {
        get
        {
            if (_appIcon != null) return _appIcon;
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using var bg = new SolidBrush(Primary);
                g.FillEllipse(bg, 1, 1, 30, 30);
                var f = Font(14, FontStyle.Bold); // paylaşılan, dispose edilmez
                using var fg = new SolidBrush(Light);
                var letter = Product.Length > 0 ? Product[..1] : "?";
                var size = g.MeasureString(letter, f);
                g.DrawString(letter, f, fg, (32 - size.Width) / 2, (32 - size.Height) / 2);
            }
            // Tutamaç süreç ömrü boyunca bilerek açık tutulur (tek simge).
            _appIcon = System.Drawing.Icon.FromHandle(bmp.GetHicon());
            return _appIcon;
        }
    }

    /// <summary>BeginInvoke; form kapanmışsa sessizce yok sayar.</summary>
    public static void Post(Control c, Action a)
    {
        try
        {
            if (c.IsDisposed || !c.IsHandleCreated) return;
            c.BeginInvoke(a);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            // Pencere kapanıyor.
        }
    }
}
