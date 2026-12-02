using System.Diagnostics;
using FoxiDesk.Core.Service;
using FoxiDesk.Windows.Service;

namespace FoxiDesk.Service;

/// <summary>
/// S4-4: yakalama ajanı (<c>FoxiDesk.Service.exe --session-capture &lt;kanal&gt;</c>). Servis tarafından kullanıcının
/// konsol oturumunda SYSTEM olarak başlatılır. Neden ayrı bir WPF'siz süreç ve neden bu exe:
/// <list type="bullet">
/// <item>En az yetki: SYSTEM'de çalışan kod yalnızca ekran yakalama (DXGI/GDI, giriş masaüstünü izleyerek: oturum açma
///   ekranı ve UAC dahil) ve girdidir (SendInput). Onay paneli, bant, bildirim alanı ve pano kullanıcı sürecindedir
///   (<c>FoxiDesk.exe --session-ui</c>); Ctrl+Alt+Del servisin kendisinden (oturum 0) gönderilir.</item>
/// <item>Arayüz yok: konsol alt sistemli exe, <c>CREATE_NO_WINDOW</c> ile başlatılır; pencere oluşturmaz, girdi kabul eden
///   pencere/mesaj döngüsü yoktur (shatter/UIPI, WPF/COM ve erişilebilirlik yüzeyi kalkar).</item>
/// <item>Bu derleme WPF'e (PresentationFramework/PresentationCore/WindowsBase/System.Xaml) başvurmaz; yüklenemez de
///   (Windows testi <c>Capture_agent_assemblies_do_not_reference_wpf</c>). Zaten SYSTEM olarak kurulu, DLL arama yolu
///   sertleştirilmiş ikili yeniden kullanılır: yeni bir exe/kurulum yüzeyi eklenmez.</item>
/// </list>
/// </summary>
internal static class CaptureAgent
{
    public static int Run(string pipeName)
    {
        ServiceLog.Start(ServicePaths.CaptureLogFile);
        if (!SecureDirectory.IsLocalSystem())
        {
            ServiceLog.Write("capture agent: refused (not LocalSystem)");
            return 5;
        }
        System.IO.Pipes.NamedPipeClientStream pipe;
        try
        {
            pipe = AgentPipe.ConnectAsync(pipeName, TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            ServiceLog.Write("capture agent: pipe connect failed: " + ex.GetType().Name);
            return 3;
        }

        int session = Process.GetCurrentProcess().SessionId;
        var services = new CaptureAgentServices
        {
            CreateCapturer = () => new DesktopFollowingCapturer(),
            Input = new DesktopFollowingInput(),
            WorkerThreadInit = () => InputDesktop.SyncCurrentThread(),
        };
        ServiceLog.Write($"capture agent started (session {session})");
        var server = new CaptureAgentServer(pipe, services, Environment.ProcessId, session);
        try
        {
            server.RunAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            ServiceLog.Write("capture agent: channel closed with error: " + ex.GetType().Name);
        }
        finally
        {
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        ServiceLog.Write("capture agent stopped");
        return 0;
    }
}
