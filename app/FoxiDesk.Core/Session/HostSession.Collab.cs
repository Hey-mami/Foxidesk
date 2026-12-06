using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

/// <summary>S5-1: sohbet (CHAT 0x60) ve ekranda çizim (ANNOTATE_STATE 0x61, ANNOTATE 0x62) — host tarafı.</summary>
internal sealed partial class HostSession
{
    private readonly RateGate _chatIn = RateGate.Chat();
    private readonly RateGate _chatOut = RateGate.Chat();
    private readonly RateGate _annotateIn = RateGate.Annotation();
    private readonly Lock _stateLock = new();
    /// <summary>Viewer HELLO'daki <c>caps.chat</c> / <c>caps.annotate</c> (okuma döngüsü başlamadan önce yazılır).</summary>
    private bool _viewerChat, _viewerAnnotate;
    private uint _lastStrokeId;
    private int _sentAnnotateState = -1;
    private bool _collabStarted;
    private int _chatDropWarned, _annotateDropWarned;

    /// <summary>Bu host sohbeti destekliyor (HELLO <c>caps.chat</c>); false ise CHAT yok sayılır.</summary>
    public bool ChatEnabled { get; init; }

    /// <summary>Bu host'ta çizim kaplaması var (HELLO <c>caps.annotate</c>); false ise ANNOTATE yok sayılır.</summary>
    public bool AnnotationSupported { get; init; }

    private volatile bool _annotationAllowed = true;

    /// <summary>Hata avı 2: bu oturumda sohbet gerçekten kullanılabilir mi (host + ilke + viewer'ın <c>caps.chat</c>'i).</summary>
    internal bool ChatAvailable => ChatEnabled && _viewerChat;

    /// <summary>Hata avı 2: bu oturumda çizim gerçekten kullanılabilir mi (host + ilke + viewer'ın <c>caps.annotate</c>'i; kontrol izni ayrı).</summary>
    internal bool AnnotationAvailable => AnnotationSupported && _viewerAnnotate;

    /// <summary>Bu oturumda host kullanıcısının "çizime izin ver" seçimi (oturum başına; varsayılan true).</summary>
    internal bool AnnotationAllowed => _annotationAllowed;

    /// <summary>Çizim iznini değiştirir; onaylı oturumda hemen ANNOTATE_STATE gönderilir.</summary>
    internal ValueTask SetAnnotationAllowedAsync(bool allowed)
    {
        _annotationAllowed = allowed;
        return PushAnnotationStateAsync();
    }

    public Action<SessionInfo, ChatMessage>? ChatIn { get; init; }

    public Action<SessionInfo, AnnotationEvent>? AnnotationIn { get; init; }

    /// <summary>
    /// Çizim etkin: host destekliyor, viewer anlıyor, host kullanıcısı izin veriyor VE oturumun kontrol izni var (S6-0:
    /// yalnızca izleme oturumu host ekranına çizemez; ANNOTATE_STATE enabled=false gider, gelen ANNOTATE yok sayılır).
    /// </summary>
    private bool AnnotationActive => AnnotationSupported && _viewerAnnotate && _annotationAllowed && _perms?.Control == true;

    /// <summary>HELLO'dan sonra (okuma döngüsü başlamadan): viewer yetenekleri.</summary>
    private void SetViewerCaps(HelloMessage hello)
    {
        _viewerChat = hello.Chat;
        _viewerAnnotate = hello.Annotate;
    }

    /// <summary>Oturum başladı (CONSENT gönderildi): ilk ANNOTATE_STATE (viewer anlıyorsa ve host destekliyorsa).</summary>
    private async Task StartCollabAsync(SessionInfo info, CancellationToken ct)
    {
        _info = info;
        lock (_stateLock)
            _collabStarted = true;
        await PushAnnotationStateAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Çizim izni değişti (veya oturum başladı): son gönderilenden farklıysa ANNOTATE_STATE gönderir. Herhangi bir iş
    /// parçacığından çağrılabilir; oturum kapanıyorsa hiçbir şey yapmaz.
    /// </summary>
    internal async ValueTask PushAnnotationStateAsync(CancellationToken ct = default)
    {
        if (!AnnotationSupported || !_viewerAnnotate || _closing)
            return;
        int state;
        lock (_stateLock)
        {
            if (!_collabStarted)
                return;
            state = AnnotationActive ? 1 : 0;
            if (state == _sentAnnotateState)
                return;
            _sentAnnotateState = state;
        }
        try
        {
            await _conn.SendAsync(MessageType.AnnotateState, CollabMessages.EncodeAnnotateState(state == 1), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Bağlantı kapanıyor: okuma döngüsü/oturum kapanışı bildirir.
        }
    }

    /// <summary>Host tarafının sohbet mesajı (isteğe bağlı gönderen adıyla). İstisna fırlatmaz.</summary>
    internal async ValueTask<ChatSendStatus> SendChatAsync(string text, string? senderName = null)
    {
        if (!ChatEnabled || !_viewerChat || _closing || _info is null || _perms is null)
            return ChatSendStatus.Unavailable;
        var status = ChatText.Check(text, out var clean);
        if (status != ChatSendStatus.Sent)
            return status;
        if (!_chatOut.TryTake())
            return ChatSendStatus.RateLimited;
        try
        {
            await _conn.SendAsync(MessageType.Chat, CollabMessages.EncodeChat(clean, ChatText.SenderName(senderName))).ConfigureAwait(false);
            return ChatSendStatus.Sent;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return ChatSendStatus.Unavailable;
        }
    }

    /// <summary>Okuma döngüsünden. Biçim her zaman doğrulanır (ihlal → bağlantı kapanır); izin/onay yoksa yok sayılır.</summary>
    private void HandleCollab(Frame f)
    {
        var info = _info;
        switch (f.Type)
        {
            case MessageType.Chat:
            {
                // Viewer'ın yazdığı ad yok sayılır: gönderen her zaman oturumun (onayda gösterilen) PeerName'idir.
                string raw = CollabMessages.DecodeChat(f.Payload).Text;
                if (!ChatEnabled || info is null || _perms is null)
                    return; // onaydan önce veya sohbet kapalı: yok sayılır
                string text = ChatText.Sanitize(raw);
                if (text.Length == 0)
                    return;
                if (!_chatIn.TryTake())
                {
                    if (Interlocked.Exchange(ref _chatDropWarned, 1) == 0)
                        CoreLog.Warn("chat rate limit exceeded by viewer; messages dropped");
                    return;
                }
                CoreLog.Raise(ChatIn, info, new ChatMessage(text, DateTimeOffset.Now) { Sender = info.PeerName }, nameof(ChatIn));
                break;
            }
            case MessageType.Annotate:
            {
                var cmd = CollabMessages.DecodeAnnotation(f.Payload);
                if (cmd.Op == AnnotationOp.Begin)
                {
                    // Kimlikler artan olmalı (izin yokken gelenler de sayılır): eski çizgiye yeniden başlamak ihlaldir.
                    if (cmd.StrokeId <= _lastStrokeId)
                        throw new ProtocolException("ANNOTATE çizgi kimliği artan değil.");
                    _lastStrokeId = cmd.StrokeId;
                }
                if (info is null || _perms is null || !AnnotationActive)
                    return;
                if (cmd.Op != AnnotationOp.End && !_annotateIn.TryTake())
                {
                    if (Interlocked.Exchange(ref _annotateDropWarned, 1) == 0)
                        CoreLog.Warn("annotation rate limit exceeded by viewer; commands dropped");
                    return;
                }
                CoreLog.Raise(AnnotationIn, info, new AnnotationEvent(cmd, _monitor), nameof(AnnotationIn));
                break;
            }
            default:
                throw new ProtocolException("Viewer'dan beklenmeyen çizim mesajı.");
        }
    }
}
