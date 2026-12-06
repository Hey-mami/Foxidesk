using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Services;

/// <summary>Bir oturumun sohbet/çizim alıcısı (<see cref="HostCollab"/>).</summary>
internal interface ICollabSink
{
    void OnChat(ChatMessage message);
    void OnAnnotation(AnnotationEvent annotation);
}

/// <summary>
/// S6-0: ajanın sohbet/çizim olaylarını oturum kimliğine göre <see cref="ICollabSink"/>'e yönlendirir. Ajan olayına TEK
/// kez abone olunur; oturumun alıcısı (UI iş parçacığında, onaydan biraz sonra oluşur) henüz yokken gelenler sınırlı
/// tamponda bekler (oturum başına en fazla <see cref="MaxBuffered"/>, en fazla <see cref="MaxPendingSessions"/> oturum) ve
/// alıcı bağlanınca sırasıyla teslim edilir. Oturum bitince tampon atılır. İçerik yalnızca bellekte; loglanmaz.
/// Her iş parçacığından çağrılabilir.
/// </summary>
internal sealed class CollabInbox
{
    public const int MaxBuffered = 50;
    public const int MaxPendingSessions = 16;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, ICollabSink> _sinks = [];
    private readonly Dictionary<string, List<object>> _pending = [];
    private readonly List<string> _pendingOrder = [];

    public void PostChat(string sessionId, ChatMessage message) => Post(sessionId, message);

    public void PostAnnotation(string sessionId, AnnotationEvent annotation) => Post(sessionId, annotation);

    /// <summary>Test/tanılama: oturum için tamponda bekleyen öğe sayısı.</summary>
    internal int PendingCount(string sessionId)
    {
        lock (_lock)
            return _pending.TryGetValue(sessionId, out var q) ? q.Count : 0;
    }

    private void Post(string sessionId, object item)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (_lock)
        {
            // Sıra korunsun diye kilit altında teslim: alıcı yalnızca UI'a BeginInvoke eder (kısa).
            if (_sinks.TryGetValue(sessionId, out var sink))
            {
                Deliver(sink, item);
                return;
            }
            if (!_pending.TryGetValue(sessionId, out var q))
            {
                if (_pendingOrder.Count >= MaxPendingSessions)
                {
                    _pending.Remove(_pendingOrder[0]);
                    _pendingOrder.RemoveAt(0);
                }
                q = [];
                _pending[sessionId] = q;
                _pendingOrder.Add(sessionId);
            }
            if (q.Count < MaxBuffered)
                q.Add(item); // fazlası atılır (sohbetin hız sınırı zaten 10 mesaj)
        }
    }

    /// <summary>Oturumun alıcısını bağlar; tamponda bekleyenler sırasıyla hemen teslim edilir.</summary>
    public void Attach(string sessionId, ICollabSink sink)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(sink);
        lock (_lock)
        {
            if (_pending.Remove(sessionId, out var q))
            {
                _pendingOrder.Remove(sessionId);
                foreach (var item in q)
                    Deliver(sink, item);
            }
            _sinks[sessionId] = sink;
        }
    }

    /// <summary>Oturum bitti: alıcı ayrılır, tampon atılır.</summary>
    public void Remove(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (_lock)
        {
            _sinks.Remove(sessionId);
            if (_pending.Remove(sessionId))
                _pendingOrder.Remove(sessionId);
        }
    }

    /// <summary>Host durdu: her şey atılır.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _sinks.Clear();
            _pending.Clear();
            _pendingOrder.Clear();
        }
    }

    private static void Deliver(ICollabSink sink, object item)
    {
        try
        {
            if (item is ChatMessage m) sink.OnChat(m);
            else if (item is AnnotationEvent e) sink.OnAnnotation(e);
        }
        catch (Exception ex)
        {
            AppLog.Error("Sohbet/çizim olayı iletilemedi", ex);
        }
    }
}
