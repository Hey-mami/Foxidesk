namespace FoxiDesk.App;

/// <summary>
/// Basit uygulama logu (%AppData%\Ürün\app.log). Kural: içerik yok — ekran, tuş, pano metni,
/// anahtar veya şifre asla yazılmaz. Yalnızca olay adı, hata türü ve mesajı.
/// </summary>
internal static class AppLog
{
    private const long MaxSize = 5 * 1024 * 1024;
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INF", message);

    public static void Error(string context, Exception? e) =>
        Write("ERR", e == null ? context : $"{context}: {e.GetType().FullName}: {e.Message}{Environment.NewLine}{e.StackTrace}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var path = AppPaths.LogFile;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxSize)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Log yazılamazsa uygulama çalışmaya devam eder.
        }
    }
}
