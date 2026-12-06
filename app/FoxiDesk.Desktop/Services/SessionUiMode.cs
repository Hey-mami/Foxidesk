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
/// S4-4: servis modunun arayüz ajanı (<c>FoxiDesk.exe --session-ui &lt;kanal&gt;</c>). Servis tarafından oturum açmış
/// KULLANICININ belirteciyle (<c>WTSQueryUserToken</c> + <c>CreateProcessAsUser</c>) başlatılır; SYSTEM yetkisi yoktur.
/// SYSTEM olarak çalıştırılırsa reddeder (zengin arayüz SYSTEM'de çalışmaz). Ana pencere, ayarlar veya dosya iletişim
/// kutusu yoktur. Yalnızca:
/// <list type="bullet">
/// <item>onay paneli (normal uygulamadaki ile aynı kurallar: varsayılan ret, 30 sn zaman aşımı, engelleme listesi),</item>
/// <item>oturum boyunca her monitörde her zaman üstte bant + bildirim alanı simgesi (PLAN.md §5 kural 1),</item>
/// <item>pano (kullanıcının panosu kullanıcının sürecinde okunur/yazılır).</item>
/// </list>
/// Ekran yakalama ve girdi ayrı, arayüzsüz SYSTEM sürecindedir (<c>FoxiDesk.Service.exe --session-capture</c>).
/// Kanal sunucusu doğrulanır: sahibi SYSTEM/Administrators ve sunucu süreci oturum 0'da (<see cref="AgentPipe.ConnectAsync"/>).
/// </summary>
public static class SessionUiMode
{
    public static int Run(App app, string pipeName, AppSettings settings)
    {
        if (SecureDirectory.IsLocalSystem())
        {
            AppLog.Info("--session-ui SYSTEM olarak çalıştırılamaz (kullanıcı belirteciyle başlatılır).");
            return 5;
        }
        AppSettings.Persist = false; // kullanıcının normal uygulamasının ayar dosyasıyla yarışma; engelleme bu süreçte geçerli
        System.IO.Pipes.NamedPipeClientStream pipe;
        try
        {
            pipe = AgentPipe.ConnectAsync(pipeName, TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AppLog.Error("Arayüz ajanı kanalına bağlanılamadı", ex);
            return 3;
        }

        int session = Process.GetCurrentProcess().SessionId;
        var indicator = new BannerIndicator(app.Dispatcher, new HostSessionHistory(SessionHistoryStores.Default)); // S5-3: geçmiş
        using var clipboard = new WinClipboard();
        var services = new UiAgentServices
        {
            Clipboard = clipboard,
            Consent = new ConsentPromptAdapter(app.Dispatcher, settings),
            Indicator = indicator,
            Tools = new HostToolsUi(app.Dispatcher), // S5-3: yeniden başlatma onayı + kilitleme
        };
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var server = new UiAgentServer(pipe, services, Environment.ProcessId, session);
        app.Startup += (_, _) => _ = Task.Run(async () =>
        {
            try
            {
                await server.RunAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Error("Arayüz ajanı kanalı hata ile kapandı", ex);
            }
            finally
            {
                await server.DisposeAsync().ConfigureAwait(false);
                try { _ = app.Dispatcher.BeginInvoke(() => app.Shutdown(0)); }
                catch (InvalidOperationException) { }
            }
        });
        AppLog.Info($"Arayüz ajanı başladı (oturum {session}).");
        int code = app.Run();
        TrayIcon.DisposeAll(); // bildirim alanında hayalet simge kalmasın
        return code;
    }

    /// <summary>Bant: servis "oturum başladı" deyince her monitörde gösterilir; "Bağlantıyı kes" servise iletilir.</summary>
    private sealed class BannerIndicator(Dispatcher ui, HostSessionHistory history) : ISessionIndicator, IDisposable
    {
        private SessionBanners? _banners;
        private TrayIcon? _tray;

        public event Action? DisconnectRequested;

        public void Show(SessionInfo session) => ui.BeginInvoke(() =>
        {
            history.Started(session);
            ShowBanner(session);
        });

        private void ShowBanner(SessionInfo session)
        {
            Close();
            // Servis modu tek oturumludur (HostService: MaxSessions = 1); kesme isteği servise gider.
            var list = new HostSessionsViewModel(_ => DisconnectRequested?.Invoke(), () => DisconnectRequested?.Invoke());
            var vm = list.Add(session);
            _banners = new SessionBanners(list);
            _banners.Show();
            // Bildirim alanı simgesi yalnızca bağlantıyı kesmek için (ana pencere yok).
            _tray = new TrayIcon($"{UiText.Product}: {vm.PeerName} bağlı", () => DisconnectRequested?.Invoke(), () => { });
            _tray.Balloon(session.DomainUser is not null
                ? $"{vm.PeerName} Windows hesabıyla (katılımsız erişim) bu bilgisayara bağlandı. Bağlantıyı istediğiniz an üstteki banttan kesebilirsiniz."
                : session.Unattended
                ? $"{vm.PeerName} katılımsız erişimle bu bilgisayara bağlandı. Bağlantıyı istediğiniz an üstteki banttan kesebilirsiniz."
                : $"{vm.PeerName} bu bilgisayara bağlandı. Bağlantıyı istediğiniz an üstteki banttan kesebilirsiniz.", warning: true);
        }

        public void Hide(string reason) => ui.BeginInvoke(() =>
        {
            history.Ended(null, reason);
            Close();
        });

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
