using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Screen;

namespace FoxiDesk.Core.Session;

/// <summary>
/// S5-4: paylaşılan ekran yakalama. Aynı monitörü izleyen tüm oturumlar TEK yakalayıcıyı (<see cref="ScreenFeed"/>)
/// paylaşır; farklı monitör seçen oturum o monitörün yakalayıcısına geçer (yoksa açılır). Kodlama (JPEG/H.264),
/// geri basınç ve uyarlanabilir kalite oturum başınadır (her izleyicinin bağlantısı farklıdır).
/// <para>Tasarım: yakalama iş parçacığı kareyi ortak <see cref="TileDiffer"/> tamponuna yazma kilidi altında kopyalar ve
/// değişen karoları her abonenin kendi <see cref="DirtyTileMap"/>'ine ekler. Oturumun gönderme iş parçacığı okuma kilidi
/// altında kodlar (tampon sabit), ağa ise kilit DIŞINDA yazar: yavaş bir izleyici yakalamayı ve diğer izleyicileri
/// bekletmez.</para>
/// </summary>
internal sealed class ScreenFeeds(IHostPlatform platform, Timings timings)
{
    private readonly Lock _lock = new();
    private readonly List<ScreenFeed> _feeds = [];

    /// <summary>Test/tanılama: çalışan yakalayıcı sayısı.</summary>
    internal int ActiveFeeds
    {
        get { lock (_lock) return _feeds.Count; }
    }

    /// <summary>Varsayılan (<paramref name="monitor"/> null: birincil) veya verilen monitöre abone olur; hazır olana kadar bekler.</summary>
    public ScreenSubscription Subscribe(int? monitor, CancellationToken ct)
    {
        ScreenSubscription sub;
        lock (_lock)
        {
            var feed = Find(monitor, null);
            if (feed is null)
            {
                feed = new ScreenFeed(platform, timings, monitor);
                _feeds.Add(feed);
                feed.Start();
            }
            sub = feed.AddSubscriber(this);
        }
        try
        {
            sub.Feed.WaitReady(ct);
        }
        catch
        {
            sub.Dispose();
            throw;
        }
        return sub;
    }

    /// <summary>
    /// SELECT_MONITOR: başka bir yakalayıcı o monitörü gösteriyorsa ona geçilir; yakalayıcıyı yalnızca bu oturum kullanıyorsa
    /// yakalayıcı monitör değiştirir (eski davranış, servis modunda tek yakalayıcı); paylaşılıyorsa yeni yakalayıcı açılır
    /// (diğer izleyicilerin görüntüsü değişmez). Geçersiz indeks yok sayılır. Dönen abonelik geçerli olandır.
    /// </summary>
    public ScreenSubscription Select(ScreenSubscription sub, int monitor, CancellationToken ct)
    {
        var current = sub.Feed;
        lock (_lock)
        {
            if (current.Fault is null && (current.CurrentIndex == monitor || !current.Monitors.Any(m => m.Index == monitor)))
                return sub;
            if (Find(monitor, current) is null && current.SubscriberCount == 1 && current.Fault is null)
            {
                current.RequestSelect(monitor);
                return sub;
            }
        }
        sub.Dispose(); // önce bırak: tek kullanıcılı yakalayıcı kapanır (servis vekilinde yakalayıcılar çakışmasın)
        return Subscribe(monitor, ct);
    }

    internal void Release(ScreenSubscription sub)
    {
        ScreenFeed? stop = null;
        lock (_lock)
        {
            if (sub.Feed.RemoveSubscriber(sub) == 0)
            {
                _feeds.Remove(sub.Feed);
                stop = sub.Feed;
            }
        }
        stop?.Stop();
    }

    private ScreenFeed? Find(int? monitor, ScreenFeed? except)
    {
        foreach (var f in _feeds)
        {
            if (ReferenceEquals(f, except) || f.Fault is not null)
                continue;
            // monitor null (yeni izleyici, birincil): yalnızca ŞU AN birincildeki (veya birincil için açılıp henüz
            // hazır olmayan) yakalayıcı. Requested null ile açılıp sonra RequestSelect ile başka monitöre geçmiş tek
            // kullanıcılı yakalayıcı eşleşmez (S6-0: ikinci izleyici ilkinin seçtiği monitörde başlamasın).
            bool match = monitor is null
                ? (f.CurrentIsPrimary && !f.SelectPending) || (f.CurrentIndex < 0 && f.Requested is null)
                : f.CurrentIndex == monitor || (f.CurrentIndex < 0 && f.Requested == monitor);
            if (match)
                return f;
        }
        return null;
    }
}

/// <summary>Bir oturumun bir yakalayıcıdaki aboneliği. Dispose: abonelikten çıkar (son aboneyse yakalayıcı kapanır).</summary>
internal sealed class ScreenSubscription : IDisposable
{
    private readonly AutoResetEvent _signal = new(false);
    private ScreenFeeds? _owner;

    public ScreenSubscription(ScreenFeed feed, ScreenFeeds owner, int tileSize)
    {
        Feed = feed;
        _owner = owner;
        Dirty = new DirtyTileMap(tileSize);
    }

    public ScreenFeed Feed { get; }

    /// <summary>Bu oturuma henüz gönderilmemiş değişen bölgeler. Yakalayıcı yazma kilidiyle yazar; oturum okuma kilidiyle okur.</summary>
    public DirtyTileMap Dirty { get; }

    public void Signal()
    {
        try { _signal.Set(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Yeni kare (veya durum değişikliği) ya da zaman aşımı/iptal bekler.</summary>
    public void Wait(TimeSpan timeout, CancellationToken ct) =>
        WaitHandle.WaitAny([_signal, ct.WaitHandle], timeout);

    public void Dispose()
    {
        var owner = Interlocked.Exchange(ref _owner, null);
        if (owner is null)
            return;
        owner.Release(this);
        _signal.Dispose();
    }
}

/// <summary>
/// Tek monitörün yakalayıcısı: kendi iş parçacığında <see cref="IScreenCapturer.Capture"/> çağırır ve aboneleri uyandırır.
/// Ortak durum (<see cref="Differ"/>, monitörler, imleç) yalnızca <see cref="EnterRead"/> içinde okunmalıdır.
/// </summary>
internal sealed class ScreenFeed : IDisposable
{
    private readonly IHostPlatform _platform;
    private readonly Timings _t;
    private readonly ReaderWriterLockSlim _rw = new(LockRecursionPolicy.NoRecursion);
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly List<ScreenSubscription> _subs = [];
    private Thread? _thread;
    private volatile bool _stop;
    private volatile Exception? _fault;
    private volatile IReadOnlyList<MonitorInfo> _monitors = [];
    private volatile int _currentIndex = -1;
    private volatile bool _currentPrimary;
    private int _pendingSelect = -1;
    private int _subscriberCount; // ScreenFeeds kilidi altında

    public ScreenFeed(IHostPlatform platform, Timings timings, int? requested)
    {
        _platform = platform;
        _t = timings;
        Requested = requested;
    }

    public int? Requested { get; }
    public Exception? Fault => _fault;
    public int CurrentIndex => _currentIndex;
    public bool CurrentIsPrimary => _currentPrimary;
    public IReadOnlyList<MonitorInfo> Monitors => _monitors;
    public int SubscriberCount => _subscriberCount;

    // ── Okuma kilidi altında okunur ──
    public TileDiffer Differ { get; } = new();
    public MonitorInfo? Current { get; private set; }
    public int MonitorVersion { get; private set; }
    /// <summary>Monitör değişti (aynı boyutta olsa da yeni görüntü): video anahtar kareyle başlamalı.</summary>
    public int SourceVersion { get; private set; }
    public CursorState? Cursor { get; private set; }
    public CursorShape? Shape { get; private set; }
    public int CursorVersion { get; private set; }
    public int ShapeVersion { get; private set; }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "FoxiDesk screen feed" };
        _thread.Start();
    }

    public ReadScope EnterRead()
    {
        _rw.EnterReadLock();
        return new ReadScope(_rw);
    }

    public readonly struct ReadScope(ReaderWriterLockSlim rw) : IDisposable
    {
        public void Dispose() => rw.ExitReadLock();
    }

    public void WaitReady(CancellationToken ct)
    {
        _ready.Wait(ct);
        if (_fault is { } f)
            throw new InvalidOperationException("Ekran yakalama başlatılamadı.", f);
    }

    /// <summary>Monitör değişikliği istendi ama yakalama iş parçacığı henüz uygulamadı.</summary>
    public bool SelectPending => Volatile.Read(ref _pendingSelect) >= 0;

    public void RequestSelect(int monitor)
    {
        Volatile.Write(ref _pendingSelect, monitor);
    }

    public ScreenSubscription AddSubscriber(ScreenFeeds owner)
    {
        var sub = new ScreenSubscription(this, owner, Differ.TileSize);
        _subscriberCount++;
        _rw.EnterWriteLock();
        try
        {
            _subs.Add(sub);
            if (Differ.Buffer is not null)
            {
                // Geç katılan izleyici: tüm ekran bir kez gönderilsin.
                sub.Dirty.EnsureSize(Differ.Width, Differ.Height);
                sub.Dirty.AddAll();
            }
        }
        finally
        {
            _rw.ExitWriteLock();
        }
        return sub;
    }

    /// <returns>Kalan abone sayısı.</returns>
    public int RemoveSubscriber(ScreenSubscription sub)
    {
        _rw.EnterWriteLock();
        try { _subs.Remove(sub); }
        finally { _rw.ExitWriteLock(); }
        return --_subscriberCount;
    }

    /// <summary>Yakalama iş parçacığını durdurur ve bitmesini bekler (yakalayıcı o iş parçacığında kapatılır).</summary>
    public void Dispose() => Stop();

    public void Stop()
    {
        _stop = true;
        if (_thread is not { } t || t == Thread.CurrentThread)
            return;
        t.Join();
        _ready.Dispose();
        _rw.Dispose();
    }

    private void Run()
    {
        IScreenCapturer? capturer = null;
        try
        {
            capturer = _platform.CreateCapturer();
            if (Requested is int want && want != capturer.SelectedMonitor && capturer.GetMonitors().Any(m => m.Index == want))
                capturer.SelectMonitor(want);
            var monitors = LoadMonitors(capturer);
            WithWriteLock(() => SetMonitors(monitors, capturer.SelectedMonitor, force: true));
            _ready.Set();
            int lastW = -1, lastH = -1;
            while (!_stop)
            {
                int sel = Interlocked.Exchange(ref _pendingSelect, -1);
                if (sel >= 0 && sel != capturer.SelectedMonitor && _monitors.Any(m => m.Index == sel))
                {
                    capturer.SelectMonitor(sel);
                    var reloaded = LoadMonitors(capturer);
                    WithWriteLock(() =>
                    {
                        SetMonitors(reloaded, capturer.SelectedMonitor, force: true);
                        Differ.Reset();
                        foreach (var s in _subs)
                            s.Dirty.Clear();
                        SourceVersion++;
                        Cursor = null;
                    });
                    lastW = lastH = -1;
                    SignalAll();
                }

                var frame = capturer.Capture(_t.CaptureTimeout);
                if (frame is null)
                    continue;
                if (frame.Width is < 1 or > ushort.MaxValue || frame.Height is < 1 or > ushort.MaxValue)
                    throw new InvalidOperationException("Desteklenmeyen ekran boyutu.");
                // Çözünürlük/DPI/monitör düzeni değişmiş olabilir: monitör listesini yenile (fare eşlemesi güncel monitörü
                // kullansın); değiştiyse oturumlar SCREEN_INFO'yu yeniden gönderir.
                List<MonitorInfo>? reload = null;
                if (frame.FullFrame || frame.Width != lastW || frame.Height != lastH)
                {
                    lastW = frame.Width;
                    lastH = frame.Height;
                    reload = LoadMonitors(capturer);
                }
                int selected = capturer.SelectedMonitor;
                WithWriteLock(() =>
                {
                    if (reload is not null)
                        SetMonitors(reload, selected, force: false);
                    var changed = Differ.FindChanged(frame);
                    foreach (var s in _subs)
                    {
                        s.Dirty.EnsureSize(frame.Width, frame.Height);
                        foreach (var r in changed)
                            s.Dirty.Add(r);
                    }
                    if (frame.Cursor is { } c)
                    {
                        if (c.Shape is { } shape)
                        {
                            Shape = shape;
                            ShapeVersion++;
                        }
                        var pos = c with { Shape = null };
                        if (c.Shape is not null || Cursor is null || Cursor != pos)
                        {
                            Cursor = pos;
                            CursorVersion++;
                        }
                    }
                });
                SignalAll();
            }
        }
        catch (Exception ex)
        {
            if (!_stop)
                CoreLog.Warn("screen capture failed", ex);
            _fault = ex;
        }
        finally
        {
            _ready.Set();
            SignalAll();
            if (capturer is not null)
            {
                try { capturer.Dispose(); }
                catch (Exception ex) { CoreLog.Warn("capturer dispose failed", ex); }
            }
        }
    }

    private void WithWriteLock(Action a)
    {
        _rw.EnterWriteLock();
        try { a(); }
        finally { _rw.ExitWriteLock(); }
    }

    private void SignalAll()
    {
        ScreenSubscription[] subs;
        _rw.EnterReadLock();
        try { subs = [.. _subs]; }
        finally { _rw.ExitReadLock(); }
        foreach (var s in subs)
            s.Signal();
    }

    /// <summary>Yazma kilidi altında. Liste veya seçili monitör değiştiyse sürüm artar (oturumlar SCREEN_INFO gönderir).</summary>
    private void SetMonitors(List<MonitorInfo> monitors, int selected, bool force)
    {
        var current = monitors.FirstOrDefault(m => m.Index == selected) ?? monitors[0];
        if (force || !monitors.SequenceEqual(_monitors) || current != Current)
            MonitorVersion++;
        _monitors = monitors;
        Current = current;
        _currentIndex = current.Index;
        _currentPrimary = current.Primary;
    }

    private static List<MonitorInfo> LoadMonitors(IScreenCapturer capturer)
    {
        var list = capturer.GetMonitors()
            .Where(m => m.Width is >= 1 and <= ushort.MaxValue && m.Height is >= 1 and <= ushort.MaxValue && m.Index >= 0)
            .DistinctBy(m => m.Index)
            .Take(ProtocolLimits.MaxMonitors)
            .ToList();
        if (list.Count == 0)
            throw new InvalidOperationException("Monitör bulunamadı.");
        if (!list.Any(m => m.Index == capturer.SelectedMonitor))
            capturer.SelectMonitor((list.FirstOrDefault(m => m.Primary) ?? list[0]).Index); // seçili monitör yok oldu → birincil
        return list;
    }
}
