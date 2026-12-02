using System.Threading;
using System.Windows;
using FoxiDesk.Core;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Windows.Identity;

namespace FoxiDesk.Desktop;

/// <summary>
/// Giriş noktası: ekran görüntüsü modu (<c>--screenshots</c>), tek örnek (ikinci kopya mevcut pencereyi öne getirir),
/// global hata yakalama, ayarlar + komut satırı (<c>--lan</c>, <c>--relay host:port --pin hex</c>, <c>--name</c>), cihaz kimliği.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "--screenshots" or "--layout-report")
            return Screenshots.ScreenshotRunner.Run(args);

        var product = Brand.ProductName;
        // WinForms uygulamasıyla aynı ad: ikisi aynı anda çalışmaz (aynı cihaz kimliği / portlar).
        using var mutex = new Mutex(initiallyOwned: true, $@"Local\{product}-App", out var created);
        if (!created)
        {
            if (EventWaitHandle.TryOpenExisting($@"Local\{product}-App-Activate", out var activate))
            {
                // Bu süreç ön planda (kullanıcı yeni açtı): ilk kopyanın penceresini öne getirmesine izin ver.
                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                using (activate) activate.Set();
                return 1;
            }
            MessageBox.Show($"{product} zaten çalışıyor.", product, MessageBoxButton.OK, MessageBoxImage.Information);
            return 1;
        }
        using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{product}-App-Activate");

        var app = new App();
        app.InitializeComponent();
        app.InstallBrandResources();
        app.DispatcherUnhandledException += (_, e) =>
        {
            ShowFriendlyError(e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppLog.Error("İşlenmemiş hata", e.ExceptionObject as Exception);
            TrayIcon.DisposeAll(); // süreç düşse de bildirim alanında hayalet simge kalmasın
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TrayIcon.DisposeAll();
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("Gözlemlenmemiş görev hatası", e.Exception.GetBaseException());
            e.SetObserved();
        };
        AsyncRelayCommand.Failed += ex => AppLog.Error("Komut hatası", ex);

        AppLog.Info("Uygulama başladı (WPF).");
        FoxiDesk.Core.Diagnostics.CoreDiagnostics.Warning += CoreWarningLog.Write;
        Viewer.ViewerLog.Message += (level, text, ex) =>
        {
            if (level == "error") AppLog.Error($"Viewer: {text}", ex);
            else AppLog.Info($"Viewer: {text}");
        };
        var settings = AppSettings.Load();
        var cliError = settings.ApplyCommandLine(args);
        if (cliError != null)
        {
            MessageBox.Show($"{cliError}\n\nKullanım: --relay sunucu:port --pin <64 hex> [--name Ad]  veya  --lan [--name Ad]",
                product, MessageBoxButton.OK, MessageBoxImage.Warning);
            return 2;
        }
        ThemeManager.Initialize(app, settings.Theme, settings.EffectiveAccent, watchSystem: true);

        CngDeviceIdentity identity;
        try
        {
            identity = new CngDeviceIdentity(AppPaths.DeviceCertFile);
        }
        catch (Exception ex)
        {
            AppLog.Error("Cihaz kimliği oluşturulamadı", ex);
            MessageBox.Show("Cihaz kimliği oluşturulamadı. Ayrıntı için app.log dosyasına bakın.", product, MessageBoxButton.OK, MessageBoxImage.Error);
            return 3;
        }

        int code;
        using (identity)
        {
            using var host = new AppHost(app, settings, identity);
            // İkinci kopya açılınca mevcut pencere öne gelir (§5.8).
            var listener = new Thread(() =>
            {
                while (activateEvent.WaitOne())
                {
                    try
                    {
                        app.Dispatcher.BeginInvoke(host.ShowMain);
                    }
                    catch (InvalidOperationException)
                    {
                        return;
                    }
                }
            })
            { IsBackground = true, Name = "Activate" };
            listener.Start();
            app.Startup += (_, _) =>
            {
                if (!host.Start(commandLineMode: args.Length > 0)) app.Shutdown(0);
            };
            code = app.Run();
        }
        TrayIcon.DisposeAll();
        AppLog.Info("Uygulama kapandı.");
        GC.KeepAlive(mutex);
        return code;
    }

    private static void ShowFriendlyError(Exception e)
    {
        AppLog.Error("Arayüz hatası", e);
        MessageBox.Show(
            "Beklenmeyen bir hata oluştu. İşleminize devam edebilirsiniz; sorun sürerse uygulamayı yeniden başlatın.\n\n" +
            $"Ayrıntılar şu dosyaya yazıldı:\n{AppPaths.LogFile}",
            Brand.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
