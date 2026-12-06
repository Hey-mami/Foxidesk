using System.Globalization;
using System.Text;
using FoxiDesk.Core;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>
/// Viewer'ın Türkçe metinleri. eski WinForms arayüzünün (kaldırıldı) (RelayMessage, LanMessage, FormatId…) ve
/// <c>ViewerForm</c> metinlerinin birebir kopyası; başlıklar docs/ui/design.md §6'dan. App projesine bağımlılık yok.
/// </summary>
internal static class ViewerText
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static string Product
    {
        get
        {
            try { return Brand.ProductName; }
            catch (Exception) { return "FoxiDesk"; }
        }
    }

    /// <summary>Karşı tarafın görünen adı; ad paylaşılmadıysa null (Core boş adı "?" yapar, W-6).</summary>
    public static string? PeerNameOrNull(string? name)
    {
        var n = name?.Trim();
        return string.IsNullOrEmpty(n) || n == "?" ? null : n;
    }

    /// <summary>"482913075" → "482 913 075".</summary>
    public static string FormatId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "— — —";
        var digits = new string(id.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 0) return id;
        var sb = new StringBuilder();
        for (var i = 0; i < digits.Length; i++)
        {
            if (i > 0 && i % 3 == 0) sb.Append(' ');
            sb.Append(digits[i]);
        }
        return sb.ToString();
    }

    /// <summary>Hedef etiketi: yalnızca rakam/boşluk/tireden oluşuyorsa ID biçimi, değilse (IP adresi) olduğu gibi.</summary>
    public static string FormatTarget(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return "— — —";
        return label.All(c => char.IsAsciiDigit(c) || c == ' ' || c == '-') ? FormatId(label) : label.Trim();
    }

    /// <summary>Tam parmak izi, 4'lü gruplar halinde, 32 karakterde bir satır.</summary>
    public static string GroupedFingerprint(string hex)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < hex.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(i % 32 == 0 ? "\n" : " ");
            sb.Append(hex[i]);
        }
        return sb.ToString();
    }

    /// <summary>Relay hata kodunun kullanıcı metni (WinForms <c>Ui.RelayMessage</c>, viewer tarafı).</summary>
    public static string RelayMessage(string code) => code switch
    {
        "offline" => "Cihaz çevrimiçi değil.",
        "rate_limited" => "Çok fazla deneme yapıldı. Lütfen biraz bekleyip tekrar deneyin.",
        "timeout" => "Relay sunucusu veya karşı cihaz zamanında yanıt vermedi.",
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

    /// <summary>Yerel ağ modu metinleri (WinForms <c>Ui.LanMessage</c>; relay'den söz edilmez).</summary>
    public static string LanMessage(string code) => code switch
    {
        "lan_port_in_use" => $"Bağlantı portu (45000–45009) başka bir program tarafından kullanılıyor. Diğer {Product} pencerelerini kapatıp tekrar deneyin.",
        "lan_listen" => "Yerel ağda bağlantı kabul etme başlatılamadı (ayrıntı: app.log).",
        "lan_discovery_port_in_use" => "Ağdaki cihazlar otomatik bulunamayabilir (UDP 45100 başka programda). Karşı bilgisayarın IP adresini yazarak bağlanabilirsiniz.",
        "lan_discovery_blocked" => "Ağdaki cihazlar aranamıyor (ağ veya güvenlik duvarı engelliyor). Karşı bilgisayarın IP adresini yazarak bağlanabilirsiniz.",
        "unreachable" => "Cihaza ulaşılamadı. İki bilgisayarın aynı ağda olduğunu ve karşı tarafta güvenlik duvarının izin verdiğini kontrol edin.",
        "timeout" => "Karşı cihaz zamanında yanıt vermedi.",
        "io" => "Bağlantı kurulamadı veya koptu. Karşı cihaz meşgul olabilir; biraz sonra tekrar deneyin.",
        "bad_request" => "Geçersiz ID veya ad.",
        "lan_name_not_found" => "Bu bilgisayar adı bulunamadı (DNS). Adı kontrol edin ya da ID veya IP adresiyle bağlanın.",
        _ => RelayMessage(code),
    };

    /// <summary>Hata kartı başlığı (docs/ui/design.md §6.1).</summary>
    public static string ErrorTitle(string code, bool lan) => code switch
    {
        "offline" => "Cihaz çevrimiçi değil",
        "rate_limited" => "Çok fazla deneme",
        "timeout" => "Yanıt gelmedi",
        "pin" => "Sunucunun kimliği doğrulanamadı",
        "busy" => "Cihaz meşgul",
        "version" => "Sürüm uyumsuz",
        "bad_request" => lan ? "Geçersiz ID" : "İstek reddedildi",
        "unreachable" => lan ? "Cihaza ulaşılamadı" : "Sunucuya ulaşılamadı",
        "lan_name_not_found" => "Ad bulunamadı",
        "io" => "Bağlantı koptu",
        "tls" => "Güvenli bağlantı kurulamadı",
        "protocol" => "Beklenmeyen veri",
        "error" => "Beklenmeyen hata",
        _ => "Bağlantı hatası",
    };

    /// <summary>Bu kodda "Yeniden bağlan" sunulur mu (design §6.1 "Eylem" sütunu)?</summary>
    public static bool CanRetry(string code) => code is not ("pin" or "version" or "protocol");

    /// <summary>Oturum bitiş nedeni metni (WinForms <c>ViewerForm.OnEnded</c>).</summary>
    public static string EndReason(string reason) => reason switch
    {
        "user" => "Bağlantı sonlandırıldı.",
        "rejected" => "Karşı taraf bağlantıyı reddetti.",
        "unattended_denied" => "Katılımsız erişim reddedildi: şifre yanlış, bu cihaz izinli değil, katılımsız erişim kapalı veya çok fazla yanlış deneme nedeniyle geçici olarak kilitli.",
        "domain_denied" => "Windows hesabıyla erişim reddedildi: hesabınız izinli bir grupta değil, karşı bilgisayarda bu yöntem kapalı veya çok fazla deneme yapıldı.",
        "domain_auth_failed" => "Windows hesabınızla kimlik doğrulanamadı (Kerberos). Bilgisayarınızın şirket ağına veya VPN'e bağlı olduğundan ve domain hesabıyla oturum açtığınızdan emin olun.",
        "domain_spn_mismatch" => "Güvenlik nedeniyle durduruldu: karşı bilgisayar, bağlandığınız addan veya bu cihaz için daha önce doğrulanan addan farklı bir bilgisayar adına Windows bileti istedi. Biletiniz gönderilmedi. Doğru bilgisayara bağlandığınızdan emin olun; bilgisayar yeniden adlandırıldıysa adıyla bağlanın.",
        "timeout" => "Bağlantı zaman aşımına uğradı.",
        "error" => "Bağlantı bir hata nedeniyle kapandı.",
        "closed" => "Bağlantı kapandı.",
        _ => $"Bağlantı kapandı ({reason}).",
    };

    public static string EndTitle(string reason) => reason switch
    {
        "user" => "Bağlantı sonlandırıldı",
        "rejected" => "Bağlantı reddedildi",
        "unattended_denied" => "Katılımsız erişim reddedildi",
        "domain_denied" => "Windows hesabıyla erişim reddedildi",
        "domain_auth_failed" => "Kimlik doğrulanamadı",
        "domain_spn_mismatch" => "Güvenlik uyarısı",
        "timeout" => "Zaman aşımı",
        "error" => "Bağlantı hatası",
        _ => "Bağlantı kapandı",
    };

    /// <summary>Hata avı 2: Kerberos alışverişi sürerken bağlantı kartı başlığı (host'un SPN'indeki bilgisayar adı).</summary>
    public static string DomainAuthInProgress(string target) => $"Windows hesabıyla doğrulanıyor: {target}";

    public const string RejectedHint = "Tekrar istek göndermeden önce karşı tarafla konuşun.";
    public const string KeyChangedCancelled = "Bağlantı iptal edildi: cihaz kimliği değişti.";
    public const string GenericConnectFailed = "Bağlanılamadı. Ağ bağlantınızı ve ayarları kontrol edin (ayrıntı: app.log).";
    public const string Unexpected = "Beklenmeyen bir hata oluştu. Ayrıntı için app.log dosyasına bakın.";
    public const string TrustSaveFailed = "Yeni anahtar kaydedilemedi.";
    public const string UserCancelled = "Bağlantı iptal edildi.";

    public static string LanIdMismatch(string expectedId, string actualId) =>
        $"Güvenlik uyarısı: bu adresteki cihaz {FormatId(expectedId)} değil ({FormatId(actualId)}). " +
        "Biri başka bir cihazın yerine geçmeye çalışıyor olabilir; bağlantı kesildi.";

    // ── Dosya gönderme (S3-2) — WinForms ViewerForm.FileMessage ile aynı ──

    /// <summary>v1 sınırı: 4 GiB.</summary>
    public const long MaxFileBytes = 4L * 1024 * 1024 * 1024;
    public const string FileMulti = "Tek seferde bir dosya gönderilebilir.";
    public const string FileFolder = "Klasör gönderilemez; yalnızca tek bir dosya seçin.";
    public const string FileNoPermission = "Karşı taraf dosya gönderme izni vermedi.";
    public const string FileTip = "Karşı tarafın İndirilenler klasörüne bir dosya gönderir (en fazla 4 GB). Pencereye sürükleyip bırakabilirsiniz.";

    public static string FileMessage(string? reason, string name) => reason switch
    {
        null => $"Dosya gönderildi: {name} (karşı tarafın İndirilenler klasörüne)",
        FileTransferReasons.Rejected => "Karşı taraf dosyayı kabul etmedi.",
        FileTransferReasons.HashMismatch => "Dosya bozuk ulaştı (doğrulama başarısız) ve karşı tarafta silindi. Yeniden deneyin.",
        FileTransferReasons.TooLarge => "Dosya çok büyük (en fazla 4 GB).",
        FileTransferReasons.Io => "Dosya okunamadı ya da karşı tarafta kaydedilemedi (disk dolu olabilir).",
        FileTransferReasons.Cancelled => "Dosya gönderimi iptal edildi.",
        FileTransferReasons.NoPermission => "Karşı taraf dosya gönderme izni vermedi.",
        FileTransferReasons.BadName => "Dosya adı güvenli değil (ör. CON, NUL gibi ayrılmış ad veya özel karakter). Dosyayı yeniden adlandırıp deneyin.",
        FileTransferReasons.Busy => "Başka bir dosya gönderiliyor; bitmesini bekleyin.",
        FileTransferReasons.ConnectionLost => "Bağlantı koptu; dosya gönderilemedi.",
        _ => $"Dosya gönderilemedi ({reason}).",
    };

    /// <summary>"Yeniden gönder" sunulacak hatalar (design §6.2).</summary>
    public static bool FileRetryable(string? reason) =>
        reason is FileTransferReasons.HashMismatch or FileTransferReasons.Io;

    // ── S5-2: dosya yöneticisi ──
    public const string FilesTip = "Dosya yöneticisi: karşı taraftan dosya indirin veya karşıya gönderin.";
    public const string RemoteNoReadPermission = "Karşı taraf \"Dosya alabilir\" izni vermedi; dosyalarına göz atamazsınız. Gerekirse karşı taraftan bu izni açmasını isteyin.";
    public const string RemoteUploadNote = "Gönderilen dosyalar karşı tarafın İndirilenler klasörüne kaydedilir.";
    public const string RemoteNoWritePermission = "Karşı taraf dosya gönderme izni vermedi; yalnızca indirebilirsiniz.";

    public static string RemoteFileMessage(string? reason) => reason switch
    {
        null => "Tamam",
        RemoteFileReasons.NoPermission => "Karşı taraf dosyalarına erişim iznini kapattı.",
        RemoteFileReasons.NotFound => "Bulunamadı (silinmiş veya erişilemiyor olabilir).",
        RemoteFileReasons.BadPath => "Bu ad veya yol güvenli değil; açılamaz.",
        RemoteFileReasons.Link => "Kısayol/bağlantılar güvenlik için açılmaz.",
        RemoteFileReasons.WrongType => "Bu öğe açılamaz.",
        RemoteFileReasons.TooLarge => "Dosya çok büyük (en fazla 4 GB).",
        RemoteFileReasons.Io => "Dosya okunamadı ya da kaydedilemedi (kullanımda olabilir veya disk dolu).",
        RemoteFileReasons.Busy => "Başka bir aktarım sürüyor; bitmesini bekleyin.",
        RemoteFileReasons.Cancelled => "İptal edildi",
        RemoteFileReasons.HashMismatch => "Dosya bozuk ulaştı ve silindi. Yeniden deneyin.",
        RemoteFileReasons.ConnectionLost => "Bağlantı koptu.",
        RemoteFileReasons.Timeout => "Karşı taraf yanıt vermedi.",
        _ => $"Aktarım başarısız ({reason}).",
    };

    public static string FormatBytes(long b) => b switch
    {
        < 1024 => string.Format(Tr, "{0} B", b),
        < 1024 * 1024 => string.Format(Tr, "{0:0.#} KB", b / 1024.0),
        < 1024L * 1024 * 1024 => string.Format(Tr, "{0:0.#} MB", b / (1024.0 * 1024)),
        _ => string.Format(Tr, "{0:0.##} GB", b / (1024.0 * 1024 * 1024)),
    };

    /// <summary>"~20 sn", "~3 dk"; tahmin yoksa boş.</summary>
    public static string FormatEta(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "";
        if (seconds < 60) return string.Format(Tr, "~{0:0} sn", Math.Max(1, Math.Ceiling(seconds)));
        if (seconds < 3600) return string.Format(Tr, "~{0:0} dk", Math.Ceiling(seconds / 60));
        return string.Format(Tr, "~{0:0.#} sa", seconds / 3600);
    }

    // ── Faz 7: ölçüm metinleri ──
    /// <summary>"38 ms"; ölçüm yoksa "Ölçülüyor…".</summary>
    public static string FormatLatency(TimeSpan? rtt) =>
        rtt is { } r ? string.Format(Tr, "{0:0} ms", Math.Clamp(r.TotalMilliseconds, 0, 99_999)) : "Ölçülüyor…";

    /// <summary>"H.264 (donanım)", "H.264 (yazılım)" veya "JPEG".</summary>
    public static string CodecLabel(string? codec, bool hardware) =>
        codec == "h264" ? (hardware ? "H.264 (donanım)" : "H.264 (yazılım)") : "JPEG";

    /// <summary>Kalite çubuğu: 3 iyi, 2 orta, 1 zayıf, 0 = görüntü akmıyor. Yüksek gecikme seviyeyi düşürür.</summary>
    public static int QualityLevel(int fps, TimeSpan? rtt)
    {
        var level = fps >= 15 ? 3 : fps >= 5 ? 2 : fps > 0 ? 1 : 0;
        if (level == 0 || rtt is not { } r) return level;
        if (r.TotalMilliseconds > 600) return Math.Min(level, 1);
        if (r.TotalMilliseconds > 250) return Math.Min(level, 2);
        return level;
    }
}
