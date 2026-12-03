using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>S5-1: sohbet ve ekranda çizim — host ajanının arayüze açılan kısmı.</summary>
public sealed partial class HostAgent
{
    private volatile bool _annotationAllowed = true;

    /// <summary>
    /// Sohbet açık (HELLO'da <c>caps.chat</c>). Varsayılan false: mesajları gösterecek arayüzü olmayan ana bilgisayar
    /// (ör. servis modu) sohbeti ilan etmez; viewer'da düğme pasif kalır.
    /// </summary>
    public bool ChatEnabled { get; init; }

    /// <summary>
    /// Bu host ekranda çizim kaplamasını gösterebiliyor (HELLO'da <c>caps.annotate</c>). Varsayılan false.
    /// </summary>
    public bool AnnotationSupported { get; init; }

    /// <summary>
    /// Host kullanıcısının "çizime izin ver" seçimi (varsayılan true; yalnızca <see cref="AnnotationSupported"/> iken anlamlı).
    /// Değişince süren oturuma hemen ANNOTATE_STATE gönderilir; false iken gelen çizim komutları yok sayılır.
    /// </summary>
    public bool AnnotationAllowed
    {
        get => _annotationAllowed;
        set
        {
            if (_annotationAllowed == value)
                return;
            _annotationAllowed = value;
            if (ActiveSession() is { } s)
                CoreLog.Observe(s.PushAnnotationStateAsync().AsTask(), "annotation state");
        }
    }

    /// <summary>Viewer'dan sohbet mesajı (arka plan iş parçacığından). Metin temizlenmiş düz metindir; Core saklamaz/loglamaz.</summary>
    public event Action<SessionInfo, ChatMessage>? ChatReceived;

    /// <summary>
    /// Viewer'dan çizim komutu (arka plan iş parçacığından; sırayla). Yalnızca onaylı oturumda ve
    /// <see cref="AnnotationAllowed"/> iken. <see cref="AnnotationEvent.Monitor"/>: o an yakalanan monitör.
    /// </summary>
    public event Action<SessionInfo, AnnotationEvent>? AnnotationReceived;

    /// <summary>
    /// Süren (onaylı) oturuma sohbet mesajı gönderir. Oturum yoksa veya viewer sohbeti desteklemiyorsa
    /// <see cref="ChatSendStatus.Unavailable"/>. İstisna fırlatmaz.
    /// </summary>
    public ValueTask<ChatSendStatus> SendChatAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ActiveSession() is { } s ? s.SendChatAsync(text) : ValueTask.FromResult(ChatSendStatus.Unavailable);
    }

    private HostSession? ActiveSession()
    {
        SessionSlot? slot;
        lock (_lock)
            slot = _active;
        return slot?.Session;
    }

    private void OnChat(SessionInfo info, ChatMessage message) => CoreLog.Raise(ChatReceived, info, message, nameof(ChatReceived));

    private void OnAnnotation(SessionInfo info, AnnotationEvent e) => CoreLog.Raise(AnnotationReceived, info, e, nameof(AnnotationReceived));
}
