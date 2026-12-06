using System.IO;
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
        // S7 (P2): gecikme ölçüm deseni (docs/HIZ-TESTI.md). Ağ yok, kimlik yok; tek örnek kilidine takılmaz.
        if (args.Length > 0 && args[0] == "--latency-pattern")
            return Measure.LatencyPatternWindow.Run();
        // S4-2: servis modu komutları (tek örnek kilidinden önce: kullanıcı uygulaması açıkken de çalışmalı).
        // S4-4: --session-ui = servisin kullanıcı belirteciyle başlattığı arayüz ajanı (onay paneli, bant). Eski SYSTEM
        // "--session-agent" modu kaldırıldı: SYSTEM'de WPF çalışmaz (yakalama FoxiDesk.Service.exe --session-capture'da).
        if (args.Length > 0 && args[0] is "--session-ui" or "--install-service" or "--uninstall-service" or "--unattended-admin")
            return RunServiceCommand(args);

        var product = Brand.ProductName;
        // Tek örnek KULLANICI başına: cihaz kimliği ve ayarlar kullanıcıya özeldir. Aynı oturumda başka bir Windows
        // kullanıcısıyla (runas) açılan kopya ayrı bir cihazdır (CI duman testi bunu kullanır); portlar 45000–45009 içinde
        // sıradakini alır. Aynı kullanıcının ikinci kopyası mevcut pencereyi öne getirir.
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "user";
        using var mutex = new Mutex(initiallyOwned: true, $@"Local\{product}-App-{user}", out var created);
        if (!created)
        {
            if (EventWaitHandle.TryOpenExisting($@"Local\{product}-App-{user}-Activate", out var activate))
            {
                // Bu süreç ön planda (kullanıcı yeni açtı): ilk kopyanın penceresini öne getirmesine izin ver.
                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                using (activate) activate.Set();
                return 1;
            }
            MessageBox.Show($"{product} zaten çalışıyor.", product, MessageBoxButton.OK, MessageBoxImage.Information);
            return 1;
        }
        using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{product}-App-{user}-Activate");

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

    private static int RunServiceCommand(string[] args)
    {
        switch (args[0])
        {
            case "--install-service":
                return ServiceCommands.Install(args);
            case "--uninstall-service":
                return ServiceCommands.Uninstall(args);
        }

        // Arayüz ajanı ve yönetici penceresi: DLL'ler yalnızca uygulama dizini, System32 ve .NET çerçeve dizinlerinden.
        FoxiDesk.Windows.Service.DllHardening.Apply(FoxiDesk.Windows.Service.DllHardening.RuntimeDirs(typeof(Window), typeof(System.Windows.Forms.Form)));
        FoxiDesk.Core.Diagnostics.CoreDiagnostics.Warning += CoreWarningLog.Write;
        var app = new App();
        app.InitializeComponent();
        app.InstallBrandResources();
        app.DispatcherUnhandledException += (_, e) =>
        {
            AppLog.Error("Arayüz hatası (servis modu)", e.Exception);
            e.Handled = true;
        };
        var settings = AppSettings.Load();
        ThemeManager.Initialize(app, settings.Theme, settings.EffectiveAccent, watchSystem: false);

        if (args[0] == "--session-ui")
        {
            if (args.Length != 2)
                return 2;
            return SessionUiMode.Run(app, args[1], settings);
        }

        // --unattended-admin
        if (!FoxiDesk.Windows.Service.SecureDirectory.IsElevated())
        {
            MessageBox.Show("Katılımsız erişim ayarları yönetici izni gerektirir.", Brand.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return 5;
        }
        try
        {
            FoxiDesk.Windows.Service.SecureDirectory.Ensure(FoxiDesk.Windows.Service.ServicePaths.DataDir, usersCanRead: false);
            var store = new FoxiDesk.Core.Service.ServiceConfigStore(FoxiDesk.Windows.Service.ServicePaths.ConfigFile);
            var window = new Views.UnattendedAdminWindow(new Views.UnattendedAdminViewModel(store, FoxiDesk.Windows.Policy.HostPolicyReader.Current())) { Icon = AppIcons.Window };
            return app.Run(window);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Error("Katılımsız erişim ayarları açılamadı", ex);
            MessageBox.Show("Servis ayarları okunamadı: " + ex.Message, Brand.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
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
