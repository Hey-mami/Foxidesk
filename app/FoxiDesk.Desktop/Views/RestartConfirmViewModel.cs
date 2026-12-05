using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

/// <summary>
/// S5-3: "Bilgisayar yeniden başlatılsın mı?" (host). Varsayılan Hayır (Enter/Esc/× = Hayır); "Yeniden başlat" ilk
/// 1,5 sn pasif (yanlışlıkla tıklama); <see cref="Timeout"/> sonunda kendiliğinden Hayır.
/// </summary>
public sealed class RestartConfirmViewModel : ObservableObject
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(55);
    public static readonly TimeSpan ArmDelay = TimeSpan.FromMilliseconds(1500);

    private readonly DateTime _startUtc;
    private bool _canConfirm;
    private int _remaining;

    public RestartConfirmViewModel(string peerName, DateTime nowUtc)
    {
        PeerName = UiText.PeerNameOrNull(peerName) ?? "Bağlı teknisyen";
        _startUtc = nowUtc;
        _remaining = (int)Timeout.TotalSeconds;
        ConfirmCommand = new RelayCommand(() => Decide(true), () => CanConfirm);
        RejectCommand = new RelayCommand(() => Decide(false));
    }

    public string PeerName { get; }
    public string Title => $"{PeerName} bu bilgisayarı yeniden başlatmak istiyor";
    public const string Body = "Açık programlar kapanır; kaydedilmemiş işleriniz kaybolabilir. Bilgisayar açılınca bağlantı yeniden kurulabilir.";

    public bool CanConfirm
    {
        get => _canConfirm;
        private set
        {
            if (Set(ref _canConfirm, value)) System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    public int Remaining
    {
        get => _remaining;
        private set
        {
            if (Set(ref _remaining, value)) OnPropertyChanged(nameof(RemainingText));
        }
    }

    public string RemainingText => $"{Remaining} sn içinde yanıt vermezseniz yeniden başlatılmaz.";

    public bool? Answer { get; private set; }
    public bool IsDecided => Answer.HasValue;

    public RelayCommand ConfirmCommand { get; }
    public RelayCommand RejectCommand { get; }

    /// <summary>Karar verildi (true = yeniden başlat). Bir kez.</summary>
    public event Action<bool>? Decided;

    public void Tick(DateTime nowUtc)
    {
        if (IsDecided) return;
        var elapsed = nowUtc - _startUtc;
        CanConfirm = elapsed >= ArmDelay;
        Remaining = Math.Max(0, (int)Math.Ceiling((Timeout - elapsed).TotalSeconds));
        if (elapsed >= Timeout) Decide(false);
    }

    public void RejectIfUndecided()
    {
        if (!IsDecided) Decide(false);
    }

    private void Decide(bool yes)
    {
        if (IsDecided) return;
        if (yes && !CanConfirm) return;
        Answer = yes;
        CanConfirm = false;
        Decided?.Invoke(yes);
    }
}
