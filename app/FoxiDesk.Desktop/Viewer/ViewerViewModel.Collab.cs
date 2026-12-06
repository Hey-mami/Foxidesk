using System.Windows.Input;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Views.Chat;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>S5-1: sohbet yan paneli ve ekranda çizim (viewer tarafı).</summary>
public sealed partial class ViewerViewModel
{
    public const string AnnotateTipOn = "Ekranda çiz: karşı tarafın ekranında ok, kutu, kalem veya lazerle gösterin.";
    public const string AnnotateTipUnsupported = "Karşı taraftaki uygulama ekranda çizimi desteklemiyor.";
    public const string AnnotateTipDenied = "Karşı taraf ekranda çizime izin vermiyor.";
    public const string AnnotateTipNoControl = "Ekranda çizim için kontrol izni gerekir (bu oturum yalnızca izleme).";
    public const string AnnotateHint = "Çizim açık: fare karşı tarafa gitmez. Bitirince Kapat'a basın.";

    private readonly ChatViewModel _chat = new();
    private bool _peerChat;
    private bool _peerAnnotate;
    private bool _hostAllowsAnnotation;
    private bool _annotateMode;
    private ICommand? _undoCommand;
    private ICommand? _clearCommand;
    private ICommand? _closeAnnotateCommand;

    /// <summary>Sohbet paneli modeli (geçmiş yalnızca bellekte; pencere kapanınca gider).</summary>
    public ChatViewModel Chat => _chat;

    public string ChatTip => !IsConnected ? "Sohbet (bağlı değil)" : _peerChat ? "Sohbet" : ChatTexts.NotSupported;

    /// <summary>
    /// Ekranda çizim yapılabilir: bağlı, kontrol izni var (S6-0: yalnızca izleme oturumu çizemez), host destekliyor ve izin
    /// veriyor.
    /// </summary>
    public bool CanAnnotate => IsConnected && HasControl && _peerAnnotate && _hostAllowsAnnotation;

    private bool HasControl => _permissions is { Control: true };

    public string AnnotateTip => !_peerAnnotate ? AnnotateTipUnsupported
        : IsConnected && !HasControl ? AnnotateTipNoControl
        : !_hostAllowsAnnotation ? AnnotateTipDenied : AnnotateTipOn;

    /// <summary>Çizim kipi (araç paleti açık, fare uzak bilgisayara gitmez).</summary>
    public bool AnnotateMode
    {
        get => _annotateMode;
        set
        {
            if (value && !CanAnnotate) value = false;
            Set(ref _annotateMode, value);
        }
    }

    public ICommand AnnotateUndoCommand => _undoCommand ??= new RelayCommand(() =>
    {
        SendAnnotation(AnnotationCommand.Undo);
        AnnotationEchoCleared?.Invoke();
    }, () => AnnotateMode);

    public ICommand AnnotateClearCommand => _clearCommand ??= new RelayCommand(() =>
    {
        SendAnnotation(AnnotationCommand.Clear);
        AnnotationEchoCleared?.Invoke();
    }, () => AnnotateMode);

    public ICommand AnnotateCloseCommand => _closeAnnotateCommand ??= new RelayCommand(() =>
    {
        AnnotateMode = false;
        _view?.FocusRemote();
    });

    /// <summary>Geri al / temizle: pencere yerel önizlemeyi siler.</summary>
    internal event Action? AnnotationEchoCleared;

    /// <summary>Yeni çizgi kimliği; oturum yoksa 0 (yalnızca yerel önizleme).</summary>
    internal uint NextStrokeId() => _current?.Session is { } s && CanAnnotate ? s.NextStrokeId() : 0;

    /// <summary>Çizim komutunu sıraya koyar (BEGIN/POINTS/END sırası korunur).</summary>
    internal void SendAnnotation(AnnotationCommand command)
    {
        if (!CanAnnotate) return;
        Enqueue(async s => await s.SendAnnotationAsync(command).ConfigureAwait(false));
    }

    private void InitCollab() => _chat.SetSender(null, ChatTexts.NotConnected);

    private void AttachCollab(Attempt a, ViewerSession s)
    {
        s.ChatReceived += m => Post(a, () => { if (!a.Ended) _chat.Receive(m.Text, m.At, m.Sender); });
        s.AnnotationAllowedChanged += on => Post(a, () => { if (!a.Ended) SetHostAllowsAnnotation(on); });
    }

    private void OnCollabConsent(Attempt a)
    {
        var s = a.Session;
        if (s == null) return;
        _peerChat = s.PeerSupportsChat;
        _peerAnnotate = s.PeerSupportsAnnotation;
        _chat.PeerName = PeerLabel;
        if (_chat.HasMessages) _chat.AddSystem(ChatTexts.Started);
        if (_peerChat) _chat.SetSender(text => SendChatAsync(s, text));
        else _chat.SetSender(null, ChatTexts.NotSupported);
        SetHostAllowsAnnotation(s.AnnotationAllowed);
        OnPropertyChanged(nameof(ChatTip));
    }

    private static async Task<ChatSendStatus> SendChatAsync(ViewerSession s, string text)
    {
        try
        {
            return await s.SendChatAsync(text).ConfigureAwait(true);
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
        {
            return ChatSendStatus.Unavailable;
        }
    }

    private void SetHostAllowsAnnotation(bool on)
    {
        _hostAllowsAnnotation = on;
        if (!CanAnnotate) AnnotateMode = false;
        RaiseCollab();
    }

    private void EndCollab()
    {
        AnnotateMode = false;
        if (_chat.CanSend && _chat.HasMessages) _chat.AddSystem(ChatTexts.Ended);
        _chat.SetSender(null, ChatTexts.Ended);
        _hostAllowsAnnotation = false;
        RaiseCollab();
    }

    private void RaiseCollab()
    {
        OnPropertyChanged(nameof(CanAnnotate));
        OnPropertyChanged(nameof(AnnotateTip));
        OnPropertyChanged(nameof(ChatTip));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Örnek kip: "chat" (panel açık, örnek mesajlar) ve "annotate" (çizim paleti açık).</summary>
    private void ApplyCollabSample(string state)
    {
        if (State != ViewerState.Connected) return;
        _peerChat = true;
        _peerAnnotate = true;
        _hostAllowsAnnotation = true;
        _chat.PeerName = _sampleName ?? "";
        _chat.SetSender(_ => Task.FromResult(ChatSendStatus.Sent));
        if (state == "chat")
        {
            var t = new DateTimeOffset(2026, 11, 20, 10, 41, 0, TimeSpan.FromHours(3));
            _chat.AddSystem(ChatTexts.Started, t);
            _chat.Receive("Merhaba, yazıcı yine çalışmıyor. Belge kuyrukta bekliyor.", t.AddMinutes(1));
            _chat.AddMine("Merhaba Ayşe Hanım, bakıyorum. Yazdırma kuyruğunu temizleyip sürücüyü yeniden başlatacağım.", t.AddMinutes(2));
            _chat.Receive("Tamam, teşekkürler 🙏", t.AddMinutes(2));
            _chat.Draft = "Bir dakika içinde deneyebilirsiniz.";
            _chat.IsOpen = true;
        }
        else if (state == "annotate")
        {
            _chat.Receive("Hangi düğmeye basmam gerekiyor?", DateTimeOffset.Now); // okunmamış rozeti görünsün
            AnnotateMode = true;
        }
        RaiseCollab();
    }
}
