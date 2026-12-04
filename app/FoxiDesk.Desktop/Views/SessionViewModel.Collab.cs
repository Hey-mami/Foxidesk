using System.Windows.Input;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Views.Chat;

namespace FoxiDesk.Desktop.Views;

/// <summary>S5-1: oturumun sohbeti ve ekranda çizim durumu (oturum başına; bant ve host sohbet penceresi gösterir).</summary>
public sealed partial class SessionViewModel
{
    private bool _chatEnabled;
    private bool _annotationEnabled;
    private bool _annotationAllowed = true;
    private bool _hasAnnotations;
    private ICommand? _openChat;
    private ICommand? _clearAnnotations;

    /// <summary>Bu oturumun sohbeti (geçmiş yalnızca bellekte; oturum bitince gider).</summary>
    public ChatViewModel Chat { get; } = new();

    /// <summary>Banttaki sohbet düğmesi görünür (masaüstü uygulamasında sohbet açık).</summary>
    public bool ChatEnabled
    {
        get => _chatEnabled;
        set => Set(ref _chatEnabled, value);
    }

    /// <summary>Banttaki çizim düğmesi görünür (bu bilgisayar ekranda çizimi destekliyor).</summary>
    public bool AnnotationEnabled
    {
        get => _annotationEnabled;
        set => Set(ref _annotationEnabled, value);
    }

    /// <summary>"Çizime izin ver" (oturum başına, varsayılan açık). Kapatılınca çizimler silinir ve yenileri gösterilmez.</summary>
    public bool AnnotationAllowed
    {
        get => _annotationAllowed;
        set
        {
            if (!Set(ref _annotationAllowed, value)) return;
            OnPropertyChanged(nameof(AnnotateTip));
            AnnotationAllowedChanged?.Invoke(value);
        }
    }

    /// <summary>Ekranda şu an çizim var ("Çizimleri temizle" etkin).</summary>
    public bool HasAnnotations
    {
        get => _hasAnnotations;
        set
        {
            if (Set(ref _hasAnnotations, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    public string AnnotateTip => AnnotationAllowed
        ? "Ekranda çizim: karşı taraf ekranınızda ok ve işaret gösterebilir. Temizlemek veya kapatmak için tıklayın."
        : "Ekranda çizim kapalı. Yeniden izin vermek için tıklayın.";

    public ICommand OpenChatCommand => _openChat ??= new RelayCommand(() => ChatRequested?.Invoke());

    public ICommand ClearAnnotationsCommand => _clearAnnotations ??= new RelayCommand(() => ClearAnnotationsRequested?.Invoke(), () => HasAnnotations);

    public event Action? ChatRequested;
    public event Action? ClearAnnotationsRequested;
    public event Action<bool>? AnnotationAllowedChanged;
}
