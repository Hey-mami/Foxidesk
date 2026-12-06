using System.Collections.ObjectModel;
using System.Reflection;
using FoxiDesk.Core.Policy;
using FoxiDesk.Core.Update;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

public enum SettingsSection { General, Connection, Security, Updates, About }

public sealed class BlockedItem(string fingerprint, string shortText, string when)
{
    public string Fingerprint { get; } = fingerprint;
    public string ShortText { get; } = shortText;
    public string When { get; } = when;
}

/// <summary>
/// Ayarlar sayfası (§5.7): Genel · Bağlantı · Güvenlik · Güncellemeler · Hakkında. Değişiklik olunca alt çubukta
/// [Vazgeç] [Kaydet]. Doğrulama satır içi (WinForms SettingsForm ile aynı kurallar); hatalı bölüm segmentte nokta alır.
/// Tema/vurgu seçimi anında önizlenir, Vazgeç'te geri alınır.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _source;
    private SettingsSection _section;
    private ThemeChoice _theme;
    private AccentChoice _accent;
    private string _displayName;
    private KeyboardMode _keyboardMode;
    private int _maxViewers;
    private ConnectionMode _mode;
    private string _relayHost;
    private string _relayPort;
    private string _relayPin;
    private string _updateUrl;
    private string _updateChannel;
    private string? _relayHostError;
    private string? _relayPortError;
    private string? _relayPinError;
    private string? _updateUrlError;
    private bool _showAdvanced;
    private readonly List<string> _blocked;

    public SettingsViewModel(AppSettings s, string? localAddress, HostPolicy? policy = null)
    {
        _source = s;
        Policy = policy ?? HostPolicy.None;
        _theme = s.Theme;
        _accent = s.EffectiveAccent;
        _displayName = s.DisplayName;
        _keyboardMode = s.KeyboardMode;
        _maxViewers = s.MaxViewers;
        _mode = s.Mode;
        _relayHost = s.RelayHost;
        _relayPort = s.RelayPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _relayPin = s.RelayPin;
        _updateUrl = s.UpdateBaseUrl;
        _updateChannel = s.UpdateChannel;
        _blocked = [.. s.BlockedFingerprints];
        _showAdvanced = s.Mode == ConnectionMode.Relay;
        LocalAddress = localAddress;
        RebuildBlocked();
        SaveCommand = new RelayCommand(() => Actions?.SaveSettings(this), () => IsDirty);
        CancelCommand = new RelayCommand(Revert, () => IsDirty);
        UnblockCommand = new RelayCommand(p =>
        {
            if (p is BlockedItem b)
            {
                _blocked.RemoveAll(f => string.Equals(f, b.Fingerprint, StringComparison.OrdinalIgnoreCase));
                RebuildBlocked();
                Changed();
            }
        });
        ToggleAdvancedCommand = new RelayCommand(() => ShowAdvanced = !ShowAdvanced);
        OpenLogFolderCommand = new RelayCommand(() => Actions?.OpenLogFolder());
        ManageUnattendedCommand = new RelayCommand(() => ManageUnattended?.Invoke(), () => Unattended?.CanManage == true);
        InstallServiceCommand = new RelayCommand(() => InstallService?.Invoke(), () => Unattended?.CanInstall == true);
    }

    public IMainActions? Actions { get; set; }

    private UnattendedSettingsSummary? _unattended;
    /// <summary>S4-2: Güvenlik › Katılımsız erişim özeti (servis durum dosyasından; null = gösterilmez).</summary>
    public UnattendedSettingsSummary? Unattended
    {
        get => _unattended;
        set => Set(ref _unattended, value);
    }

    /// <summary>Yönetici (UAC) penceresini açar: katılımsız erişimi aç/kapat, şifre, izin listesi.</summary>
    public Action? ManageUnattended { get; set; }

    /// <summary>Servisi kurar (UAC).</summary>
    public Action? InstallService { get; set; }

    public RelayCommand ManageUnattendedCommand { get; }
    public RelayCommand InstallServiceCommand { get; }

    public SettingsSection Section
    {
        get => _section;
        set => Set(ref _section, value);
    }

    // ── Genel
    public ThemeChoice Theme
    {
        get => _theme;
        set
        {
            if (Set(ref _theme, value)) AppearanceChanged();
        }
    }

    public AccentChoice Accent
    {
        get => _accent;
        set
        {
            if (Set(ref _accent, value)) AppearanceChanged();
        }
    }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (Set(ref _displayName, value)) Changed();
        }
    }

    public KeyboardMode KeyboardMode
    {
        get => _keyboardMode;
        set
        {
            if (Set(ref _keyboardMode, value)) Changed();
        }
    }

    /// <summary>
    /// S5-4: aynı anda bağlanabilecek en fazla kişi (1–4). Her bağlantı ayrı onaylanır. S6-2: ilke tanımlıysa ilkenin değeri
    /// gösterilir ve değiştirilemez; kullanıcının kendi seçimi dosyada korunur (ilke kalkınca geri gelir).
    /// </summary>
    public int MaxViewers
    {
        get => Policy.MaxViewers ?? _maxViewers;
        set
        {
            if (MaxViewersLocked) return;
            if (Set(ref _maxViewers, Math.Clamp(value, 1, FoxiDesk.Core.Net.HostAgent.MaxSessionsLimit))) Changed();
        }
    }

    // ── S6-2: kurum ilkeleri (Grup İlkesi)
    /// <summary>Bu bilgisayar için okunan merkezi ilke (yoksa <see cref="HostPolicy.None"/>).</summary>
    public HostPolicy Policy { get; }

    public bool IsManaged => Policy.IsManaged;
    public bool MaxViewersLocked => Policy.MaxViewers is not null;
    public bool MaxViewersEditable => !MaxViewersLocked;

    /// <summary>Kilitli ayarın altındaki not.</summary>
    public string ManagedNote => "Bu ayar kurumunuz tarafından yönetiliyor.";

    /// <summary>Güvenlik › Kurum ilkeleri kartı: tanımlı ilkeler ("Dosya alabilir: kapalı").</summary>
    public IReadOnlyList<string> PolicyLines => Policy.Describe();

    public string PolicyIntro =>
        "Bu bilgisayardaki bazı ayarlar kurumunuz (BT yöneticiniz) tarafından yönetiliyor ve burada değiştirilemez:";

    // ── Bağlantı
    public ConnectionMode Mode
    {
        get => _mode;
        set
        {
            if (Set(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsRelay));
                OnPropertyChanged(nameof(ModeChanged));
                if (value == ConnectionMode.Relay) ShowAdvanced = true;
                Changed();
            }
        }
    }

    public bool IsRelay => Mode == ConnectionMode.Relay;
    public bool ModeChanged => Mode != _source.Mode;
    public string? LocalAddress { get; }
    public string LocalAddressText => LocalAddress is { } a ? $"Bu bilgisayarın adresi: {a}" : "Bu bilgisayarın ağ adresi bulunamadı.";
    public string ServerSummary => _source.IsRelayConfigured
        ? $"{_source.RelayHost}:{_source.RelayPort} · kimlik {UiText.ShortFingerprint(_source.RelayPin)}"
        : "Sunucu ayarlanmamış.";

    public bool ShowAdvanced
    {
        get => _showAdvanced;
        set => Set(ref _showAdvanced, value);
    }

    public string RelayHost
    {
        get => _relayHost;
        set
        {
            if (Set(ref _relayHost, value))
            {
                RelayHostError = null;
                Changed();
            }
        }
    }

    public string RelayPort
    {
        get => _relayPort;
        set
        {
            if (Set(ref _relayPort, value))
            {
                RelayPortError = null;
                Changed();
            }
        }
    }

    public string RelayPin
    {
        get => _relayPin;
        set
        {
            if (Set(ref _relayPin, value))
            {
                RelayPinError = null;
                Changed();
            }
        }
    }

    public string? RelayHostError
    {
        get => _relayHostError;
        set
        {
            if (Set(ref _relayHostError, value)) OnPropertyChanged(nameof(ConnectionHasError));
        }
    }

    public string? RelayPortError
    {
        get => _relayPortError;
        set
        {
            if (Set(ref _relayPortError, value)) OnPropertyChanged(nameof(ConnectionHasError));
        }
    }

    public string? RelayPinError
    {
        get => _relayPinError;
        set
        {
            if (Set(ref _relayPinError, value)) OnPropertyChanged(nameof(ConnectionHasError));
        }
    }

    public bool ConnectionHasError => RelayHostError != null || RelayPortError != null || RelayPinError != null;

    // ── Güvenlik
    public ObservableCollection<BlockedItem> Blocked { get; } = [];
    public bool HasBlocked => Blocked.Count > 0;

    private void RebuildBlocked()
    {
        Blocked.Clear();
        foreach (var f in _blocked)
        {
            var when = _source.BlockedAt.TryGetValue(f.ToLowerInvariant(), out var at)
                ? "Engellendi: " + at.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"))
                : "Engellendi";
            Blocked.Add(new BlockedItem(f, UiText.ShortFingerprint(f), when));
        }
        OnPropertyChanged(nameof(HasBlocked));
    }

    // ── Güncellemeler
    public string UpdateUrl
    {
        get => _updateUrl;
        set
        {
            if (Set(ref _updateUrl, value))
            {
                UpdateUrlError = null;
                Changed();
            }
        }
    }

    public string? UpdateUrlError
    {
        get => _updateUrlError;
        set => Set(ref _updateUrlError, value);
    }

    public bool UpdateBeta
    {
        get => _updateChannel == UpdateChannels.Beta;
        set
        {
            var ch = value ? UpdateChannels.Beta : UpdateChannels.Stable;
            if (ch == _updateChannel) return;
            _updateChannel = ch;
            OnPropertyChanged();
            Changed();
        }
    }

    // ── Hakkında
    public string ProductName => UiText.Product;
    public string VersionText => $"Sürüm {AppVersion()}";

    public static string AppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(SettingsViewModel).Assembly;
        var v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        var plus = v.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? v[..plus] : v;
    }

    // ── Kaydet / Vazgeç
    private bool _dirty;

    public bool IsDirty
    {
        get => _dirty;
        private set => Set(ref _dirty, value);
    }

    public RelayCommand SaveCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand UnblockCommand { get; }
    public RelayCommand ToggleAdvancedCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }

    /// <summary>Kaydedilmemiş değişiklik var mı: form ayarlardaki değerlerden farklı mı (değer geri yazılınca alt çubuk kaybolur).</summary>
    private void Changed() => IsDirty = DiffersFromSource();

    private bool DiffersFromSource() =>
        Theme != _source.Theme
        || Accent != _source.EffectiveAccent
        || !string.Equals(DisplayName, _source.DisplayName, StringComparison.Ordinal)
        || KeyboardMode != _source.KeyboardMode
        || _maxViewers != _source.MaxViewers
        || Mode != _source.Mode
        || !string.Equals(RelayHost, _source.RelayHost, StringComparison.Ordinal)
        || !string.Equals(RelayPort, _source.RelayPort.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        || !string.Equals(RelayPin, _source.RelayPin, StringComparison.Ordinal)
        || !string.Equals(UpdateUrl, _source.UpdateBaseUrl, StringComparison.Ordinal)
        || !string.Equals(_updateChannel, _source.UpdateChannel, StringComparison.Ordinal)
        || !_blocked.SequenceEqual(_source.BlockedFingerprints, StringComparer.OrdinalIgnoreCase);

    private void AppearanceChanged()
    {
        Actions?.PreviewAppearance(Theme, Accent);
        Changed();
    }

    /// <summary>Formu ayarlardaki değerlere döndürür (tema önizlemesi de geri alınır).</summary>
    public void Revert()
    {
        Theme = _source.Theme;
        Accent = _source.EffectiveAccent;
        DisplayName = _source.DisplayName;
        KeyboardMode = _source.KeyboardMode;
        MaxViewers = _source.MaxViewers;
        Mode = _source.Mode;
        RelayHost = _source.RelayHost;
        RelayPort = _source.RelayPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        RelayPin = _source.RelayPin;
        UpdateUrl = _source.UpdateBaseUrl;
        UpdateBeta = _source.UpdateChannel == UpdateChannels.Beta;
        _blocked.Clear();
        _blocked.AddRange(_source.BlockedFingerprints);
        RebuildBlocked();
        RelayHostError = RelayPortError = RelayPinError = UpdateUrlError = null;
        IsDirty = false;
    }

    /// <summary>Doğrular; geçerliyse ayarlara yazar (kaydetmez) ve true döner. Hata varsa ilgili bölüme geçer.</summary>
    public bool TryApply(AppSettings target)
    {
        var relay = Mode == ConnectionMode.Relay;
        var host = RelayHost.Trim();
        var pin = AppSettings.NormalizePin(RelayPin);
        var portOk = int.TryParse(RelayPort.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port)
                     && port is > 0 and <= 65535;
        RelayHostError = relay && !AppSettings.IsValidRelayHost(host) ? "Geçerli bir sunucu adı veya IP adresi girin." : null;
        RelayPortError = relay && !portOk ? "Port 1 ile 65535 arasında olmalı." : null;
        RelayPinError = relay && !AppSettings.IsValidPin(pin) ? "Sunucu kimliği tam olarak 64 onaltılık karakter (0-9, a-f) olmalı." : null;
        var url = UpdateUrl.Trim();
        UpdateUrlError = url.Length > 0 && !AppSettings.IsValidUpdateUrl(url) ? "Adres https:// ile başlamalı." : null;
        if (ConnectionHasError)
        {
            Section = SettingsSection.Connection;
            ShowAdvanced = true;
            return false;
        }
        if (UpdateUrlError != null)
        {
            Section = SettingsSection.Updates;
            return false;
        }

        target.ConnectionMode = Mode;
        if (relay)
        {
            target.RelayHost = host;
            target.RelayPort = port;
            target.RelayPin = pin;
        }
        target.DisplayName = DisplayName.Trim(); // boş olabilir (W-6)
        target.KeyboardMode = KeyboardMode;
        target.MaxViewers = _maxViewers; // S6-2: ilke değeri kullanıcı ayarına yazılmaz
        foreach (var f in target.BlockedFingerprints.ToList())
            if (!_blocked.Contains(f, StringComparer.OrdinalIgnoreCase)) target.Unblock(f);
        target.UpdateBaseUrl = url;
        target.UpdateChannel = _updateChannel;
        target.Theme = Theme;
        // Varsayılan vurgu seçiliyse kaydetme (ürün kararı değişince yeni varsayılan gelsin).
        target.Accent = Accent == AppSettings.DefaultAccent && target.Accent is null ? null : Accent;
        IsDirty = false;
        return true;
    }
}
