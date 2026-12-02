using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using FoxiDesk.Core;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Services;

/// <summary>Kullanıcı metni (başlık + gövde) — design.md §6.1 ErrorText.</summary>
public sealed record ErrorText(string Title, string Body);

/// <summary>Biçimlendirme ve kullanıcı metinleri (WinForms <c>Ui</c> sınıfının karşılığı; design.md v2 §2, §6).</summary>
public static partial class UiText
{
    public static string Product => Brand.ProductName;

    /// <summary>Karşı tarafın görünen adı; ad paylaşılmadıysa null. Core boş adı "?" olarak temizler (W-6).</summary>
    public static string? PeerNameOrNull(string? name)
    {
        var n = name?.Trim();
        return string.IsNullOrEmpty(n) || n == "?" ? null : n;
    }

    /// <summary>"482913075" → "482 913 075"; boş/null → "— — —".</summary>
    public static string FormatId(string? id) => string.IsNullOrEmpty(id) ? "— — —" : GroupDigits(id);

    /// <summary>Rakamları 3'lü gruplar ("4829" → "482 9"); rakam olmayanları atar.</summary>
    public static string GroupDigits(string text)
    {
        var sb = new StringBuilder();
        var n = 0;
        foreach (var c in text)
        {
            if (!char.IsAsciiDigit(c)) continue;
            if (n > 0 && n % 3 == 0) sb.Append(' ');
            sb.Append(c);
            n++;
        }
        return sb.ToString();
    }

    public static int DigitCount(string text) => text.Count(char.IsAsciiDigit);

    /// <summary>Kullanıcı girişinden 9 haneli ID (boşluk/tire yok sayılır). Geçersizse null.</summary>
    public static string? ParseId(string input)
    {
        var digits = new string(input.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        return digits.Length == 9 && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    /// <summary>Parmak izinin kısa hâli: "ab12 cd34 ef56 7890 …".</summary>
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

    /// <summary>Tam parmak izi, 4'lü gruplar; 32 karakterde bir satır.</summary>
    public static string GroupedFingerprint(string hex)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < hex.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(i % 16 == 0 ? '\n' : ' ');
            sb.Append(hex[i]);
        }
        return sb.ToString();
    }

    public static string FormatDuration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    /// <summary>"şimdi" (&lt; 3 sn) / "4 sn önce" / "2 dk önce".</summary>
    public static string Ago(TimeSpan t)
    {
        var s = Math.Max(0, (int)t.TotalSeconds);
        if (s < 3) return "şimdi";
        if (s < 60) return $"{s} sn önce";
        return $"{s / 60} dk önce";
    }

    /// <summary>Son bağlantı zamanı: "Bugün 10:42", "Dün 14:20", "27 Kas 14:20".</summary>
    public static string When(DateTimeOffset t, DateTimeOffset now)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var local = t.ToLocalTime();
        var today = now.ToLocalTime().Date;
        if (local.Date == today) return $"Bugün {local:HH:mm}";
        if (local.Date == today.AddDays(-1)) return $"Dün {local:HH:mm}";
        return local.ToString("d MMM HH:mm", tr);
    }

    /// <summary>
    /// Bağlantı hata kodunun kullanıcı metni (§6.1). <paramref name="hostSide"/>: host'un kendi kaydı.
    /// <paramref name="lan"/>: yerel ağ modu ("sunucu" kelimesi geçmez).
    /// </summary>
    public static ErrorText Error(string code, bool hostSide = false, bool lan = false)
    {
        if (lan)
        {
            switch (code)
            {
                case LanErrorCodes.PortInUse:
                    return new("Bağlantı portu kullanımda", $"Bağlantı portu (45000–45009) başka bir program tarafından kullanılıyor. Diğer {Product} pencerelerini kapatıp tekrar deneyin.");
                case LanErrorCodes.Listen:
                    return new("Bağlantı kabul edilemiyor", "Yerel ağda bağlantı kabul etme başlatılamadı. Ayrıntı app.log dosyasında.");
                case LanErrorCodes.DiscoveryPortInUse:
                    return new("Otomatik bulma kapalı", "Ağdaki cihazlar otomatik bulunamayabilir (UDP 45100 başka programda). Karşı bilgisayarın IP adresini yazarak bağlanabilirsiniz.");
                case LanErrorCodes.DiscoveryBlocked:
                    return new("Ağ taranamıyor", "Ağdaki cihazlar aranamıyor (ağ veya güvenlik duvarı engelliyor). Karşı bilgisayarın IP adresini yazarak bağlanabilirsiniz.");
                case "unreachable":
                    return new("Cihaza ulaşılamadı", $"İki bilgisayarın aynı ağda olduğundan ve orada {Product}'in açık olduğundan emin olun. Karşı tarafta güvenlik duvarı izin vermeli.");
                case "timeout":
                    return new("Yanıt gelmedi", "Karşı cihaz zamanında yanıt vermedi.");
                case "io":
                    return new("Bağlantı koptu", "Bağlantı kurulamadı veya koptu. Karşı cihaz meşgul olabilir; biraz sonra tekrar deneyin.");
                case "bad_request":
                    return new("Geçersiz ID", "Bu ID geçerli bir yerel ağ ID'si değil.");
            }
        }
        return code switch
        {
            "offline" => new("Cihaz çevrimiçi değil", $"Karşı bilgisayarda {Product} açık olmalı. ID'yi doğru yazdığınızı da kontrol edin."),
            "rate_limited" => new("Çok fazla deneme", "Lütfen biraz bekleyip tekrar deneyin."),
            "timeout" => new("Yanıt gelmedi", hostSide ? "Sunucu zamanında yanıt vermedi." : "Sunucu veya karşı cihaz zamanında yanıt vermedi."),
            "pin" => new("Sunucunun kimliği doğrulanamadı", "Kayıtlı sunucu bilgisi bu sunucuyla eşleşmiyor. BT yöneticinizden yeni bir bağlantı kodu isteyin."),
            "busy" => new("Cihaz meşgul", "Karşı bilgisayarda şu anda başka bir bağlantı var. Daha sonra tekrar deneyin."),
            "version" => new("Sürüm uyumsuz", "Sunucu bu uygulama sürümüyle çalışmıyor. Uygulamayı güncelleyin."),
            "bad_request" => new("İstek reddedildi", "Sunucu isteği kabul etmedi. Sorun sürerse app.log dosyasını BT ekibinize gönderin."),
            "unreachable" => new("Sunucuya ulaşılamadı", "Sunucunun açık olduğundan, adresin doğru olduğundan ve güvenlik duvarının izin verdiğinden emin olun."),
            "io" => new("Bağlantı koptu", "Sunucuyla bağlantı kurulamadı veya koptu."),
            "tls" => new("Güvenli bağlantı kurulamadı", "Karşı cihazla şifreli kanal kurulamadı; güvenliğiniz için bağlantı yapılmadı."),
            "protocol" => new("Beklenmeyen veri", "Karşı cihaz beklenmeyen veri gönderdi; güvenliğiniz için bağlantı kesildi."),
            "error" => new("Beklenmeyen hata", "Bağlanırken beklenmeyen bir hata oluştu. Ayrıntı app.log dosyasında."),
            _ => new("Bağlantı hatası", $"Bağlantı kurulamadı (kod: {code})."),
        };
    }

    /// <summary>
    /// Bu bilgisayar kartında keşif sorunu (host tarafı dili): bağlantı kabulü sürer; diğerleri IP ile bağlanabilir.
    /// </summary>
    public static ErrorText HostDiscoveryWarning(string code, string? localIp)
    {
        var ip = localIp is { Length: > 0 } a ? $" ({a})" : "";
        return code == LanErrorCodes.DiscoveryPortInUse
            ? new("Otomatik bulma kısıtlı", $"UDP 45100 portu başka bir programda. Bağlantı isteklerini yine alırsınız; destek veren kişi listede sizi göremezse bu bilgisayarın IP adresini{ip} yazarak bağlanabilir.")
            : new("Ağ taranamıyor", $"Ağ veya güvenlik duvarı otomatik bulmayı engelliyor. Bağlantı isteklerini yine alırsınız; destek veren kişi bu bilgisayarın IP adresini{ip} yazarak bağlanabilir.");
    }

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}(:\d{1,5})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4WithPortRegex();

    /// <summary>Yerel ağ girişi: "192.168.1.20" veya "192.168.1.20:45000" (WinForms MainForm.TryParseLanEndpoint ile aynı).</summary>
    public static bool TryParseLanEndpoint(string text, out IPEndPoint endpoint, out bool portGiven)
    {
        endpoint = null!;
        portGiven = false;
        text = text.Trim();
        if (!Ipv4WithPortRegex().IsMatch(text)) return false;
        var parts = text.Split(':');
        if (!IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast)) return false;
        var port = LanHostOptions.DefaultPort;
        if (parts.Length == 2)
        {
            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535) return false;
            portGiven = true;
        }
        endpoint = new IPEndPoint(ip, port);
        return true;
    }

    /// <summary>Bu bilgisayarın yerel ağ IPv4 adresi (mod rozeti için); bulunamazsa null.</summary>
    public static string? LocalIPv4()
    {
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                    or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (var a in props.UnicastAddresses)
                {
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                        return a.Address.ToString();
                }
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            // Adres gösterilemez; rozet yalnızca "Yerel ağ" yazar.
        }
        return null;
    }
}
