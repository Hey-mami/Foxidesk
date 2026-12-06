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
/// süzülür — çoklu viewer'a hazır). Olaylar <see cref="CollabInbox"/>'tan gelir (S6-0: onaydan hemen sonra gelenler
/// bu nesne oluşana kadar tamponda bekler). UI iş parçacığında oluşturulur ve kullanılır; <see cref="Dispose"/> her şeyi kapatır.
/// Mesaj içeriği diske/loga yazılmaz.
/// </summary>
internal sealed class HostCollab : IDisposable, ICollabSink
{
    private readonly HostAgent _agent;
    private readonly SessionViewModel _session;
    private readonly string _sessionId;
    private readonly Dispatcher _ui;
    private readonly Action _bringBannersToFront;
    private readonly AnnotationBoard _board = new();
    private readonly Stopwatch _clock = SharedAnnotationOverlays.Clock;
    private HostChatWindow? _chatWindow;
    /// <summary>Hata avı 2: bu oturumun tahtasının bağlı olduğu PAYLAŞILAN kaplama (monitör başına tek).</summary>
    private AnnotationOverlayWindow? _overlay;
    private MonitorInfo? _overlayMonitor;
    private bool _disposed;

    public HostCollab(HostAgent agent, SessionViewModel session, Action bringBannersToFront)
    {
        _agent = agent;
        _session = session;
        _sessionId = session.Info.SessionId;
        _ui = Dispatcher.CurrentDispatcher;
        _bringBannersToFront = bringBannersToFront;

        // Hata avı 2: oturuma özgü etkin değerler (ilke + karşı tarafın caps'i), ajan geneli değil.
        session.ChatEnabled = agent.IsChatAvailable(_sessionId);
        // S6-0: çizim yalnızca kontrol izinli oturumda (yalnızca izleme oturumunun bandında çizim düğmesi yok).
        bool annotation = agent.IsAnnotationAvailable(_sessionId);
        session.AnnotationEnabled = annotation && session.Control;
        session.AnnotationAllowed = agent.IsAnnotationAllowed(_sessionId) || !annotation;
        session.Chat.PeerName = session.PeerName;
        session.Chat.SetSender(text => agent.SendChatAsync(_sessionId, text, null).AsTask());
        session.ChatRequested += OpenChat;
        session.ClearAnnotationsRequested += ClearAnnotations;
        session.AnnotationAllowedChanged += OnAllowedChanged;
        session.Chat.MessageArrived += OnMessageArrived;
    }

    // ── Sohbet ──────────────────────────────────────────────────────────────

    /// <summary>Herhangi bir iş parçacığından (<see cref="CollabInbox"/>): UI'a aktarılır.</summary>
    public void OnChat(ChatMessage m) => Post(() => _session.Chat.Receive(m.Text, m.At, m.Sender));

    private void OnMessageArrived(ChatItem _) => EnsureChatWindow().Notify();

    private void OpenChat() => EnsureChatWindow().OpenActive();

    private HostChatWindow EnsureChatWindow() => _chatWindow ??= new HostChatWindow(_session.Chat);

    // ── Çizim ───────────────────────────────────────────────────────────────

    /// <summary>Herhangi bir iş parçacığından (<see cref="CollabInbox"/>): UI'a aktarılır.</summary>
    public void OnAnnotation(AnnotationEvent e) => Post(() => Apply(e));

    private void Apply(AnnotationEvent e)
    {
        if (!_session.AnnotationAllowed || !_session.Control) return;
        var monitor = e.Monitor;
        if (monitor == null || monitor.Width <= 0 || monitor.Height <= 0) return;
        if (_overlayMonitor is { } old && old != monitor)
        {
            // Viewer monitör değiştirdi: eski çizimler yanlış yerde kalmasın (yalnızca bu oturumunkiler).
            _board.Clear();
            DetachOverlay();
        }
        var changed = _board.Apply(e.Command, _clock.ElapsedMilliseconds);
        bool placed = false;
        if (_overlay == null)
        {
            placed = SharedAnnotationOverlays.Attach(_board, monitor, out var overlay);
            _overlay = overlay;
            _overlayMonitor = monitor;
        }
        if (!placed && changed) _overlay.Redraw();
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
        DetachOverlay();
    }

    /// <summary>Bu oturumun tahtasını paylaşılan kaplamadan çıkarır (başka oturumun çizimleri kalır).</summary>
    private void DetachOverlay()
    {
        if (_overlayMonitor is { } m) SharedAnnotationOverlays.Detach(_board, m);
        _overlay = null;
        _overlayMonitor = null;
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
        _session.ChatRequested -= OpenChat;
        _session.ClearAnnotationsRequested -= ClearAnnotations;
        _session.AnnotationAllowedChanged -= OnAllowedChanged;
        _session.Chat.MessageArrived -= OnMessageArrived;
        _session.Chat.SetSender(null, ChatTexts.Ended);
        _board.Clear();
        DetachOverlay();
        _chatWindow?.CloseForGood();
        _chatWindow = null;
    }
}
