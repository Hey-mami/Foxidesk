using FoxiDesk.Windows.Identity;

namespace FoxiDesk.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Tek örnek: aynı oturumda ikinci kopya açılmaz (aynı cihaz kimliği/relay kaydı çakışmasın).
        using var mutex = new Mutex(initiallyOwned: true, $@"Local\{Ui.Product}-App", out var created);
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
        var settings = AppSettings.Load();
        var cliError = settings.ApplyCommandLine(args);
        if (cliError != null)
        {
            MessageBox.Show($"{cliError}\n\nKullanım: --relay sunucu:port --pin <64 hex> [--name Ad]",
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
