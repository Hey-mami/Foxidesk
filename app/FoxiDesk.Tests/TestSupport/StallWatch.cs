using System.Diagnostics;

namespace FoxiDesk.Tests.TestSupport;

/// <summary>
/// Kararlılık tanısı: iş parçacığı havuzu / zamanlayıcı takılmalarını ölçer. Havuzda 50 ms'lik bir bekleme döngüsü çalışır;
/// beklenenden 100 ms'den fazla geç uyanırsa (havuz açlığı, GC duraklaması, aşırı yüklü makine) kaydedilir. Zaman aşımı
/// iletilerine eklenir: CI'da düşen bir testin nedeni "makine durdu" mu yoksa ürün mü, logdan ayırt edilebilsin.
/// </summary>
internal static class StallWatch
{
    private static readonly Lock Gate = new();
    private static readonly Queue<(long At, long LagMs)> Stalls = new();
    private static int _started;

    public static void EnsureStarted()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                long t0 = Stopwatch.GetTimestamp();
                await Task.Delay(50).ConfigureAwait(false);
                long lag = (long)Stopwatch.GetElapsedTime(t0).TotalMilliseconds - 50;
                if (lag <= 100)
                    continue;
                lock (Gate)
                {
                    Stalls.Enqueue((Environment.TickCount64, lag));
                    while (Stalls.Count > 64)
                        Stalls.Dequeue();
                }
            }
        });
    }

    /// <summary>Son <paramref name="windowMs"/> içindeki takılmalar ve havuz durumu (tek satır).</summary>
    public static string Report(long windowMs = 20_000)
    {
        long now = Environment.TickCount64;
        string stalls;
        lock (Gate)
        {
            var recent = Stalls.Where(s => now - s.At <= windowMs).ToList();
            stalls = recent.Count == 0
                ? "takılma yok"
                : $"{recent.Count} takılma, en uzun {recent.Max(s => s.LagMs)} ms, son {(now - recent[^1].At) / 1000.0:F1} sn önce";
        }
        ThreadPool.GetMinThreads(out int minW, out _);
        return $"[havuz: {ThreadPool.ThreadCount} iş parçacığı (en az {minW}), kuyruk {ThreadPool.PendingWorkItemCount}; " +
               $"son {windowMs / 1000} sn: {stalls}]";
    }
}
