using System.Collections.Concurrent;
using System.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Screen;

namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>
/// S7 (P6): viewer'ın görüntü boru hattı — ağ okuma, çözme ve çizim ayrı iş parçacıklarında.
/// <list type="bullet">
/// <item>Ağ iş parçacığı VIDEO_FRAME'i yalnızca sıraya koyar (<see cref="EnqueueFrame"/>); UI'ı ve çözücüyü beklemez.
///   Sıra küçüktür (<see cref="QueueCapacity"/>): çözücü kalıcı olarak ağdan yavaşsa ağ okuması orada bekler
///   (TCP geri basıncı) — bellek ve gecikme birikmez, kare atılmaz (H.264 referans zinciri bozulmaz).</item>
/// <item>Ayrı çözme iş parçacığı her kareyi sırayla çözer (<see cref="VideoPresenter"/>) ve değişen bölgeleri
///   <see cref="LatestFrameBuffer"/>'a yazar. Bekleyen çizim yoksa bir çizim planlar (<c>scheduleDraw</c>, beklemez).</item>
/// <item>UI çizim sırası gelince yalnızca en son kareyi (birikmiş bölgelerle) çizer; aradaki kareler atlanır.</item>
/// <item>Sıra korunur: VIDEO_CONFIG ve TILES de aynı iş parçacığından geçer (<see cref="Post"/>/<see cref="Run"/>),
///   böylece net JPEG karoları kendinden önceki video karelerinin altında kalmaz.</item>
/// </list>
/// </summary>
internal sealed class VideoPipeline : IDisposable
{
    /// <summary>Çözülmeyi bekleyen en çok iş (kare). Küçük tutulur: gecikme ≈ sıra × çözme süresi.</summary>
    public const int QueueCapacity = 3;

    private readonly record struct Job(VideoFrameUpdate? Frame, long Arrived, Action? Action, ManualResetEventSlim? Done);

    private readonly VideoPresenter _video;
    private readonly LatestFrameBuffer _frames;
    private readonly ViewerMetrics? _metrics;
    private readonly Action _requestKeyframe;
    private readonly Action<LatestFrameBuffer> _scheduleDraw;
    private readonly Action<Exception>? _onError;
    private readonly BlockingCollection<Job> _jobs = new(new ConcurrentQueue<Job>(), QueueCapacity);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private int _disposed;

    /// <param name="requestKeyframe">Çözme iş parçacığından: KEYFRAME_REQ gönderilmeli (sıraya koymalı, beklememeli).</param>
    /// <param name="scheduleDraw">Çözme iş parçacığından: UI'da <see cref="LatestFrameBuffer.Drain"/> planlanmalı (beklememeli).</param>
    public VideoPipeline(VideoPresenter video, LatestFrameBuffer frames, ViewerMetrics? metrics,
                         Action requestKeyframe, Action<LatestFrameBuffer> scheduleDraw, Action<Exception>? onError = null)
    {
        _video = video;
        _frames = frames;
        _metrics = metrics;
        _requestKeyframe = requestKeyframe;
        _scheduleDraw = scheduleDraw;
        _onError = onError;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Viewer video çözme" };
        _thread.Start();
    }

    /// <summary>Çözülen kare sayısı (test/tanılama).</summary>
    public int Decoded => Volatile.Read(ref _decoded);
    private int _decoded;

    /// <summary>
    /// Ağ iş parçacığı: kareyi çözme sırasına koyar. Yalnızca sıra doluysa (çözücü ağdan yavaş) yer açılana kadar bekler.
    /// </summary>
    public void EnqueueFrame(VideoFrameUpdate frame) => Add(new Job(frame, Stopwatch.GetTimestamp(), null, null));

    /// <summary>İşi sıradaki karelerden sonra çözme iş parçacığında çalıştırır (beklemez).</summary>
    public void Post(Action action) => Add(new Job(null, 0, action, null));

    /// <summary>
    /// İşi sıradaki karelerden sonra çözme iş parçacığında çalıştırır ve bitmesini bekler (en çok <paramref name="timeout"/>).
    /// Bitti mi?
    /// </summary>
    public bool Run(Action action, TimeSpan timeout)
    {
        using var done = new ManualResetEventSlim(false);
        if (!Add(new Job(null, 0, action, done)))
            return false;
        try
        {
            return done.Wait(timeout, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private bool Add(Job job)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        try
        {
            return _jobs.TryAdd(job, Timeout.Infinite, _cts.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
        {
            return false; // kapanıyor
        }
    }

    private void Loop()
    {
        try
        {
            foreach (var job in _jobs.GetConsumingEnumerable(_cts.Token))
            {
                try
                {
                    if (job.Frame is { } f)
                        DecodeOne(f, job.Arrived);
                    else
                        job.Action?.Invoke();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    _onError?.Invoke(e); // tek bir işin hatası boru hattını durdurmaz
                }
                finally
                {
                    try { job.Done?.Set(); }
                    catch (ObjectDisposedException) { } // bekleyen vazgeçti (zaman aşımı/kapanış)
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Dispose
        }
    }

    private void DecodeOne(VideoFrameUpdate f, long arrived)
    {
        long start = Stopwatch.GetTimestamp();
        var r = _video.Decode(f);
        if (r.NeedKeyframe) _requestKeyframe();
        if (r.Frame is not { } d) return;
        Interlocked.Increment(ref _decoded);
        _metrics?.OnDecoded(Stopwatch.GetElapsedTime(arrived, start).TotalMilliseconds, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        // Çözücü tamponu bir sonraki Decode'a kadar geçerli: bölgeler burada (aynı iş parçacığında) kopyalanır.
        bool schedule = _frames.Publish(d.Width, d.Height, d.Stride, d.Bgra, r.Rects, out bool replaced);
        if (replaced) _metrics?.OnDropped();
        if (schedule) _scheduleDraw(_frames);
    }

    /// <summary>Boru hattını durdurur (bekleyen işler atılır). Çözücüyü serbest bırakmaz (<see cref="VideoPresenter"/>'ın işi).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        _jobs.CompleteAdding();
        if (Thread.CurrentThread != _thread)
            _thread.Join(TimeSpan.FromSeconds(3));
        // _jobs/_cts bilinçli olarak serbest bırakılmaz: Join zaman aşımına uğrarsa iş parçacığı hâlâ onları kullanıyor olabilir
        // (yönetilen nesneler, GC toplar).
    }
}
