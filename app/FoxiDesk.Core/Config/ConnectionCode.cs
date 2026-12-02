using System.Globalization;
using System.Net;
using System.Net.Sockets;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Core.Config;

/// <summary>Bağlantı kodu çözümleme sonucu (docs/protocol.md §6).</summary>
public enum ConnectionCodeError
{
    None,
    /// <summary>Alan boş.</summary>
    Empty,
    /// <summary>FOXI1: ile başlamıyor, birden çok satır ya da eksik parça.</summary>
    NotACode,
    /// <summary>FOXI2: veya daha yeni sürüm.</summary>
    NewerVersion,
    /// <summary>Relay'in "Relay SPKI SHA-256 pin:" satırı (ya da yalnızca 64 hex) yapıştırılmış.</summary>
    PinLinePasted,
    BadHost,
    BadPort,
    /// <summary>Pin 64 karakter değil.</summary>
    BadPinLength,
    /// <summary>Pin 64 karakter ama onaltılık değil.</summary>
    BadPinChars,
}

/// <summary>Çözümleme sonucu: geçerliyse <see cref="Endpoint"/>, değilse hata kodu ve kullanıcıya gösterilecek Türkçe metin.</summary>
public sealed record ConnectionCodeResult(RelayEndpoint? Endpoint, ConnectionCodeError Error, string? Message)
{
    public bool IsValid => Error == ConnectionCodeError.None && Endpoint is not null;

    internal static ConnectionCodeResult Ok(RelayEndpoint e) => new(e, ConnectionCodeError.None, null);
    internal static ConnectionCodeResult Fail(ConnectionCodeError e, string message) => new(null, e, message);
}

/// <summary>
/// S3-6: tek satırlık bağlantı kodu <c>FOXI1:&lt;host&gt;:&lt;port&gt;:&lt;64 hex pin&gt;</c>. Kod yalnızca relay adresini ve
/// relay'in SPKI pin'ini taşır (sır değildir, ama kodu veren kişi bilgisayarın hangi sunucuya bağlanacağını belirler —
/// arayüz bu yüzden "yalnızca BT yöneticinizden alın" uyarısı gösterir). Host: IPv4, DNS adı veya köşeli parantezli IPv6.
/// </summary>
public static class ConnectionCode
{
    public const string Prefix = "FOXI1:";

    /// <summary>Kod en fazla bu uzunlukta olabilir (253 karakter DNS + port + pin + ayraçlar, pay ile).</summary>
    public const int MaxLength = 400;

    public const string NotACodeMessage = "Bu bir bağlantı kodu değil. Kod FOXI1: ile başlar ve tek satırdır.";
    public const string BadPortMessage = "Port 1–65535 arasında olmalı.";
    public const string BadHostMessage = "Koddaki sunucu adresi geçersiz. Kodu BT yöneticinizden yeniden isteyin.";
    public const string BadPinCharsMessage = "Sunucu kimliği yalnızca 0-9 ve a-f karakterlerinden oluşmalı.";
    public const string PinLineMessage =
        "Bu, sunucunun kimlik (pin) satırı; bağlantı kodu değil. Sunucu penceresinde \"Bağlantı kodu\" ile başlayan satırdaki FOXI1:… kodunu kopyalayın.";

    public static string PinLengthMessage(int n) => $"Sunucu kimliği 64 karakter olmalı (şu an {n}).";

    public static string NewerVersionMessage(string tag) => $"Bu kod daha yeni bir sürüm için ({tag}). Uygulamayı güncelleyin.";

    /// <summary>Relay'in yazdığı satırın etiketi (tüm satır kopyalanırsa kod kısmı alınır): <c>Bağlantı kodu (…): FOXI1:…</c>.</summary>
    private const string RelayLineLabel = "Bağlantı kodu";

    private const string RelayPinLabel = "Relay SPKI SHA-256 pin:";

    /// <summary>Kodu çözümler. Asla istisna atmaz.</summary>
    public static ConnectionCodeResult Parse(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.Length == 0) return ConnectionCodeResult.Fail(ConnectionCodeError.Empty, NotACodeMessage);
        if (s.Length > MaxLength) return ConnectionCodeResult.Fail(ConnectionCodeError.NotACode, NotACodeMessage);
        if (s.Contains(RelayPinLabel, StringComparison.Ordinal) || IsBareHex64(s))
            return ConnectionCodeResult.Fail(ConnectionCodeError.PinLinePasted, PinLineMessage);
        if (s.AsSpan().IndexOfAny('\r', '\n') >= 0)
            return ConnectionCodeResult.Fail(ConnectionCodeError.NotACode, NotACodeMessage);

        // Relay çıktısındaki satırın tamamı kopyalandıysa ("Bağlantı kodu (LAN 192.168.1.10): FOXI1:…") kodu ayıkla.
        if (s.StartsWith(RelayLineLabel, StringComparison.Ordinal))
        {
            var at = s.IndexOf("): ", StringComparison.Ordinal);
            if (at > 0) s = s[(at + 3)..].Trim();
        }

        if (!s.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return NewerTag(s) is { } tag
                ? ConnectionCodeResult.Fail(ConnectionCodeError.NewerVersion, NewerVersionMessage(tag))
                : ConnectionCodeResult.Fail(ConnectionCodeError.NotACode, NotACodeMessage);
        }
        if (s.Any(char.IsWhiteSpace) || s.Any(char.IsControl))
            return ConnectionCodeResult.Fail(ConnectionCodeError.NotACode, NotACodeMessage);

        var rest = s[Prefix.Length..];
        var pinSep = rest.LastIndexOf(':');
        if (pinSep < 0) return ConnectionCodeResult.Fail(ConnectionCodeError.NotACode, NotACodeMessage);
        var pin = rest[(pinSep + 1)..];
        var hostPort = rest[..pinSep];
        var portSep = hostPort.LastIndexOf(':');
        if (portSep < 0) return ConnectionCodeResult.Fail(ConnectionCodeError.NotACode, NotACodeMessage);
        var hostText = hostPort[..portSep];
        var portText = hostPort[(portSep + 1)..];

        if (!TryParseHost(hostText, out var host)) return ConnectionCodeResult.Fail(ConnectionCodeError.BadHost, BadHostMessage);
        if (portText.Length is 0 or > 5 || !portText.All(char.IsAsciiDigit)
            || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            return ConnectionCodeResult.Fail(ConnectionCodeError.BadPort, BadPortMessage);
        if (pin.Length != 64) return ConnectionCodeResult.Fail(ConnectionCodeError.BadPinLength, PinLengthMessage(pin.Length));
        if (!pin.All(char.IsAsciiHexDigit)) return ConnectionCodeResult.Fail(ConnectionCodeError.BadPinChars, BadPinCharsMessage);

        return ConnectionCodeResult.Ok(new RelayEndpoint(host, port, pin.ToLowerInvariant()));
    }

    /// <summary>Kodu üretir (IPv6 köşeli parantezle). Geçersiz uç noktada <see cref="ArgumentException"/>.</summary>
    public static string Format(RelayEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var host = endpoint.Host.Trim().Trim('[', ']');
        var shown = host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host;
        var code = string.Create(CultureInfo.InvariantCulture, $"{Prefix}{shown}:{endpoint.Port}:{endpoint.PinSpkiSha256Hex.ToLowerInvariant()}");
        return Parse(code).IsValid ? code : throw new ArgumentException("Geçersiz relay uç noktası.", nameof(endpoint));
    }

    /// <summary>
    /// Pano denetimi için: metin geçerli bir kod mu (yalnızca öneri gösterilir, asla kendiliğinden uygulanmaz).
    /// Çok uzun pano içeriği hiç çözümlenmez.
    /// </summary>
    public static bool IsValidCode(string? text) => text is { Length: > 0 and <= MaxLength } && Parse(text).IsValid;

    /// <summary>Host alanını doğrular: IPv4, DNS adı veya [IPv6]. Köşeli parantezsiz ':' içeren host reddedilir.</summary>
    private static bool TryParseHost(string text, out string host)
    {
        host = "";
        if (text.Length is 0 or > 255) return false;
        if (text[0] == '[')
        {
            if (text.Length < 3 || text[^1] != ']') return false;
            var inner = text[1..^1];
            if (inner.Contains('%', StringComparison.Ordinal)) return false; // bölge kimliği (fe80::1%3) taşınamaz
            if (!IPAddress.TryParse(inner, out var v6) || v6.AddressFamily != AddressFamily.InterNetworkV6) return false;
            host = inner;
            return true;
        }
        if (text.Contains(':', StringComparison.Ordinal) || text.Contains('[', StringComparison.Ordinal) || text.Contains(']', StringComparison.Ordinal))
            return false;
        var kind = Uri.CheckHostName(text);
        if (kind is not (UriHostNameType.Dns or UriHostNameType.IPv4)) return false;
        // Rakam ve noktadan oluşan host tam dört parçalı IPv4 olmalı ("192.168.1", "010.0.0.1" gibi eski yazımlar reddedilir).
        if (text.All(c => char.IsAsciiDigit(c) || c == '.') && !IsDottedQuad(text)) return false;
        if (kind == UriHostNameType.IPv4 && !IsDottedQuad(text)) return false;
        host = text;
        return true;
    }

    private static bool IsDottedQuad(string s)
    {
        var parts = s.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit)
                                                   && (p.Length == 1 || p[0] != '0') && int.Parse(p, CultureInfo.InvariantCulture) <= 255);
    }

    private static bool IsBareHex64(string s)
    {
        var compact = s.Replace(" ", "", StringComparison.Ordinal).Replace(":", "", StringComparison.Ordinal);
        return compact.Length == 64 && compact.All(char.IsAsciiHexDigit);
    }

    /// <summary>"FOXI2:" … "FOXI99:" ise etiket ("FOXI2"); değilse null.</summary>
    private static string? NewerTag(string s)
    {
        if (!s.StartsWith("FOXI", StringComparison.Ordinal)) return null;
        var i = 4;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        if (i == 4 || i > 6 || i >= s.Length || s[i] != ':') return null;
        var v = int.Parse(s.AsSpan(4, i - 4), NumberStyles.None, CultureInfo.InvariantCulture);
        return v >= 2 ? s[..i] : null;
    }
}
