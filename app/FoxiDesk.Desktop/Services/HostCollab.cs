using System.Diagnostics;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Views;
using FoxiDesk.Desktop.Views.Annotation;
using FoxiDesk.Desktop.Views.Chat;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// S5-1: bir host oturumunun sohbeti ve ekranda çizim kaplaması (oturum başına bir örnek; olaylar oturum kimliğine göre
/// süzülür — çoklu viewer'a hazır). UI iş parçacığında oluşturulur ve kullanılır; <see cref="Dispose"/> her şeyi kapatır.
/// Mesaj içeriği diske/loga yazılmaz.
/// </summary>
internal sealed class HostCollab : IDisposable
{
    private readonly HostAgent _agent;
    private readonly SessionViewModel _session;
    private readonly string _sessionId;
    private readonly Dispatcher _ui;
    private readonly Action _bringBannersToFront;
    private readonly AnnotationBoard _board = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private HostChatWindow? _chatWindow;
    private AnnotationOverlayWindow? _overlay;
    private bool _disposed;

    public HostCollab(HostAgent agent, SessionViewModel session, Action bringBannersToFront)
    {
        _agent = agent;
        _session = session;
        _sessionId = session.Info.SessionId;
        _ui = Dispatcher.CurrentDispatcher;
        _bringBannersToFront = bringBannersToFront;

        session.ChatEnabled = agent.ChatEnabled;
        session.AnnotationEnabled = agent.AnnotationSupported;
        session.AnnotationAllowed = agent.IsAnnotationAllowed(_sessionId) || !agent.AnnotationSupported;
        session.Chat.PeerName = session.PeerName;
        session.Chat.SetSender(text => agent.SendChatAsync(_sessionId, text, null).AsTask());
        session.ChatRequested += OpenChat;
        session.ClearAnnotationsRequested += ClearAnnotations;
        session.AnnotationAllowedChanged += OnAllowedChanged;
        session.Chat.MessageArrived += OnMessageArrived;
        agent.ChatReceived += OnChatReceived;
        agent.AnnotationReceived += OnAnnotationReceived;
    }

    // ── Sohbet ──────────────────────────────────────────────────────────────

    private void OnChatReceived(SessionInfo info, ChatMessage m)
    {
        if (info.SessionId != _sessionId) return;
        Post(() => _session.Chat.Receive(m.Text, m.At, m.Sender));
    }

    private void OnMessageArrived(ChatItem _) => EnsureChatWindow().Notify();

    private void OpenChat() => EnsureChatWindow().OpenActive();

    private HostChatWindow EnsureChatWindow() => _chatWindow ??= new HostChatWindow(_session.Chat);

    // ── Çizim ───────────────────────────────────────────────────────────────

    private void OnAnnotationReceived(SessionInfo info, AnnotationEvent e)
    {
        if (info.SessionId != _sessionId) return;
        Post(() => Apply(e));
    }

    private void Apply(AnnotationEvent e)
    {
        if (!_session.AnnotationAllowed) return;
        var monitor = e.Monitor;
        if (monitor == null || monitor.Width <= 0 || monitor.Height <= 0) return;
        var overlay = _overlay ??= new AnnotationOverlayWindow(_board, _clock);
        if (overlay.Monitor is { } old && old != monitor) _board.Clear(); // viewer monitör değiştirdi: eski çizimler yanlış yerde kalmasın
        var changed = _board.Apply(e.Command, _clock.ElapsedMilliseconds);
        var placed = overlay.Monitor != monitor || !overlay.IsVisible;
        if (placed) overlay.ShowOn(monitor);
        else if (changed) overlay.Redraw();
        if (placed) _bringBannersToFront(); // bant kaplamanın üstünde
        _session.HasAnnotations = !_board.IsEmpty;
    }

    private void ClearAnnotations()
    {
        _board.Clear();
        _overlay?.Redraw();
        _session.HasAnnotations = false;
    }

    private void OnAllowedChanged(bool allowed)
    {
        _agent.SetAnnotationAllowed(_sessionId, allowed);
        if (allowed) return;
        ClearAnnotations();
        _overlay?.CloseOverlay();
        _overlay = null;
    }

    private void Post(Action action)
    {
        try
        {
            _ui.BeginInvoke(() =>
            {
                if (!_disposed) action();
            });
        }
        catch (InvalidOperationException)
        {
            // Uygulama kapanıyor.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _agent.ChatReceived -= OnChatReceived;
        _agent.AnnotationReceived -= OnAnnotationReceived;
        _session.ChatRequested -= OpenChat;
        _session.ClearAnnotationsRequested -= ClearAnnotations;
        _session.AnnotationAllowedChanged -= OnAllowedChanged;
        _session.Chat.MessageArrived -= OnMessageArrived;
        _session.Chat.SetSender(null, ChatTexts.Ended);
        _overlay?.CloseOverlay();
        _overlay = null;
        _board.Clear();
        _chatWindow?.CloseForGood();
        _chatWindow = null;
    }
}
