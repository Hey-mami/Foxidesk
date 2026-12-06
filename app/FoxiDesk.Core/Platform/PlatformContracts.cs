namespace FoxiDesk.Core.Platform;

// ─────────────────────────────────────────────────────────────────────────────
// SÖZLEŞME: Bu dosyadaki tipler Core (platformdan bağımsız) ile FoxiDesk.Windows
// (Windows'a özel uygulamalar) arasındaki sınırdır. Değiştirmeden önce iki tarafı da güncelle.
// ─────────────────────────────────────────────────────────────────────────────

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public sealed record MonitorInfo(int Index, string Name, int X, int Y, int Width, int Height, bool Primary);

public sealed record CursorShape(int Width, int Height, int HotX, int HotY, byte[] Bgra);

/// <summary>İmleç durumu. Shape yalnızca şekil değiştiğinde dolu gelir.</summary>
public sealed record CursorState(int X, int Y, bool Visible, CursorShape? Shape);

/// <summary>
/// Yakalanmış bir ekran karesi. <see cref="Bgra"/> tamponu yakalayıcıya aittir ve
/// bir sonraki <see cref="IScreenCapturer.Capture"/> çağrısına kadar geçerlidir.
/// </summary>
public sealed class CapturedFrame
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Stride { get; init; }
    public required byte[] Bgra { get; init; }
    /// <summary>Değişen bölgeler. Boşsa ve <see cref="FullFrame"/> true ise tüm ekran değişmiş sayılır.</summary>
    public required IReadOnlyList<PixelRect> DirtyRects { get; init; }
    public bool FullFrame { get; init; }
    public CursorState? Cursor { get; init; }
}

public interface IScreenCapturer : IDisposable
{
    IReadOnlyList<MonitorInfo> GetMonitors();
    void SelectMonitor(int index);
    int SelectedMonitor { get; }
    /// <summary>En fazla <paramref name="timeout"/> kadar yeni kare bekler. Değişiklik yoksa null döner.</summary>
    CapturedFrame? Capture(TimeSpan timeout);
}

public interface IImageEncoder
{
    /// <summary>BGRA tamponundaki <paramref name="rect"/> bölgesini JPEG olarak kodlar.</summary>
    byte[] EncodeJpeg(ReadOnlySpan<byte> bgra, int stride, PixelRect rect, int quality);
}

public enum MouseKind : byte { Move = 0, Down = 1, Up = 2, Wheel = 3, HWheel = 4 }
public enum MouseButton : byte { Left = 0, Right = 1, Middle = 2, X1 = 3, X2 = 4 }

/// <summary>X,Y seçili monitöre göre 0..65535 normalize.</summary>
public readonly record struct MouseInput(MouseKind Kind, MouseButton Button, ushort X, ushort Y, short Delta);

public interface IInputInjector
{
    void Key(ushort scanCode, bool up, bool extended);
    void Text(string text);
    /// <summary><paramref name="monitor"/>: koordinatların ait olduğu monitör.</summary>
    void Mouse(MouseInput input, MonitorInfo monitor);
    void ReleaseAll();
}

public interface IClipboard
{
    /// <summary>Yerel pano metni değişince (kendi yazdığımız değişiklikler hariç) tetiklenir.</summary>
    event Action<string>? TextChanged;
    void SetText(string text);
}

/// <param name="FileTransfer">
/// S3-2: viewer → host dosya gönderebilir (CONSENT <c>perms.file</c>). Oturum düzeyinde izin; v1'de her dosya için
/// ayrıca sorulmaz. Varsayılan false (en az yetki, Kural 11).
/// </param>
/// <param name="FileRead">
/// S5-2: viewer host'un dosyalarına göz atıp indirebilir ("Dosya alabilir", CONSENT <c>perms.fileRead</c>). Ayrı izindir,
/// varsayılan false; host oturum sırasında açıp kapatabilir (FS_PERMS). Yalnızca platform <see cref="IHostPlatform.FileRoots"/>
/// sağlıyorsa etkindir (servis modunda yok).
/// </param>
public sealed record Permissions(bool View, bool Control, bool Clipboard, bool FileTransfer = false, bool FileRead = false)
{
    public static readonly Permissions None = new(false, false, false, false, false);
}

/// <param name="OfferUnattendedAllowlist">
/// S4-2: host servis modunda ve katılımsız erişim yönetilebiliyor; onay panelinde "Bu cihaza katılımsız erişim izni ver"
/// seçeneği (varsayılan işaretsiz) gösterilebilir.
/// </param>
/// <param name="OfferFileRead">
/// S5-2: platform dosya göz atma/indirme destekliyor; onay panelinde "Dosya alabilir" seçeneği (varsayılan işaretsiz) gösterilir.
/// </param>
/// <param name="OfferFileTransfer">
/// S6-2: "Dosya gönderebilir" seçeneği gösterilsin mi (merkezi ilke yasaklıyorsa false). Yaptırım host'tadır; bu yalnızca arayüz.
/// </param>
public sealed record ConsentRequest(
    string PeerName,
    string PeerFingerprintHex,
    string SecurityCode,
    bool PeerVerified,
    string? PeerOrganization,
    bool OfferUnattendedAllowlist = false,
    bool OfferFileRead = false,
    bool OfferFileTransfer = true);

/// <param name="AllowUnattended">
/// S4-2: kullanıcı onay panelinde bu cihazı katılımsız erişim izin listesine eklemeyi açıkça seçti (yalnızca
/// <see cref="ConsentRequest.OfferUnattendedAllowlist"/> true iken anlamlıdır; kabul edilmeyen istekte yok sayılır).
/// </param>
public sealed record ConsentResult(bool Accepted, Permissions Permissions, bool AllowUnattended = false);

public interface IConsentPrompt
{
    /// <summary>Host kullanıcısına sorar. Zaman aşımında (30 sn) reddedilmiş sayılır.</summary>
    Task<ConsentResult> AskAsync(ConsentRequest request, CancellationToken ct);
}

/// <summary>Bir host oturumunun ihtiyaç duyduğu platform hizmetleri.</summary>
public interface IHostPlatform
{
    string LocalName { get; }
    IScreenCapturer CreateCapturer();
    IImageEncoder Encoder { get; }
    IInputInjector Input { get; }
    IClipboard Clipboard { get; }
    IConsentPrompt Consent { get; }
    /// <summary>Gelen dosyaları saklayan alıcı (S3-2). null ise bu platform dosya kabul etmez (her teklif "rejected").</summary>
    IFileReceiver? Files { get; }
    /// <summary>Faz 7: video kodlayıcılar (H.264). null ise yalnızca JPEG karolar (varsayılan; eski platformlar değişmeden çalışır).</summary>
    IVideoEncoderFactory? Video => null;
    /// <summary>S5-2: viewer'ın göz atabileceği kökler (sürücüler, kullanıcı klasörleri). null = indirme yok (varsayılan; servis modu).</summary>
    IFileRoots? FileRoots => null;
}

/// <summary>
/// Host tarafında gelen dosyaların yazıldığı yer (S3-2, docs/protocol.md §4.2). Dosya adı Core'da
/// <c>FileNameRules</c> ile doğrulanmıştır (yol ayırıcı, "..", ":" (ADS), ayrılmış ad, denetim/bidi karakteri yok).
/// Uygulama yine de hedef klasörün dışına yazmamalı ve var olan dosyanın üzerine yazmamalıdır.
/// Tüm çağrılar oturumun okuma iş parçacığından, sırayla yapılır.
/// </summary>
public interface IFileReceiver
{
    /// <summary>
    /// Yeni bir alım başlatır. <paramref name="sha256Hex"/> (küçük harf, 64 karakter) ve <paramref name="size"/> ile
    /// aynı dosyanın önceki bir denemeden kalan kısmı varsa <see cref="IFileSink.Data"/> o uzunlukla açılabilir
    /// (devam etme); yoksa boş. G/Ç hatasında <see cref="IOException"/> veya <see cref="UnauthorizedAccessException"/> fırlatır.
    /// </summary>
    IFileSink Begin(string safeName, long size, string sha256Hex);

    /// <summary>
    /// S5-2 (klasör gönderimi): dosyayı hedef klasörün altındaki <paramref name="safeFolder"/> alt klasörüne yazar
    /// (parçalar Core'da <c>FileNameRules</c> ile doğrulanmıştır; boş = hedef klasörün kendisi). Uygulama alt klasörleri
    /// oluşturur, bağlantı (symlink/junction) olan bir klasörün içine yazmaz. Varsayılan: alt klasör desteklenmez
    /// (<see cref="NotSupportedException"/> → "rejected").
    /// </summary>
    IFileSink Begin(string safeName, IReadOnlyList<string> safeFolder, long size, string sha256Hex) =>
        safeFolder.Count == 0 ? Begin(safeName, size, sha256Hex) : throw new NotSupportedException("Alt klasör desteklenmiyor.");
}

/// <summary>Tek bir gelen dosyanın geçici verisi (ör. <c>.part</c>). Dispose, Commit/Abort çağrılmadıysa Abort gibi davranır.</summary>
public interface IFileSink : IDisposable
{
    /// <summary>Okunabilir, yazılabilir, aranabilir geçici veri. Başlangıç uzunluğu = devam edilecek ofset.</summary>
    Stream Data { get; }
    /// <summary>SHA-256 doğrulandıktan sonra çağrılır: veriyi kalıcı adına taşır. Kaydedilen dosya adını (yol değil) döner.</summary>
    string Commit();
    /// <summary>İptal / hata / bağlantı kopması: geçici veriyi siler. İstisna fırlatmamalı.</summary>
    void Abort();
}

/// <summary>S4-2: katılımsız erişim denemesinin sonucu.</summary>
public enum UnattendedOutcome
{
    /// <summary>İki koşul da sağlandı (izin listesindeki cihaz + doğru şifre): onay penceresi açılmadan oturum başlar.</summary>
    Granted,
    /// <summary>Katılımsız erişim kapalı veya şifre ayarlanmamış.</summary>
    Disabled,
    /// <summary>Cihaz izin listesinde değil ve/veya şifre yanlış (hangisi olduğu karşı tarafa söylenmez).</summary>
    Denied,
    /// <summary>Çok fazla yanlış deneme: bekleme süresi veya 1 saatlik kilit. Şifre denetlenmedi.</summary>
    LockedOut,
}

/// <param name="Permissions">Granted ise oturumun izinleri; aksi hâlde <see cref="Permissions.None"/>.</param>
/// <param name="Detail">Denetim logu için kısa kod (ör. "ok", "disabled", "denied", "locked"); şifre içermez.</param>
public sealed record UnattendedDecision(UnattendedOutcome Outcome, Permissions Permissions, string Detail)
{
    /// <summary>S6-3: domain kimliğiyle doğrulanan kullanıcı (<c>ALAN\kullanıcı</c>); şifre yolunda null.</summary>
    public string? User { get; init; }

    /// <summary>S6-3: doğrulanan kullanıcının SID'i (<c>S-1-5-21-…</c>); şifre yolunda null.</summary>
    public string? UserSid { get; init; }
}

/// <summary>
/// S4-2: katılımsız erişim (PLAN.md §5 kural 2: varsayılan kapalı, yalnızca makine sahibi yönetici yetkisiyle açar).
/// Yalnızca servis modunda (SYSTEM) sağlanır; kullanıcı uygulamasındaki host bu arayüzü hiç almaz.
/// </summary>
public interface IUnattendedAccess
{
    /// <summary>
    /// İki koşulu birden denetler: <paramref name="viewerSpkiSha256"/> izin listesinde VE şifre doğru. Engelleyebilir
    /// (PBKDF2); oturumun okuma iş parçacığından değil, ayrı bir görevden çağrılır. Her çağrı kilitleme sayacını günceller.
    /// </summary>
    UnattendedDecision Authenticate(byte[] viewerSpkiSha256, string password);

    /// <summary>Makine sahibi gözetimli bir oturumda bu cihaza izin verdi: izin listesine ekler.</summary>
    void AllowDevice(byte[] viewerSpkiSha256, string displayName);
}

/// <summary>S4-2: Ctrl+Alt+Del (güvenli dikkat dizisi). Servis modunda <c>SendSAS</c> ile uygulanır.</summary>
public interface ISecureAttention
{
    /// <summary>Şu an gönderilebilir mi (servis + <c>SoftwareSASGeneration</c> ilkesi). HELLO'da <c>caps.sas</c> olarak bildirilir.</summary>
    bool IsAvailable { get; }

    /// <summary>Ctrl+Alt+Del gönderir. Hata durumunda istisna fırlatabilir (çağıran loglar).</summary>
    void Send();
}
