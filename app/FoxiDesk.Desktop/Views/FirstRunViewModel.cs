using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

public enum FirstRunStep { Mode, Firewall, Server, Name, Ready }

/// <summary>
/// İlk kurulum sihirbazı (§5.1): mod seçimi (yerel ağ varsayılan) → güvenlik duvarı ön bilgisi / sunucu bilgileri →
/// görünen ad (boş başlar, W-6) → hazır. Bağlantı kodu (FOXI1:) Core'da henüz yok (S3-6): sunucu bilgileri elle girilir.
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

    public FirstRunViewModel()
    {
        NextCommand = new RelayCommand(Next);
        BackCommand = new RelayCommand(Back, () => Step != FirstRunStep.Mode && Step != FirstRunStep.Ready);
        SkipCommand = new RelayCommand(() =>
        {
            DisplayName = "";
            Step = FirstRunStep.Ready;
        });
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
        set => Set(ref _mode, value);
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
        RelayHostError = AppSettings.IsValidRelayHost(RelayHost.Trim()) ? null : "Geçerli bir sunucu adı veya IP adresi girin.";
        RelayPortError = int.TryParse(RelayPort.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p)
                         && p is > 0 and <= 65535 ? null : "Port 1 ile 65535 arasında olmalı.";
        RelayPinError = AppSettings.IsValidPin(AppSettings.NormalizePin(RelayPin)) ? null : "Sunucu kimliği tam olarak 64 onaltılık karakter (0-9, a-f) olmalı.";
        return RelayHostError == null && RelayPortError == null && RelayPinError == null;
    }

    /// <summary>Seçimleri ayarlara yazar (kaydetmez).</summary>
    public void ApplyTo(AppSettings s)
    {
        s.ConnectionMode = Mode;
        if (Mode == ConnectionMode.Relay)
        {
            s.RelayHost = RelayHost.Trim();
            s.RelayPort = int.Parse(RelayPort.Trim(), System.Globalization.CultureInfo.InvariantCulture);
            s.RelayPin = AppSettings.NormalizePin(RelayPin);
        }
        s.DisplayName = DisplayName.Trim();
        if (Mode == ConnectionMode.Lan) s.LanFirewallHintDismissed = true; // ön bilgi sihirbazda gösterildi
    }
}
