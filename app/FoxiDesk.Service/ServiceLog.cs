using System.Globalization;
using System.Text;
using FoxiDesk.Core.Diagnostics;

namespace FoxiDesk.Service;

/// <summary>
/// S4-2: servisin tanılama logu (%ProgramData%\&lt;Ürün&gt;\Service\service.log; yalnızca SYSTEM + Administrators).
/// KURAL: yalnızca meta veri — ekran, tuş, pano, şifre asla yazılmaz. 1 MB'ı aşınca .1'e döndürülür.
/// </summary>
internal static class ServiceLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly Lock Gate = new();
    private static string? s_path;

    public static void Start(string path)
    {
        s_path = path;
        CoreDiagnostics.Warning += line => Write("core: " + line);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write("unhandled: " + (e.ExceptionObject as Exception)?.GetType().Name);
    }

    public static void Write(string line)
    {
        var path = s_path;
        if (path is null)
            return;
        try
        {
            lock (Gate)
            {
                var dir = Path.GetDirectoryName(path);
                if (dir is null || !Directory.Exists(dir))
                    return; // dizin henüz ACL'lenmedi (HostService oluşturur)
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path,
                    DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " " + line.ReplaceLineEndings(" ") + Environment.NewLine,
                    Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Log yazılamazsa servis çalışmayı sürdürür.
        }
    }
}
