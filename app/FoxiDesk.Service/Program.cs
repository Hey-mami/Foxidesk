using FoxiDesk.Service;
using FoxiDesk.Windows.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;

// S4-2: FoxiDesk servisi. DLL'ler yalnızca uygulama dizininden, System32'den ve .NET çerçeve dizinlerinden yüklenir.
DllHardening.Apply(DllHardening.RuntimeDirs(typeof(System.Drawing.Bitmap)));

// S4-4: yakalama ajanı (SYSTEM, arayüzsüz; servis tarafından kullanıcının oturumunda başlatılır).
if (args is ["--session-capture", var pipeName])
    return CaptureAgent.Run(pipeName);

ServiceLog.Start(ServicePaths.LogFile);

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = ServicePaths.ServiceName);
builder.Services.AddSingleton<SessionChanges>();
if (WindowsServiceHelpers.IsWindowsService())
{
    // Oturum açma/kapatma/kullanıcı değiştirme bildirimleri (SERVICE_CONTROL_SESSIONCHANGE) için.
    builder.Services.AddSingleton<IHostLifetime, SessionAwareLifetime>();
}
builder.Services.AddHostedService<HostService>();
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(15));

using var host = builder.Build();
host.Run();
return 0;
