using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Session;

namespace FoxiDesk.Core.Net;

/// <summary>S5-1: sohbet (CHAT 0x60) ve ekranda çizim (ANNOTATE_STATE 0x61, ANNOTATE 0x62) — viewer tarafı.</summary>
public sealed partial class ViewerSession
{
    private readonly RateGate _chatOut = RateGate.Chat();
    private readonly RateGate _chatIn = RateGate.Chat();
    private readonly RateGate _annotateOut = RateGate.Annotation();
    private volatile bool _annotationAllowed;
    private int _chatDropWarned;
    private long _lastStrokeId;

    /// <summary>S5-1: host HELLO'da <c>caps.chat=true</c> dedi (eski host veya servis modu: false → sohbet düğmesi pasif).</summary>
    public bool PeerSupportsChat { get; internal init; }

    /// <summary>S5-1: host HELLO'da <c>caps.annotate=true</c> dedi (ekranda çizim kaplaması var).</summary>
    public bool PeerSupportsAnnotation { get; internal init; }

    /// <summary>S5-1: host şu an çizime izin veriyor (son ANNOTATE_STATE). İzin yokken çizim komutları gönderilmez.</summary>
    public bool AnnotationAllowed => _annotationAllowed && PeerSupportsAnnotation;

    /// <summary>S5-1: karşı taraftan sohbet mesajı (okuma iş parçacığından). Metin temizlenmiş düz metindir.</summary>
    public event Action<ChatMessage>? ChatReceived;

    /// <summary>S5-1: host çizim iznini değiştirdi (okuma iş parçacığından).</summary>
    public event Action<bool>? AnnotationAllowedChanged;

    /// <summary>
    /// S5-1: sohbet mesajı gönderir. Metin <see cref="ChatText.Sanitize"/> ile temizlenir; boş/uzun/çok hızlı veya oturum
    /// uygun değilse ağa hiçbir şey gitmez ve nedeni döner. İstisna fırlatmaz (bağlantı koptuysa okuma döngüsü kapanışı bildirir).
    /// </summary>
    public async ValueTask<ChatSendStatus> SendChatAsync(string text)
    {
        if ((!PeerSupportsChat && EnforceLocalPermissions) || !Allowed(_ => true))
            return ChatSendStatus.Unavailable;
        var status = ChatText.Check(text, out var clean);
        if (status != ChatSendStatus.Sent)
            return status;
        if (EnforceLocalPermissions && !_chatOut.TryTake())
            return ChatSendStatus.RateLimited;
        await SendAsync(MessageType.Chat, CollabMessages.EncodeChat(clean)).ConfigureAwait(false);
        return ChatSendStatus.Sent;
    }

    /// <summary>S5-1: yeni bir çizgi kimliği (oturum içinde artan; BEGIN için).</summary>
    public uint NextStrokeId() => (uint)Interlocked.Increment(ref _lastStrokeId);

    /// <summary>
    /// S5-1: çizim komutu gönderir. Host izin vermiyorsa, komut geçersizse veya hız sınırı aşıldıysa gönderilmez (false).
    /// BEGIN kimlikleri <see cref="NextStrokeId"/> ile alınmalıdır (artan olmalı; aksi host'ta protokol ihlali).
    /// </summary>
    public async ValueTask<bool> SendAnnotationAsync(AnnotationCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if ((!AnnotationAllowed && EnforceLocalPermissions) || !Allowed(_ => true))
            return false;
        byte[] payload;
        try { payload = CollabMessages.EncodeAnnotation(command); }
        catch (ArgumentException)
        {
            CoreLog.Warn("invalid annotation command; not sent");
            return false;
        }
        if (command.Op != AnnotationOp.End && EnforceLocalPermissions && !_annotateOut.TryTake())
            return false;
        await SendAsync(MessageType.Annotate, payload).ConfigureAwait(false);
        return true;
    }

    /// <summary>Okuma döngüsünden: CHAT / ANNOTATE_STATE (onaydan sonra). ANNOTATE host'tan gelirse protokol ihlali.</summary>
    private void HandleCollab(Frame f)
    {
        switch (f.Type)
        {
            case MessageType.Chat:
            {
                var (raw, from) = CollabMessages.DecodeChat(f.Payload);
                string text = ChatText.Sanitize(raw);
                if (text.Length == 0)
                    return;
                if (!_chatIn.TryTake())
                {
                    if (Interlocked.Exchange(ref _chatDropWarned, 1) == 0)
                        CoreLog.Warn("chat rate limit exceeded by host; messages dropped");
                    return;
                }
                CoreLog.Raise(ChatReceived, new ChatMessage(text, DateTimeOffset.Now) { Sender = ChatText.SenderName(from) }, nameof(ChatReceived));
                break;
            }
            case MessageType.AnnotateState:
            {
                bool enabled = CollabMessages.DecodeAnnotateState(f.Payload);
                if (_annotationAllowed == enabled)
                    return;
                _annotationAllowed = enabled;
                if (PeerSupportsAnnotation)
                    CoreLog.Raise(AnnotationAllowedChanged, enabled, nameof(AnnotationAllowedChanged));
                break;
            }
            default:
                throw new ProtocolException("Host'tan beklenmeyen çizim mesajı.");
        }
    }
}
