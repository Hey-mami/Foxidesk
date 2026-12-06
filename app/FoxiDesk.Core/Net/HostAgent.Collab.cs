using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>S5-1: sohbet ve ekranda çizim — host ajanının arayüze açılan kısmı.</summary>
public sealed partial class HostAgent
{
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
    /// <paramref name="sessionId"/> oturumunda host kullanıcısının "çizime izin ver" seçimi (oturum başına; her oturum
    /// izinli başlar; yalnızca <see cref="AnnotationSupported"/> iken anlamlı). Değişince viewer'a hemen ANNOTATE_STATE
    /// gönderilir; false iken gelen çizim komutları yok sayılır. Oturum yoksa false döner.
    /// </summary>
    public bool SetAnnotationAllowed(string sessionId, bool allowed)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (FindSession(sessionId) is not { } s)
            return false;
        CoreLog.Observe(s.SetAnnotationAllowedAsync(allowed).AsTask(), "annotation state");
        return true;
    }

    /// <summary>
    /// Hata avı 2: <paramref name="sessionId"/> oturumunda sohbet kullanılabilir mi — <see cref="ChatEnabled"/>, bağlantı
    /// anındaki ilke (<c>AllowChat</c>) ve viewer'ın HELLO <c>caps.chat</c>'i birlikte. Oturum yoksa false. Bant düğmesi bunu kullanır.
    /// </summary>
    public bool IsChatAvailable(string sessionId) => FindSession(sessionId)?.ChatAvailable ?? false;

    /// <summary>
    /// Hata avı 2: <paramref name="sessionId"/> oturumunda çizim kullanılabilir mi — <see cref="AnnotationSupported"/>, ilke
    /// (<c>AllowAnnotation</c>) ve viewer'ın <c>caps.annotate</c>'i (kontrol izni ayrıca gerekir). Oturum yoksa false.
    /// </summary>
    public bool IsAnnotationAvailable(string sessionId) => FindSession(sessionId)?.AnnotationAvailable ?? false;

    /// <summary><paramref name="sessionId"/> oturumunda çizime izin var mı (oturum yoksa false).</summary>
    public bool IsAnnotationAllowed(string sessionId) => FindSession(sessionId)?.AnnotationAllowed ?? false;

    /// <summary>Viewer'dan sohbet mesajı (arka plan iş parçacığından). Metin temizlenmiş düz metindir; Core saklamaz/loglamaz.</summary>
    public event Action<SessionInfo, ChatMessage>? ChatReceived;

    /// <summary>
    /// Viewer'dan çizim komutu (arka plan iş parçacığından; sırayla). Yalnızca onaylı oturumda ve
    /// o oturumda çizime izin varken (<see cref="SetAnnotationAllowed"/>). <see cref="AnnotationEvent.Monitor"/>: o an yakalanan monitör.
    /// </summary>
    public event Action<SessionInfo, AnnotationEvent>? AnnotationReceived;

    /// <summary>
    /// Süren (onaylı) oturum(lar)a sohbet mesajı gönderir; <paramref name="senderName"/> viewer'da gösterilen gönderen
    /// adıdır (isteğe bağlı, temizlenir). Oturum yoksa veya viewer sohbeti desteklemiyorsa
    /// <see cref="ChatSendStatus.Unavailable"/>. İstisna fırlatmaz.
    /// </summary>
    public async ValueTask<ChatSendStatus> SendChatAsync(string text, string? senderName = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        // S5-4: birden fazla izleyici olabilir — mesaj hepsine gider. Biri bile aldıysa Sent.
        var result = ChatSendStatus.Unavailable;
        foreach (var s in Sessions)
        {
            var r = await s.SendChatAsync(text, senderName).ConfigureAwait(false);
            if (r == ChatSendStatus.Sent)
                result = ChatSendStatus.Sent;
            else if (result == ChatSendStatus.Unavailable)
                result = r;
        }
        return result;
    }

    /// <summary>
    /// Yalnızca <paramref name="sessionId"/> oturumuna (<see cref="SessionInfo.SessionId"/>) sohbet mesajı gönderir.
    /// Oturum yoksa/bittiyse <see cref="ChatSendStatus.Unavailable"/>. Sohbet ve çizim durumu oturum başınadır.
    /// </summary>
    public ValueTask<ChatSendStatus> SendChatAsync(string sessionId, string text, string? senderName)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(text);
        return FindSession(sessionId) is { } s
            ? s.SendChatAsync(text, senderName)
            : ValueTask.FromResult(ChatSendStatus.Unavailable);
    }

    private void OnChat(SessionInfo info, ChatMessage message) => CoreLog.Raise(ChatReceived, info, message, nameof(ChatReceived));

    private void OnAnnotation(SessionInfo info, AnnotationEvent e) => CoreLog.Raise(AnnotationReceived, info, e, nameof(AnnotationReceived));
}
