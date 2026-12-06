namespace FoxiDesk.Core.Platform;

// ─────────────────────────────────────────────────────────────────────────────
// S5-3: oturum araçları (docs/protocol.md §4.5). Windows katmanı IHostSessionTools'u uygular; Core yalnızca
// onaylı oturumda, izin denetimiyle çağırır. Seri numarası, kullanıcı listesi, dosya/ekran içeriği YOK.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Uzak bilgisayarın kısa sistem özeti (SYSINFO, 0x72). Bayt değerleri; bilinmiyorsa 0.</summary>
/// <param name="UserName">Oturum açmış kullanıcının adı (yalnızca o; başka kullanıcı listesi yok). Bilinmiyorsa null.</param>
public sealed record RemoteSystemInfo(
    string Os,
    string MachineName,
    string? UserName,
    string Cpu,
    int Cores,
    long RamTotalBytes,
    long RamFreeBytes,
    IReadOnlyList<RemoteDisk> Disks,
    IReadOnlyList<RemoteDisplay> Displays,
    TimeSpan Uptime,
    IReadOnlyList<string> IpAddresses);

/// <param name="Name">Sürücü adı (ör. "C:").</param>
public sealed record RemoteDisk(string Name, long TotalBytes, long FreeBytes);

public sealed record RemoteDisplay(string Name, int Width, int Height, bool Primary);

/// <summary>Viewer'ın seçtiği hız/kalite tercihi (QUALITY_PREF, 0x73). Uyarlanabilir kalitenin (AIMD) sınırlarını değiştirir.</summary>
public enum QualityPreset
{
    /// <summary>Dengeli (varsayılan sınırlar).</summary>
    Balanced = 0,
    /// <summary>En iyi kalite: yüksek JPEG kalitesi/bit hızı tabanı.</summary>
    BestQuality = 1,
    /// <summary>En hızlı: düşük kalite/bit hızı tavanı (yavaş ağ).</summary>
    Fastest = 2,
}

/// <summary>
/// Hata avı 2: yeniden başlatma onayının sonucu. "Soran yok" ve "zaten bir onay penceresi açık" durumları kullanıcının
/// "Hayır"ından ayrılır: viewer'a ve denetim kaydına doğru neden (<c>unavailable</c> / <c>busy</c>) gider.
/// </summary>
public enum RestartConfirmation
{
    /// <summary>Kullanıcı "Hayır" dedi, pencereyi kapattı veya istek iptal edildi.</summary>
    No = 0,
    Yes = 1,
    /// <summary>Başka bir yeniden başlatma onayı zaten ekranda.</summary>
    Busy = 2,
    /// <summary>Soracak arayüz yok (oturum açma ekranı, arayüz ajanı yok/koptu, pencere açılamadı).</summary>
    Unavailable = 3,
}

/// <summary>
/// Host'ta oturum araçlarının platform tarafı. Tüm çağrılar onaylı bir oturumdan, izin denetimi yapıldıktan sonra ve
/// okuma iş parçacığı DIŞINDAN (ayrı görev) yapılır; engelleyebilir. İstisnalar Core'da yakalanıp loglanır.
/// </summary>
public interface IHostSessionTools
{
    /// <summary>Sistem özeti. <paramref name="displays"/>: oturumun yakalayıcısının bildirdiği monitörler (boş olabilir).</summary>
    RemoteSystemInfo GetSystemInfo(IReadOnlyList<MonitorInfo> displays);

    /// <summary>Etkin yerel ağ bağdaştırıcısının MAC adresi ("AA-BB-CC-DD-EE-FF"); Wake-on-LAN için. Bulunamazsa null.</summary>
    string? GetMacAddress();

    /// <summary>Bu platform Windows'u yeniden başlatabilir mi (yetki, ilke).</summary>
    bool CanRestart { get; }

    /// <summary>
    /// Katılımsız (onay penceresi açılmadan kurulan) oturumda yeniden başlatmaya makine sahibi izin verdi mi
    /// (servis ayarı, varsayılan kapalı). Onaylı oturumda kullanılmaz: orada her istek ayrıca sorulur.
    /// </summary>
    bool UnattendedRestartAllowed { get; }

    /// <summary>
    /// Host kullanıcısına "yeniden başlatılsın mı?" diye sorar (varsayılan Hayır). Soracak kimse yoksa (oturum açma ekranı)
    /// hemen <see cref="RestartConfirmation.Unavailable"/>, başka onay açıksa <see cref="RestartConfirmation.Busy"/>.
    /// İptal = pencereyi kapat (<see cref="RestartConfirmation.No"/>).
    /// </summary>
    Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct);

    /// <summary>Windows'u kısa bir gecikmeyle (birkaç saniye) yeniden başlatır. Hata durumunda istisna fırlatır.</summary>
    void Restart();

    /// <summary>Bilgisayarı kilitleyebilir mi (Win+L uzaktan enjekte edilemez; LockWorkStation gerekir).</summary>
    bool CanLock { get; }

    /// <summary>Etkin konsol oturumunu kilitler.</summary>
    void LockWorkstation();
}

/// <summary>
/// S5-3 (servis modu): araçların kullanıcı arayüzü gerektiren kısmı — oturum açmış kullanıcının sürecinde (arayüz ajanı)
/// yeniden başlatma onayı ve kilitleme. Kullanıcı uygulamasında doğrudan pencereyle uygulanır.
/// </summary>
public interface IHostToolsUi
{
    Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct);
    void LockWorkstation();
}
