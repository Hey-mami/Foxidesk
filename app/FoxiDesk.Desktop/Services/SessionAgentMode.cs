using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Service;
using FoxiDesk.Desktop.Views;
using FoxiDesk.Windows.Clipboard;
using FoxiDesk.Windows.Service;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// S4-2: oturum ajanı modu (<c>FoxiDesk.exe --session-agent &lt;kanal&gt;</c>). Servis tarafından kullanıcının konsol
/// oturumunda SYSTEM olarak başlatılır; ana pencere, bildirim alanı menüsü veya dosya iletişim kutusu YOKTUR (SYSTEM
/// yetkisiyle kullanıcıya süreç başlatma yolu açmamak için). Yalnızca:
/// <list type="bullet">
/// <item>giriş masaüstünü izleyerek ekran yakalama (DXGI/GDI) ve girdi (SendInput) — oturum açma ekranı ve UAC dahil,</item>
/// <item>onay paneli (normal uygulamadaki ile aynı kurallar),</item>
/// <item>oturum boyunca her monitörde her zaman üstte bant (PLAN.md §5 kural 1: gizli mod yok).</item>
/// </list>
/// Ayrı bir exe yerine aynı uygulama: onay paneli ve bant kodu tek yerde kalır (aynı imzalı ikili, aynı görünüm).
/// </summary>
public static class SessionAgentMode
{
    public static int Run(App app, string pipeName)
    {
        if (!SecureDirectory.IsLocalSystem())
        {
            AppLog.Info("--session-agent yalnızca servis tarafından (SYSTEM) başlatılabilir.");
            return 5;
        }
        AppSettings.Persist = false; // SYSTEM profiline kullanıcı ayarı yazılmaz
        System.IO.Pipes.NamedPipeClientStream pipe;
        try
        {
            pipe = AgentPipe.ConnectAsync(pipeName, TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AppLog.Error("Ajan kanalına bağlanılamadı", ex);
            return 3;
        }

        int session = Process.GetCurrentProcess().SessionId;
        var indicator = new BannerIndicator(app.Dispatcher);
        using var clipboard = new WinClipboard();
        var services = new AgentServices
        {
            CreateCapturer = () => new DesktopFollowingCapturer(),
            Input = new DesktopFollowingInput(),
            Clipboard = clipboard,
            Consent = new ConsentPromptAdapter(app.Dispatcher, new AppSettings()),
            Indicator = indicator,
            WorkerThreadInit = () => InputDesktop.SyncCurrentThread(),
        };
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var server = new AgentServer(pipe, services, Environment.ProcessId, session);
        app.Startup += (_, _) => _ = Task.Run(async () =>
        {
            try
            {
                await server.RunAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Error("Ajan kanalı hata ile kapandı", ex);
            }
            finally
            {
                await server.DisposeAsync().ConfigureAwait(false);
                try { _ = app.Dispatcher.BeginInvoke(() => app.Shutdown(0)); }
                catch (InvalidOperationException) { }
            }
        });
        AppLog.Info($"Oturum ajanı başladı (oturum {session}).");
        return app.Run();
    }

    /// <summary>Bant: servis "oturum başladı" deyince her monitörde gösterilir; "Bağlantıyı kes" servise iletilir.</summary>
    private sealed class BannerIndicator(Dispatcher ui) : ISessionIndicator, IDisposable
    {
        private SessionBanners? _banners;
        private TrayIcon? _tray;

        public event Action? DisconnectRequested;

        public void Show(SessionInfo session) => ui.BeginInvoke(() =>
        {
            Close();
            var vm = new SessionViewModel(session);
            _banners = new SessionBanners(vm);
            _banners.DisconnectRequested += () => DisconnectRequested?.Invoke();
            _banners.Show();
            // Bildirim alanı simgesi yalnızca bağlantıyı kesmek için (ana pencere yok).
            _tray = new TrayIcon($"{UiText.Product}: {vm.PeerName} bağlı", () => DisconnectRequested?.Invoke(), () => { });
            _tray.Balloon(session.Unattended
                ? $"{vm.PeerName} katılımsız erişimle bu bilgisayara bağlandı. Bağlantıyı istediğiniz an üstteki banttan kesebilirsiniz."
                : $"{vm.PeerName} bu bilgisayara bağlandı. Bağlantıyı istediğiniz an üstteki banttan kesebilirsiniz.", warning: true);
        });

        public void Hide(string reason) => ui.BeginInvoke(Close);

        public void Dispose() => Close();

        private void Close()
        {
            _banners?.CloseAll();
            _banners = null;
            _tray?.Dispose();
            _tray = null;
        }
    }
}
