using FoxiDesk.Windows.Identity;

namespace FoxiDesk.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Tek örnek kullanıcı başına (WPF uygulamasıyla aynı ad): aynı kullanıcının ikinci kopyası açılmaz (aynı cihaz kimliği).
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "user";
        using var mutex = new Mutex(initiallyOwned: true, $@"Local\{Ui.Product}-App-{user}", out var created);
        if (!created)
        {
            MessageBox.Show($"{Ui.Product} zaten çalışıyor.", Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowFriendlyError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("İşlenmemiş hata", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("Gözlemlenmemiş görev hatası", e.Exception.GetBaseException());
            e.SetObserved();
        };

        AppLog.Info("Uygulama başladı.");
        FoxiDesk.Core.Diagnostics.CoreDiagnostics.Warning += CoreWarningLog.Write;
        var settings = AppSettings.Load();
        var cliError = settings.ApplyCommandLine(args);
        if (cliError != null)
        {
            MessageBox.Show($"{cliError}\n\nKullanım: --relay sunucu:port --pin <64 hex> [--name Ad]  veya  --lan [--name Ad]",
                Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }

        CngDeviceIdentity identity;
        try
        {
            identity = new CngDeviceIdentity(AppPaths.DeviceCertFile);
        }
        catch (Exception ex)
        {
            AppLog.Error("Cihaz kimliği oluşturulamadı", ex);
            MessageBox.Show("Cihaz kimliği oluşturulamadı. Ayrıntı için app.log dosyasına bakın.",
                Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 3;
        }

        using (identity)
        {
            Application.Run(new MainForm(settings, identity));
        }
        AppLog.Info("Uygulama kapandı.");
        GC.KeepAlive(mutex);
        return 0;
    }

    private static void ShowFriendlyError(Exception e)
    {
        AppLog.Error("Arayüz hatası", e);
        MessageBox.Show(
            "Beklenmeyen bir hata oluştu. İşleminize devam edebilirsiniz; sorun sürerse uygulamayı yeniden başlatın.\n\n" +
            $"Ayrıntılar şu dosyaya yazıldı:\n{AppPaths.LogFile}",
            Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

/// <summary>
/// Core uyarılarını app.log'a yazar (yalnızca meta veri: olay, kod, istisna türü/mesajı). Geri çekilme döngüleri logu
/// doldurmasın diye aynı uyarı (ilk " | " öncesi kısım) 5 dakikada en fazla bir kez yazılır; atlananların sayısı eklenir.
/// </summary>
internal static class CoreWarningLog
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private static readonly Dictionary<string, (long Ticks, int Suppressed)> Seen = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    public static void Write(string line)
    {
        var sep = line.IndexOf(" | ", StringComparison.Ordinal);
        var key = sep < 0 ? line : line[..sep];
        int suppressed;
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (Seen.TryGetValue(key, out var e) && now - e.Ticks < (long)Window.TotalMilliseconds)
            {
                Seen[key] = (e.Ticks, e.Suppressed + 1);
                return;
            }
            if (Seen.Count > 256) Seen.Clear();
            suppressed = e.Suppressed;
            Seen[key] = (now, 0);
        }
        AppLog.Info(suppressed > 0 ? $"Core: {line} (önceki 5 dk'da {suppressed} kez daha)" : $"Core: {line}");
    }
}
