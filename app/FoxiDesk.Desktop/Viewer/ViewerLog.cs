namespace FoxiDesk.Desktop.Viewer;

/// <summary>
/// Viewer günlük kancası. Ajan A'nın günlükleyicisi (app.log) <see cref="Message"/>'a abone olur.
/// Yalnızca kodlar ve sabit metinler yazılır; karşı taraf içeriği, dosya adı, pano metni ASLA.
/// </summary>
public static class ViewerLog
{
    /// <summary>(düzey "info"/"error", metin, istisna).</summary>
    public static event Action<string, string, Exception?>? Message;

    internal static void Info(string text) => Raise("info", text, null);

    internal static void Error(string text, Exception? ex) => Raise("error", text, ex);

    private static void Raise(string level, string text, Exception? ex)
    {
        try
        {
            Message?.Invoke(level, text, ex);
        }
        catch (Exception)
        {
            // Günlükleme hatası viewer'ı durdurmaz.
        }
    }
}
