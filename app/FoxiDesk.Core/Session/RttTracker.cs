namespace FoxiDesk.Core.Session;

/// <summary>
/// PING/PONG ile gidiş-dönüş süresi (RTT) ölçümü (Faz 7, YOL-HARITASI §7.2). PING yükü gönderenin zaman
/// damgasıdır; karşılığı olan PONG gelince süre yerel tekdüze saatle (gönderim anından) hesaplanır — duvar saati
/// atlamaları sonucu bozmaz. Son <see cref="Remember"/> PING hatırlanır; bilinmeyen/daha eski PONG yok sayılır.
/// Kararlılık: eskiden yalnızca 4 PING hatırlanıyordu — RTT 4 PING aralığını aşınca (ör. kuyrukta bekleyen karelerin
/// arkasındaki PONG, yüklü makine) her PONG'un kaydı silinmiş oluyor ve RTT hiç ölçülemiyordu.
/// İş parçacığı güvenli (PING döngüsü ve okuma döngüsü ayrı iş parçacıklarıdır).
/// </summary>
internal sealed class RttTracker(Func<long>? clockMs = null)
{
    internal const int Remember = 32;
    private readonly Func<long> _clock = clockMs ?? (() => Environment.TickCount64);
    private readonly Lock _lock = new();
    private readonly (ulong Value, long SentAt, bool Used)[] _pending = new (ulong, long, bool)[Remember];
    private int _next;
    private long _lastRttMs = -1;
    private double _smoothedMs = -1;
    private int _sent, _matched, _unknown;

    /// <summary>Tanı (test): gönderilen PING, eşleşen PONG ve tanınmayan (eski/bilinmeyen) PONG sayıları.</summary>
    internal (int Sent, int Matched, int Unknown) Counters
    {
        get { lock (_lock) return (_sent, _matched, _unknown); }
    }

    /// <summary>Son ölçülen RTT; henüz ölçülmediyse null.</summary>
    public TimeSpan? Last
    {
        get
        {
            long v = Interlocked.Read(ref _lastRttMs);
            return v < 0 ? null : TimeSpan.FromMilliseconds(v);
        }
    }

    /// <summary>Yumuşatılmış RTT (EWMA, α=1/4); henüz ölçülmediyse null.</summary>
    public TimeSpan? Smoothed
    {
        get
        {
            lock (_lock)
                return _smoothedMs < 0 ? null : TimeSpan.FromMilliseconds(_smoothedMs);
        }
    }

    public void OnPingSent(ulong value)
    {
        lock (_lock)
        {
            _sent++;
            _pending[_next] = (value, _clock(), true);
            _next = (_next + 1) % Remember;
        }
    }

    /// <summary>PONG geldi. Bizim gönderdiğimiz bir PING'in yanıtıysa RTT'yi döner.</summary>
    public bool TryOnPong(ulong value, out TimeSpan rtt)
    {
        lock (_lock)
        {
            for (int i = 0; i < Remember; i++)
            {
                var (v, sentAt, used) = _pending[i];
                if (!used || v != value)
                    continue;
                _pending[i] = default;
                _matched++;
                long ms = Math.Max(0, _clock() - sentAt);
                Interlocked.Exchange(ref _lastRttMs, ms);
                _smoothedMs = _smoothedMs < 0 ? ms : _smoothedMs * 0.75 + ms * 0.25;
                rtt = TimeSpan.FromMilliseconds(ms);
                return true;
            }
            _unknown++;
        }
        rtt = default;
        return false;
    }
}
