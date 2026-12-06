using System.Collections.ObjectModel;
using System.Net;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views.Controls;

namespace FoxiDesk.Desktop.Views;

public enum MainPage { Host, Connect, Devices, Settings, History }

/// <summary>"Bu bilgisayar" kartının durumu (§5.2 Sayfa A).</summary>
/// <remarks>S6-2: <see cref="Managed"/> = kurum (Grup İlkesi) bu bilgisayara gelen bağlantıları kapattı.</remarks>
public enum HostState { Starting, Ready, Reconnecting, Error, ConsentPending, InSession, Cooldown, NeedsSetup, NoNetwork, Managed }

/// <summary>Ana pencerenin eylemleri (bileşim kökü uygular; ekran görüntüsü modunda yoktur).</summary>
public interface IMainActions
{
    void CopyId();
    void Disconnect();
    void ShowConsent();
    void RetryHost();
    void Connect(string input);
    void ConnectDevice(LanDeviceItem device);
    void ConnectRecent(RecentItem item);
    void RefreshDevices();
    void DismissFirewallHint();
    void ShowUpdateDetails();
    void RemoveRecent(RecentItem item);
    void RenameRecent(RecentItem item);
    void CopyRecentId(RecentItem item);
    void SaveSettings(SettingsViewModel settings);
    void PreviewAppearance(ThemeChoice theme, AccentChoice accent);
    void OpenLogFolder();
    void OpenNetworkSettings();
    /// <summary>Windows "Ağ durumu" sayfası (ms-settings:network-status): ağ profilini Özel yapmak için.</summary>
    void OpenNetworkStatus();
}

/// <summary>
/// "Bu ağdaki cihazlar" satırı: ID + IP + son görülme (W-6; baş harf, güven simgesi yok — §8 13b). S6-4: bilgisayar adı
/// yalnızca yönetici ilkesi açtıysa duyurulur ve DOĞRULANMAMIŞTIR: ad her zaman ID'nin yanında gösterilir; aynı ad birden
/// fazla cihazda görünürse uyarı.
/// </summary>
public sealed class LanDeviceItem(string id, IPEndPoint endpoint, string ago, bool stale, string? name = null, bool nameCollision = false)
{
    public string Id { get; } = id;
    public string IdText { get; } = UiText.FormatId(id);
    /// <summary>S6-4: duyurulan bilgisayar adı (yoksa null).</summary>
    public string? Name { get; } = name;
    /// <summary>Satır başlığı: "MUHASEBE-PC03 · 482 913 075" veya yalnızca ID.</summary>
    public string Title { get; } = name is null ? UiText.FormatId(id) : $"{name} · {UiText.FormatId(id)}";
    /// <summary>S6-4: bu ad ağda birden fazla cihazda (biri taklit ediyor olabilir).</summary>
    public bool NameCollision { get; } = nameCollision;
    public IPEndPoint Endpoint { get; } = endpoint;
    public string Address { get; } = endpoint.Port == FoxiDesk.Core.Net.LanHostOptions.DefaultPort ? endpoint.Address.ToString() : endpoint.ToString();
    public string Ago { get; } = ago;
    /// <summary>8 sn'dir duyuru yok: satır soluk.</summary>
    public bool Stale { get; } = stale;
}

/// <summary>Kayıtlı cihaz (Cihazlar sayfası): adlar yalnızca burada (bağlantı sırasında karşı tarafın bildirdiği; doğrulanmamış).</summary>
public sealed class RecentItem
{
    public RecentItem(RecentDevice d, DateTimeOffset now)
    {
        Device = d;
        var label = d.Label.Trim();
        var name = UiText.PeerNameOrNull(d.Name);
        HasName = label.Length > 0 || name != null;
        Title = label.Length > 0 ? label : name ?? UiText.FormatId(d.Id);
        IdText = UiText.FormatId(d.Id);
        Subtitle = HasName ? $"{IdText} · {UiText.When(d.LastUsed, now)}" : $"Ad paylaşılmadı · {UiText.When(d.LastUsed, now)}";
        Initial = HasName ? char.ToUpperInvariant(Title[0]).ToString() : "";
    }

    public RecentDevice Device { get; }
    public string Title { get; }
    public string IdText { get; }
    public string Subtitle { get; }
    public string Initial { get; }
    public bool HasName { get; }
    public bool IsLan => Device.Lan;
    /// <summary>S5-3: MAC biliniyor ("Uyandır" görünür).</summary>
    public bool CanWake => FoxiDesk.Core.Net.MacAddress.TryNormalize(Device.Mac, out _);
}

public sealed partial class MainViewModel : ObservableObject
{
    private MainPage _page = MainPage.Host;
    private bool _isLanMode = true;
    private string _modeBadgeText = "Yerel ağ";
    private string _modeBadgeTip = "Sunucusuz: yalnızca bu ağdaki bilgisayarlar";
    private HostState _hostState = HostState.Starting;
    private string? _myId;
    private ErrorText? _hostError;
    private string _hostErrorCode = "";
    private int _cooldownMinutes;
    private SessionViewModel? _session;
    private string _copyLabel = "Kopyala";
    private string? _notice;
    private bool _showFirewallHint;
    private bool _showPublicNetworkHint;
    private string _targetText = "";
    private string? _targetError;
    private bool _isScanning = true;
    private ErrorText? _discoveryError;
    private ErrorText? _hostWarning;
    private ErrorText? _connectError;
    private bool _updateVisible;
    private bool _updateMandatory;
    private string _updateVersion = "";
    private object? _sheet;
    private string _search = "";
    private SettingsViewModel? _settings;

    public MainViewModel()
    {
        SelectPageCommand = new RelayCommand(p =>
        {
            if (p is MainPage mp) Page = mp;
            else if (Enum.TryParse<MainPage>(p as string, out var parsed)) Page = parsed;
        });
        CopyIdCommand = new RelayCommand(() => Actions?.CopyId(), () => MyId != null);
        DisconnectCommand = new RelayCommand(() => Actions?.Disconnect());
        ShowConsentCommand = new RelayCommand(() => Actions?.ShowConsent());
        RetryHostCommand = new RelayCommand(() => Actions?.RetryHost());
        OpenConnectionSettingsCommand = new RelayCommand(() =>
        {
            Page = MainPage.Settings;
            if (Settings != null) Settings.Section = SettingsSection.Connection;
        });
        ConnectCommand = new RelayCommand(() => Actions?.Connect(TargetText));
        ConnectDeviceCommand = new RelayCommand(p =>
        {
            if (p is LanDeviceItem d) Actions?.ConnectDevice(d);
        });
        ConnectRecentCommand = new RelayCommand(p =>
        {
            if (p is RecentItem r) Actions?.ConnectRecent(r);
        });
        RemoveRecentCommand = new RelayCommand(p =>
        {
            if (p is RecentItem r) Actions?.RemoveRecent(r);
        });
        CopyRecentIdCommand = new RelayCommand(p =>
        {
            if (p is RecentItem r) Actions?.CopyRecentId(r);
        });
        RenameRecentCommand = new RelayCommand(p =>
        {
            if (p is RecentItem r) Actions?.RenameRecent(r);
        });
        RefreshDevicesCommand = new RelayCommand(() => Actions?.RefreshDevices());
        DismissFirewallHintCommand = new RelayCommand(() => Actions?.DismissFirewallHint());
        UpdateDetailsCommand = new RelayCommand(() => Actions?.ShowUpdateDetails());
        DismissUpdateCommand = new RelayCommand(() => UpdateVisible = false);
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
        OpenLogFolderCommand = new RelayCommand(() => Actions?.OpenLogFolder());
        OpenNetworkSettingsCommand = new RelayCommand(() => Actions?.OpenNetworkSettings());
        OpenNetworkStatusCommand = new RelayCommand(() => Actions?.OpenNetworkStatus());
        AllDevicesCommand = new RelayCommand(() => Page = MainPage.Devices);
    }

    public IMainActions? Actions { get; set; }

    private bool _unattendedConnect;
    /// <summary>S4-2: "Katılımsız bağlan" seçili.</summary>
    public bool UnattendedConnect
    {
        get => _unattendedConnect;
        set => Set(ref _unattendedConnect, value);
    }

    private bool _domainConnect;
    /// <summary>S6-3: katılımsız bağlanma yöntemi "Windows hesabımla" (şifre yok; Kerberos + domain grubu).</summary>
    public bool DomainConnect
    {
        get => _domainConnect;
        set
        {
            if (Set(ref _domainConnect, value))
                OnPropertyChanged(nameof(PasswordConnect));
        }
    }

    /// <summary>Radyo düğmesi için <see cref="DomainConnect"/>'in tersi.</summary>
    public bool PasswordConnect
    {
        get => !_domainConnect;
        set => DomainConnect = !value;
    }

    /// <summary>S4-2: şifre kaynağı (Bağlan sayfasındaki PasswordBox; okununca temizlenir). ViewModel şifreyi tutmaz.</summary>
    public Func<string?>? UnattendedPasswordSource { get; set; }

    /// <summary>"Katılımsız bağlan" seçiliyse şifreyi bir kez alır (alan temizlenir); değilse null.</summary>
    public string? TakeUnattendedPassword() => UnattendedConnect && !DomainConnect ? UnattendedPasswordSource?.Invoke() : null;

    public string ProductName => UiText.Product;
    public string LogoLetter => UiText.Product.Length > 0 ? UiText.Product[..1] : "?";

    // ───────────── Gezinme ─────────────
    public MainPage Page
    {
        get => _page;
        set
        {
            if (value == _page) return;
            if (_page == MainPage.Settings && Settings is { IsDirty: true } && LeavingDirtySettings != null)
            {
                LeavingDirtySettings(value); // "Değişiklikler kaydedilmedi" sheet'i; karar verilince sayfa değişir
                OnPropertyChanged(); // RadioButton seçimi geri dönsün
                return;
            }
            _page = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PageTitle));
        }
    }

    /// <summary>Kaydedilmemiş ayarlarla başka sayfaya geçilmek istendi (hedef sayfa).</summary>
    public Action<MainPage>? LeavingDirtySettings { get; set; }

    /// <summary>Kaydedilmemiş değişiklik denetimi olmadan sayfa değiştirir.</summary>
    public void ForcePage(MainPage page)
    {
        _page = page;
        OnPropertyChanged(nameof(Page));
        OnPropertyChanged(nameof(PageTitle));
    }

    public RelayCommand SelectPageCommand { get; }

    /// <summary>Ayarlar sayfasının modeli (sayfa açılınca yeniden oluşturulur).</summary>
    public SettingsViewModel? Settings
    {
        get => _settings;
        set => Set(ref _settings, value);
    }

    // ───────────── Mod rozeti (§4.11, §8 13c) ─────────────
    public bool IsLanMode
    {
        get => _isLanMode;
        set
        {
            if (Set(ref _isLanMode, value))
            {
                OnPropertyChanged(nameof(TargetPlaceholder));
                OnPropertyChanged(nameof(PageTitle));
            }
        }
    }

    public string ModeBadgeText
    {
        get => _modeBadgeText;
        set => Set(ref _modeBadgeText, value);
    }

    public string ModeBadgeTip
    {
        get => _modeBadgeTip;
        set => Set(ref _modeBadgeTip, value);
    }

    public string PageTitle => Page switch
    {
        MainPage.Connect => "Bağlan",
        MainPage.Devices => "Cihazlar",
        MainPage.Settings => "Ayarlar",
        MainPage.History => "Oturum geçmişi",
        _ => "Bu bilgisayar",
    };

    // ───────────── Bu bilgisayar ─────────────
    public HostState HostState
    {
        get => _hostState;
        set
        {
            if (Set(ref _hostState, value)) HostChanged();
        }
    }

    public string? MyId
    {
        get => _myId;
        set
        {
            if (Set(ref _myId, value))
            {
                OnPropertyChanged(nameof(MyIdText));
                OnPropertyChanged(nameof(MyIdAutomationName));
            }
        }
    }

    public string MyIdText => UiText.FormatId(MyId);
    public string MyIdAutomationName => $"ID'niz: {MyIdText}";

    public ErrorText? HostError
    {
        get => _hostError;
        set
        {
            if (Set(ref _hostError, value)) HostChanged();
        }
    }

    public string HostErrorCode
    {
        get => _hostErrorCode;
        set => Set(ref _hostErrorCode, value);
    }

    public int CooldownMinutes
    {
        get => _cooldownMinutes;
        set
        {
            if (Set(ref _cooldownMinutes, value)) HostChanged();
        }
    }

    public SessionViewModel? Session
    {
        get => _session;
        set
        {
            if (Set(ref _session, value)) OnPropertyChanged(nameof(InSession));
        }
    }

    public bool InSession => Session != null;

    private string? _moreSessions;

    /// <summary>S5-4: ilk kişiden sonra bağlı olanlar ("ve 1 kişi daha bağlı"); tek kişide null.</summary>
    public string? MoreSessionsText
    {
        get => _moreSessions;
        set
        {
            if (Set(ref _moreSessions, value)) OnPropertyChanged(nameof(DisconnectLabel));
        }
    }

    /// <summary>Ana penceredeki kesme düğmesi: birden fazla kişi bağlıyken hepsini keser.</summary>
    public string DisconnectLabel => MoreSessionsText != null ? "Hepsini kes" : "Bağlantıyı kes";

    /// <summary>ID soluk mu (bağlanılıyor / yeniden bağlanılıyor / hata).</summary>
    public bool IdDim => HostState is HostState.Starting or HostState.Reconnecting or HostState.Error or HostState.NeedsSetup or HostState.NoNetwork
        or HostState.Managed;

    public PillKind PillKind => HostState switch
    {
        HostState.Ready => PillKind.Success,
        HostState.Starting or HostState.Reconnecting => PillKind.Busy,
        HostState.Error => PillKind.Danger,
        HostState.ConsentPending => PillKind.Accent,
        HostState.InSession => PillKind.Danger,
        HostState.Cooldown or HostState.NeedsSetup or HostState.NoNetwork => PillKind.Warning,
        _ => PillKind.Neutral,
    };

    public string PillText => HostState switch
    {
        HostState.Ready => "Bağlantı bekleniyor",
        HostState.Starting => "Bağlanılıyor…",
        HostState.Reconnecting => "Yeniden bağlanılıyor…",
        HostState.Error => "Bağlanamıyor",
        HostState.ConsentPending => "Biri bağlanmak istiyor",
        HostState.InSession => "Bağlı",
        HostState.Cooldown => "Yeni istekler durduruldu",
        HostState.NeedsSetup => "Kurulum gerekli",
        HostState.NoNetwork => "Ağ bağlantısı yok",
        HostState.Managed => "Gelen bağlantılar kapalı",
        _ => "",
    };

    /// <summary>Tek cümlelik durum açıklaması (BodyLarge).</summary>
    public string HostSentence => HostState switch
    {
        HostState.Starting => IsLanMode ? "Hazırlanıyor…" : "Sunucuya bağlanılıyor…",
        HostState.Reconnecting => "Bağlantı koptu; birkaç saniye içinde yeniden denenecek.",
        HostState.Error => "Arka planda yeniden deneniyor…",
        HostState.ConsentPending => "Ekranınızda bir onay penceresi açıldı. Karar verene kadar kimse bağlanamaz.",
        HostState.NeedsSetup => "Sunucu bilgileri girilmemiş. Ayarlar > Bağlantı'dan sunucuyu ayarlayın.",
        HostState.NoNetwork => "Bir Wi-Fi veya kablolu ağa bağlanın. Bağlanınca otomatik devam eder.",
        HostState.Managed => "Kurumunuz bu bilgisayara gelen bağlantıları kapattı. Başka bir bilgisayara yine bağlanabilirsiniz.",
        _ => "Destek almak için bu numarayı destek veren kişiye söyleyin.",
    };

    public string CooldownText =>
        $"Art arda 3 isteği reddettiniz. Yeni bağlantı istekleri 10 dakika boyunca otomatik reddedilecek (kalan {Math.Max(1, CooldownMinutes)} dk).";

    /// <summary>Kenar çubuğu "Bu bilgisayar" noktası: "danger" (oturum/hata), "accent" (istek bekliyor), "" yok.</summary>
    public string HostBadge => HostState switch
    {
        HostState.InSession or HostState.Error => "danger",
        HostState.ConsentPending => "accent",
        _ => "",
    };

    private void HostChanged()
    {
        OnPropertyChanged(nameof(IdDim));
        OnPropertyChanged(nameof(PillKind));
        OnPropertyChanged(nameof(PillText));
        OnPropertyChanged(nameof(HostSentence));
        OnPropertyChanged(nameof(CooldownText));
        OnPropertyChanged(nameof(HostBadge));
    }

    public string CopyLabel
    {
        get => _copyLabel;
        set => Set(ref _copyLabel, value);
    }

    /// <summary>Kısa bilgi ("Bağlantı isteği geri çekildi.", "Dosya alındı: …"); null = yok.</summary>
    public string? Notice
    {
        get => _notice;
        set => Set(ref _notice, value);
    }

    /// <summary>
    /// Bu bilgisayar kartındaki engellemeyen uyarı (ör. UDP 45100 başka programda: otomatik bulma kapalı); null = yok.
    /// Bağlantı kabul etme sürer; yalnızca bulunabilirlik etkilenir.
    /// </summary>
    public ErrorText? HostWarning
    {
        get => _hostWarning;
        set => Set(ref _hostWarning, value);
    }

    public bool ShowFirewallHint
    {
        get => _showFirewallHint;
        set => Set(ref _showFirewallHint, value);
    }

    /// <summary>Yerel ağ modunda bağlı ağ Windows'ta "Ortak": engellemeyen ipucu (S3-12, <see cref="Logic.PublicNetworkHint"/>).</summary>
    public bool ShowPublicNetworkHint
    {
        get => _showPublicNetworkHint;
        set => Set(ref _showPublicNetworkHint, value);
    }

    public string PublicNetworkHintText => Logic.PublicNetworkHint.Text;

    public RelayCommand CopyIdCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand ShowConsentCommand { get; }
    public RelayCommand RetryHostCommand { get; }
    public RelayCommand OpenConnectionSettingsCommand { get; }
    public RelayCommand DismissFirewallHintCommand { get; }
    public RelayCommand DismissNoticeCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand OpenNetworkSettingsCommand { get; }
    public RelayCommand OpenNetworkStatusCommand { get; }

    // ───────────── Bağlan ─────────────
    public string TargetPlaceholder => IsLanMode ? "ID, IP adresi veya bilgisayar adı" : "123 456 789";

    public string TargetText
    {
        get => _targetText;
        set
        {
            if (Set(ref _targetText, value)) TargetError = null;
        }
    }

    public string? TargetError
    {
        get => _targetError;
        set => Set(ref _targetError, value);
    }

    /// <summary>Viewer açılmadan önceki hata (bilinen cihazlar dosyası açılamadı) — Bağlan sayfasının üstünde.</summary>
    public ErrorText? ConnectError
    {
        get => _connectError;
        set => Set(ref _connectError, value);
    }

    public ObservableCollection<LanDeviceItem> Devices { get; } = [];

    public string DevicesHeader => $"Bu ağdaki cihazlar · {Devices.Count}";
    public bool HasDevices => Devices.Count > 0;

    private LanDeviceItem? _selectedDevice;

    /// <summary>Seçili cihaz; liste her saniye yenilenirken ID ile korunur.</summary>
    public LanDeviceItem? SelectedDevice
    {
        get => _selectedDevice;
        set => Set(ref _selectedDevice, value);
    }

    public void SetDevices(IEnumerable<LanDeviceItem> items)
    {
        var keep = SelectedDevice?.Id;
        Devices.Clear();
        foreach (var d in items) Devices.Add(d);
        SelectedDevice = keep == null ? null : Devices.FirstOrDefault(d => d.Id == keep);
        OnPropertyChanged(nameof(DevicesHeader));
        OnPropertyChanged(nameof(HasDevices));
    }

    public bool IsScanning
    {
        get => _isScanning;
        set => Set(ref _isScanning, value);
    }

    public ErrorText? DiscoveryError
    {
        get => _discoveryError;
        set => Set(ref _discoveryError, value);
    }

    public RelayCommand ConnectCommand { get; }
    public RelayCommand ConnectDeviceCommand { get; }
    public RelayCommand RefreshDevicesCommand { get; }
    public RelayCommand AllDevicesCommand { get; }

    // ───────────── Cihazlar ─────────────
    private readonly List<RecentItem> _allRecent = [];

    public ObservableCollection<RecentItem> Recent { get; } = [];
    public ObservableCollection<RecentItem> RecentTop { get; } = [];

    public bool HasRecent => _allRecent.Count > 0;
    public bool ShowSearch => _allRecent.Count >= 8;

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value)) ApplyRecentFilter();
        }
    }

    public void SetRecent(IEnumerable<RecentItem> items)
    {
        _allRecent.Clear();
        _allRecent.AddRange(items);
        RecentTop.Clear();
        foreach (var r in _allRecent.Take(3)) RecentTop.Add(r);
        ApplyRecentFilter();
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(ShowSearch));
    }

    private void ApplyRecentFilter()
    {
        Recent.Clear();
        var q = Search.Trim();
        var digits = new string(q.Where(char.IsAsciiDigit).ToArray());
        foreach (var r in _allRecent)
        {
            if (q.Length == 0
                || r.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || (digits.Length > 0 && r.Device.Id.Contains(digits, StringComparison.Ordinal)))
                Recent.Add(r);
        }
    }

    public RelayCommand ConnectRecentCommand { get; }
    public RelayCommand RemoveRecentCommand { get; }
    public RelayCommand CopyRecentIdCommand { get; }
    public RelayCommand RenameRecentCommand { get; }

    // ───────────── Güncelleme kutusu ─────────────
    public bool UpdateVisible
    {
        get => _updateVisible;
        set => Set(ref _updateVisible, value);
    }

    public bool UpdateMandatory
    {
        get => _updateMandatory;
        set => Set(ref _updateMandatory, value);
    }

    public string UpdateVersion
    {
        get => _updateVersion;
        set => Set(ref _updateVersion, value);
    }

    public RelayCommand UpdateDetailsCommand { get; }
    public RelayCommand DismissUpdateCommand { get; }

    // ───────────── Sheet ─────────────
    /// <summary>Açık sheet (MessageSheetViewModel / KeyChangedViewModel); null = yok. Açıkken alttaki içerik pasif.</summary>
    public object? Sheet
    {
        get => _sheet;
        set
        {
            if (Set(ref _sheet, value)) OnPropertyChanged(nameof(NoSheet));
        }
    }

    public bool NoSheet => Sheet == null;
}
