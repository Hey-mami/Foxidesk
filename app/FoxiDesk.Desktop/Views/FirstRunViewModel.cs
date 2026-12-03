using System.Globalization;
using FoxiDesk.Core.Config;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

public enum FirstRunStep { Mode, Firewall, Server, Name, Ready }

/// <summary>
/// İlk kurulum sihirbazı (§5.1): mod seçimi (yerel ağ varsayılan) → güvenlik duvarı ön bilgisi / sunucu bilgileri →
/// görünen ad (boş başlar, W-6) → hazır. S3-6: sunucu adımı bağlantı kodu (<c>FOXI1:</c>) ister (2c–2e); panoda geçerli
/// kod varsa yalnızca ÖNERİLİR ("Kullan"), kendiliğinden uygulanmaz. "Kodunuz yok mu?" ile elle giriş açılır.
/// </summary>
public sealed class FirstRunViewModel : ObservableObject
{
    private FirstRunStep _step = FirstRunStep.Mode;
    private ConnectionMode _mode = ConnectionMode.Lan;
    private string _relayHost = "";
    private string _relayPort = "8443";
    private string _relayPin = "";
    private string? _relayHostError;
    private string? _relayPortError;
    private string? _relayPinError;
    private string _displayName = "";
    private string? _myId;
    private string _codeText = "";
    private ConnectionCodeResult? _code;
    private string? _clipboardCode;
    private bool _manualEntry;
    private bool _modeTouched;

    public FirstRunViewModel()
    {
        NextCommand = new RelayCommand(Next, () => CanContinue);
        BackCommand = new RelayCommand(Back, () => Step != FirstRunStep.Mode && Step != FirstRunStep.Ready);
        SkipCommand = new RelayCommand(() =>
        {
            DisplayName = "";
            Step = FirstRunStep.Ready;
        });
        UseClipboardCommand = new RelayCommand(() =>
        {
            if (ClipboardCode is { } c) ConnectionCodeText = c;
        });
        ManualEntryCommand = new RelayCommand(() => ManualEntry = true);
        CodeEntryCommand = new RelayCommand(() => ManualEntry = false);
    }

    public string ProductName => UiText.Product;
    public string WelcomeTitle => $"{UiText.Product}'e hoş geldiniz";

    public FirstRunStep Step
    {
        get => _step;
        set
        {
            if (Set(ref _step, value))
            {
                OnPropertyChanged(nameof(StepLabel));
                OnPropertyChanged(nameof(PrimaryText));
                OnContinueChanged();
            }
        }
    }

    public string StepLabel => Step switch
    {
        FirstRunStep.Mode => "1 / 3",
        FirstRunStep.Firewall or FirstRunStep.Server => "2 / 3",
        FirstRunStep.Name => "3 / 3",
        _ => "",
    };

    public string PrimaryText => Step switch
    {
        FirstRunStep.Firewall => "Anladım, devam",
        FirstRunStep.Ready => "Başla",
        _ => "Devam",
    };

    public ConnectionMode Mode
    {
        get => _mode;
        set
        {
            if (Set(ref _mode, value)) _modeTouched = true;
        }
    }

    // ── S3-6: bağlantı kodu (2c–2e)

    /// <summary>Panoyu okuyan işlev (pencere verir; testlerde sahte). null = pano denetlenmez.</summary>
    public Func<string?>? ClipboardReader { get; set; }

    /// <summary>Kullanıcının yapıştırdığı/yazdığı kod. Her değişiklikte çözümlenir.</summary>
    public string ConnectionCodeText
    {
        get => _codeText;
        set
        {
            if (!Set(ref _codeText, value)) return;
            var t = value.Trim();
            // Yazmaya yeni başlandıysa ("FOX") henüz hata gösterme.
            _code = t.Length == 0 || (t.Length < ConnectionCode.Prefix.Length && ConnectionCode.Prefix.StartsWith(t, StringComparison.Ordinal))
                ? null
                : ConnectionCode.Parse(t);
            OnPropertyChanged(nameof(CodeValid));
            OnPropertyChanged(nameof(CodeError));
            OnPropertyChanged(nameof(CodeEndpoint));
            OnPropertyChanged(nameof(SummaryHost));
            OnPropertyChanged(nameof(SummaryPort));
            OnPropertyChanged(nameof(SummaryId));
            OnPropertyChanged(nameof(ShowClipboardOffer));
            OnContinueChanged();
        }
    }

    public RelayEndpoint? CodeEndpoint => _code is { IsValid: true } r ? r.Endpoint : null;
    public bool CodeValid => CodeEndpoint != null;

    /// <summary>Satır içi hata (2e); boşken ya da yazmaya yeni başlanmışken null.</summary>
    public string? CodeError => _code is { IsValid: false } r ? r.Message : null;

    public string SummaryHost => CodeEndpoint?.Host ?? "";
    public string SummaryPort => CodeEndpoint?.Port.ToString(CultureInfo.InvariantCulture) ?? "";
    public string SummaryId => CodeEndpoint is { } e ? UiText.ShortFingerprint(e.PinSpkiSha256Hex) + " …" : "";

    /// <summary>Panodaki geçerli kod (yalnızca öneri için).</summary>
    public string? ClipboardCode
    {
        get => _clipboardCode;
        private set
        {
            if (Set(ref _clipboardCode, value)) OnPropertyChanged(nameof(ShowClipboardOffer));
        }
    }

    public bool ShowClipboardOffer =>
        ClipboardCode != null && !string.Equals(ClipboardCode, ConnectionCodeText.Trim(), StringComparison.Ordinal);

    /// <summary>"Kodunuz yok mu?" → elle giriş (sunucu adresi, port, kimlik).</summary>
    public bool ManualEntry
    {
        get => _manualEntry;
        set
        {
            if (Set(ref _manualEntry, value)) OnContinueChanged();
        }
    }

    public RelayCommand UseClipboardCommand { get; }
    public RelayCommand ManualEntryCommand { get; }
    public RelayCommand CodeEntryCommand { get; }

    /// <summary>Devam düğmesi etkin mi (sunucu adımında kod geçerli olmalı; elle girişte doğrulama Devam'da yapılır).</summary>
    public bool CanContinue => Step != FirstRunStep.Server || ManualEntry || CodeValid;

    /// <summary>Devam pasifken nedeni (2c); hata metni zaten görünüyorsa tekrar edilmez.</summary>
    public string? ContinueHint => CanContinue || CodeError != null ? null : "Devam etmek için bağlantı kodunu yapıştırın.";

    private void OnContinueChanged()
    {
        OnPropertyChanged(nameof(CanContinue));
        OnPropertyChanged(nameof(ContinueHint));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Panoyu denetler (pencere etkinleşince). Geçerli kod varsa yalnızca öneri gösterilir; ilk adımda kullanıcı henüz
    /// seçim yapmadıysa "Firma sunucusu ile" önceden seçilir (2a). Kod alana kendiliğinden yazılmaz.
    /// </summary>
    public void CheckClipboard()
    {
        string? text;
        try
        {
            text = ClipboardReader?.Invoke();
        }
        catch (Exception)
        {
            text = null; // pano başka bir süreçte kilitli olabilir
        }
        var code = ConnectionCode.IsValidCode(text) ? text!.Trim() : null;
        ClipboardCode = code;
        if (code != null && Step == FirstRunStep.Mode && !_modeTouched && _mode != ConnectionMode.Relay)
        {
            _mode = ConnectionMode.Relay;
            OnPropertyChanged(nameof(Mode));
        }
    }

    public string RelayHost
    {
        get => _relayHost;
        set
        {
            if (Set(ref _relayHost, value)) RelayHostError = null;
        }
    }

    public string RelayPort
    {
        get => _relayPort;
        set
        {
            if (Set(ref _relayPort, value)) RelayPortError = null;
        }
    }

    public string RelayPin
    {
        get => _relayPin;
        set
        {
            if (Set(ref _relayPin, value)) RelayPinError = null;
        }
    }

    public string? RelayHostError
    {
        get => _relayHostError;
        set => Set(ref _relayHostError, value);
    }

    public string? RelayPortError
    {
        get => _relayPortError;
        set => Set(ref _relayPortError, value);
    }

    public string? RelayPinError
    {
        get => _relayPinError;
        set => Set(ref _relayPinError, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set => Set(ref _displayName, value);
    }

    /// <summary>Hazır adımında gösterilen ID (yerel ağda hemen bilinir; sunucuda kayıttan sonra).</summary>
    public string? MyId
    {
        get => _myId;
        set
        {
            if (Set(ref _myId, value)) OnPropertyChanged(nameof(MyIdText));
        }
    }

    public string MyIdText => UiText.FormatId(MyId);

    public RelayCommand NextCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand SkipCommand { get; }

    /// <summary>Sihirbaz bitti (Başla): ayarlar uygulanabilir.</summary>
    public event Action? Completed;

    private void Next()
    {
        switch (Step)
        {
            case FirstRunStep.Mode:
                Step = Mode == ConnectionMode.Lan ? FirstRunStep.Firewall : FirstRunStep.Server;
                break;
            case FirstRunStep.Firewall:
                Step = FirstRunStep.Name;
                break;
            case FirstRunStep.Server:
                if (ValidateServer()) Step = FirstRunStep.Name;
                break;
            case FirstRunStep.Name:
                Step = FirstRunStep.Ready;
                break;
            case FirstRunStep.Ready:
                Completed?.Invoke();
                break;
        }
    }

    private void Back()
    {
        Step = Step switch
        {
            FirstRunStep.Firewall or FirstRunStep.Server => FirstRunStep.Mode,
            FirstRunStep.Name => Mode == ConnectionMode.Lan ? FirstRunStep.Firewall : FirstRunStep.Server,
            _ => Step,
        };
    }

    private bool ValidateServer()
    {
        if (!ManualEntry) return CodeValid;
        RelayHostError = AppSettings.IsValidRelayHost(RelayHost.Trim()) ? null : "Geçerli bir sunucu adı veya IP adresi girin.";
        RelayPortError = int.TryParse(RelayPort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var p)
                         && p is > 0 and <= 65535 ? null : "Port 1 ile 65535 arasında olmalı.";
        RelayPinError = AppSettings.IsValidPin(AppSettings.NormalizePin(RelayPin)) ? null : "Sunucu kimliği tam olarak 64 onaltılık karakter (0-9, a-f) olmalı.";
        return RelayHostError == null && RelayPortError == null && RelayPinError == null;
    }

    /// <summary>Seçimleri ayarlara yazar (kaydetmez).</summary>
    public void ApplyTo(AppSettings s)
    {
        s.ConnectionMode = Mode;
        if (Mode == ConnectionMode.Relay && !ManualEntry && CodeEndpoint is { } e)
        {
            s.RelayHost = e.Host;
            s.RelayPort = e.Port;
            s.RelayPin = e.PinSpkiSha256Hex;
        }
        else if (Mode == ConnectionMode.Relay)
        {
            s.RelayHost = RelayHost.Trim();
            s.RelayPort = int.Parse(RelayPort.Trim(), CultureInfo.InvariantCulture);
            s.RelayPin = AppSettings.NormalizePin(RelayPin);
        }
        s.DisplayName = DisplayName.Trim();
        if (Mode == ConnectionMode.Lan) s.LanFirewallHintDismissed = true; // ön bilgi sihirbazda gösterildi
    }
}
