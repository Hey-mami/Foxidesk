using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

/// <summary>
/// Onay paneli durumu (§5.3, §8 kurallar 1–5). Zaman <see cref="Tick"/> ile ilerletilir (UTC): Kabul et ilk 1,5 sn pasif,
/// 30 sn sonunda otomatik ret. İzinler varsayılan kapalı; görüntüleme kilitli açık. Karar bir kez verilir.
/// </summary>
public sealed class ConsentViewModel : ObservableObject
{
    public const int TimeoutSeconds = 30;
    public static readonly TimeSpan AcceptDelay = TimeSpan.FromSeconds(1.5);

    private readonly DateTime _openedUtc;
    private readonly DateTime _deadlineUtc;
    private bool _allowControl;
    private bool _allowClipboard;
    private bool _allowFiles;
    private bool _allowFileRead;
    private bool _allowUnattended;
    private bool _acceptEnabled;
    private double _armProgress;
    private int _secondsLeft = TimeoutSeconds;
    private double _countdownFraction = 1;
    private bool _showDetails;
    private bool _decided;

    public ConsentViewModel(ConsentRequest request, DateTime openedUtc)
    {
        Request = request;
        _openedUtc = openedUtc;
        _deadlineUtc = openedUtc.AddSeconds(TimeoutSeconds);
        var name = UiText.PeerNameOrNull(request.PeerName);
        HasName = name != null;
        TitleName = name ?? "Adını belirtmeyen biri";
        Initial = name is { Length: > 0 } ? char.ToUpperInvariant(name[0]).ToString() : "";
        Verified = request.PeerVerified;
        Organization = request.PeerOrganization ?? "";
        SecurityCode = request.SecurityCode;
        Fingerprint = UiText.ShortFingerprint(request.PeerFingerprintHex);
        AcceptCommand = new RelayCommand(() => Decide(true, false), () => AcceptEnabled && !_decided);
        RejectCommand = new RelayCommand(() => Decide(false, false));
        BlockCommand = new RelayCommand(() => Decide(false, true));
        ToggleDetailsCommand = new RelayCommand(() => ShowDetails = !ShowDetails);
    }

    public ConsentRequest Request { get; }
    /// <summary>Karşı tarafın adı (yalnızca TextBlock'ta gösterilir — W-5) veya "Adını belirtmeyen biri".</summary>
    public string TitleName { get; }
    public bool HasName { get; }
    public string Initial { get; }
    public bool Verified { get; }
    public string Organization { get; }
    public string SecurityCode { get; }
    public string Fingerprint { get; }

    public bool AllowControl
    {
        get => _allowControl;
        set
        {
            if (Set(ref _allowControl, value)) PermissionsChanged();
        }
    }

    public bool AllowClipboard
    {
        get => _allowClipboard;
        set
        {
            if (Set(ref _allowClipboard, value)) PermissionsChanged();
        }
    }

    /// <summary>S6-2: "Dosya gönderebilir" seçeneği sunulsun mu (Grup İlkesi yasaklıyorsa gizlenir; host da reddeder).</summary>
    public bool OfferFiles => Request.OfferFileTransfer;

    public bool AllowFiles
    {
        get => _allowFiles;
        set
        {
            if (Set(ref _allowFiles, value && OfferFiles)) PermissionsChanged();
        }
    }

    /// <summary>
    /// S5-4: istek geldiğinde bu bilgisayara zaten bağlı olanlar ("Ali bağlı", "2 kişi bağlı"); yoksa null. Panel bunu
    /// açıkça söyler: yeni istek ayrı bir kişidir ve kendi onayını ister (önceki onay devralınmaz).
    /// </summary>
    public string? AlreadyConnected { get; init; }

    public string? AlreadyConnectedText => AlreadyConnected is { } s
        ? $"Bu ek bir bağlantı isteği. Şu anda: {s}. Kabul ederseniz bu kişi de bağlanır."
        : null;

    /// <summary>S5-2: platform göz atmayı destekliyorsa "Dosya alabilir" seçeneği gösterilir.</summary>
    public bool OfferFileRead => Request.OfferFileRead;

    /// <summary>S5-2: "Dosya alabilir" — karşı taraf dosyalara göz atıp indirebilir. Varsayılan KAPALI.</summary>
    public bool AllowFileRead
    {
        get => _allowFileRead;
        set
        {
            if (Set(ref _allowFileRead, value && OfferFileRead)) PermissionsChanged();
        }
    }

    /// <summary>S4-2: servis modunda "Bu cihaza katılımsız erişim izni ver" seçeneği gösterilir.</summary>
    public bool OfferUnattended => Request.OfferUnattendedAllowlist;

    /// <summary>S4-2: varsayılan işaretsiz; yalnızca kabulde ve seçenek sunulduysa geçerlidir.</summary>
    public bool AllowUnattended
    {
        get => _allowUnattended;
        set => Set(ref _allowUnattended, value && OfferUnattended);
    }

    /// <summary>Düğme metni seçili izni söyler (U-8).</summary>
    public string AcceptLabel => AllowControl ? "Kabul et (kontrol dahil)" : "Kabul et (yalnızca izleme)";

    public bool ViewOnly => !AllowControl && !AllowClipboard && !AllowFiles && !AllowFileRead;

    public bool AcceptEnabled
    {
        get => _acceptEnabled;
        private set
        {
            if (Set(ref _acceptEnabled, value))
                System.Windows.Input.CommandManager.InvalidateRequerySuggested(); // fare/klavye girdisi olmasa da düğme etkinleşsin
        }
    }

    /// <summary>0→1: Kabul et pasifken dolan çizgi (1,5 sn).</summary>
    public double ArmProgress
    {
        get => _armProgress;
        private set => Set(ref _armProgress, value);
    }

    public int SecondsLeft
    {
        get => _secondsLeft;
        private set
        {
            if (Set(ref _secondsLeft, value))
            {
                OnPropertyChanged(nameof(CountdownText));
                OnPropertyChanged(nameof(FinalSeconds));
            }
        }
    }

    public string CountdownText => $"{SecondsLeft} sn sonra otomatik reddedilecek";
    public bool FinalSeconds => SecondsLeft <= 10;

    public double CountdownFraction
    {
        get => _countdownFraction;
        private set => Set(ref _countdownFraction, value);
    }

    public bool ShowDetails
    {
        get => _showDetails;
        set => Set(ref _showDetails, value);
    }

    public RelayCommand AcceptCommand { get; }
    public RelayCommand RejectCommand { get; }
    public RelayCommand BlockCommand { get; }
    public RelayCommand ToggleDetailsCommand { get; }

    public bool IsDecided => _decided;

    /// <summary>Karar: (sonuç, bu cihazı engelle). Bir kez tetiklenir.</summary>
    public event Action<ConsentResult, bool>? Decided;

    /// <summary>Zamanı ilerletir; süre dolduysa reddeder.</summary>
    public void Tick(DateTime utcNow)
    {
        var sinceOpen = utcNow - _openedUtc;
        ArmProgress = Math.Clamp(sinceOpen.TotalMilliseconds / AcceptDelay.TotalMilliseconds, 0, 1);
        if (!AcceptEnabled && sinceOpen >= AcceptDelay) AcceptEnabled = true;
        var left = _deadlineUtc - utcNow;
        SecondsLeft = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
        CountdownFraction = Math.Clamp(left.TotalSeconds / TimeoutSeconds, 0, 1);
        if (utcNow >= _deadlineUtc) Decide(false, false);
    }

    /// <summary>Pencere × ile kapatıldı veya dışarıdan iptal: ret (karar verilmediyse).</summary>
    public void RejectIfUndecided() => Decide(false, false);

    private void Decide(bool accepted, bool block)
    {
        if (_decided) return;
        if (accepted && !AcceptEnabled) return; // 1,5 sn kuralı komut dışından da korunur
        _decided = true;
        var perms = accepted
            ? new Permissions(View: true, Control: AllowControl, Clipboard: AllowClipboard, FileTransfer: AllowFiles, FileRead: AllowFileRead)
            : Permissions.None;
        Decided?.Invoke(new ConsentResult(accepted, perms, accepted && AllowUnattended), block);
    }

    private void PermissionsChanged()
    {
        OnPropertyChanged(nameof(AcceptLabel));
        OnPropertyChanged(nameof(ViewOnly));
    }
}
