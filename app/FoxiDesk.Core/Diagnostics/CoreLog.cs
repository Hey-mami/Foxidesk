using System.Diagnostics;

namespace FoxiDesk.Core.Diagnostics;

/// <summary>
/// Core içi tanılama günlüğü. KURAL: yalnızca meta veri (olay, kod, istisna türü) yazılır;
/// ekran, tuş, pano veya ad gibi içerik asla yazılmaz.
/// </summary>
internal static class CoreLog
{
    /// <summary>Testler ve uygulama için isteğe bağlı dinleyici.</summary>
    public static event Action<string>? Message;

    public static void Warn(string what, Exception? ex = null)
    {
        string line = ex is null ? what : $"{what}: {ex.GetType().Name}";
        Trace.TraceWarning(line);
        try { Message?.Invoke(line); }
        catch (Exception) { /* dinleyici hatası günlüğü bozamaz */ }
    }

    /// <summary>Olay işleyicilerini çağırır; işleyici istisnası çağıran döngüyü öldürmez.</summary>
    public static void Raise(Action? handler, string name)
    {
        if (handler is null) return;
        try { handler(); }
        catch (Exception ex) { Warn("event handler failed: " + name, ex); }
    }

    public static void Raise<T>(Action<T>? handler, T arg, string name)
    {
        if (handler is null) return;
        try { handler(arg); }
        catch (Exception ex) { Warn("event handler failed: " + name, ex); }
    }

    public static void Raise<T1, T2>(Action<T1, T2>? handler, T1 a, T2 b, string name)
    {
        if (handler is null) return;
        try { handler(a, b); }
        catch (Exception ex) { Warn("event handler failed: " + name, ex); }
    }

    /// <summary>Arka plan görevinin istisnasını gözlemler ve günlüğe yazar (ateşle-unut için).</summary>
    public static void Observe(Task task, string name)
    {
        task.ContinueWith(
            t => Warn("background task failed: " + name, t.Exception?.GetBaseException()),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
