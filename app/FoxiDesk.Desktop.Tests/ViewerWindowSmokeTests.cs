using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer;

namespace FoxiDesk.Desktop.Tests;

/// <summary>
/// Viewer penceresinin XAML'ının yüklenip çizildiğini (örnek kip, tüm durumlar) ve bağlantı hatası akışını sınar.
/// Yalnızca Windows'ta (WPF), STA iş parçacığında.
/// </summary>
public class ViewerWindowSmokeTests
{
    private static void RunSta(Action body)
    {
        ExceptionDispatchInfo? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA iş parçacığı zaman aşımı");
        error?.Throw();
    }

    private static void Pump(Func<bool> until, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!until() && sw.Elapsed < timeout)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    [WindowsTheory]
    [InlineData("connecting")]
    [InlineData("consent")]
    [InlineData("connected")]
    [InlineData("viewonly")]
    [InlineData("filedrop")]
    [InlineData("filexfer")]
    [InlineData("error")]
    [InlineData("fullscreen")]
    public void Sample_LoadsAndRenders(string state) => RunSta(() =>
    {
        var w = ViewerWindow.CreateSample(state);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -20000;
        w.Top = -20000;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Show();
        Pump(() => false, TimeSpan.FromMilliseconds(200));
        Assert.True(w.ActualWidth > 0);
        var rtb = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(w);
        w.Close();
    });

    [WindowsFact]
    public void RelayError_ShowsErrorCardWithCode() => RunSta(() =>
    {
        var request = new ViewerRequest(
            "482913075",
            _ => Task.FromException<ViewerSession>(new RelayException("offline", "offline")),
            (_, _) => { },
            () => throw new InvalidOperationException());
        var w = new ViewerWindow(request) { Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Show();
        Pump(() => w.ViewModel.State == ViewerState.Ended, TimeSpan.FromSeconds(10));
        Assert.Equal(ViewerState.Ended, w.ViewModel.State);
        Assert.Equal("Cihaz çevrimiçi değil", w.ViewModel.CardTitle);
        Assert.Equal("Cihaz çevrimiçi değil.", w.ViewModel.CardBody);
        Assert.Equal("Hata kodu: offline", w.ViewModel.CardCode);
        Assert.True(w.ViewModel.ShowReconnectPrimary);
        w.Close();
    });

    [WindowsFact]
    public void LanError_UsesLanText() => RunSta(() =>
    {
        var request = new ViewerRequest(
            "192.168.1.23",
            _ => Task.FromException<ViewerSession>(new RelayException("unreachable", "unreachable")),
            (_, _) => { },
            () => throw new InvalidOperationException());
        var w = new ViewerWindow(request) { Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Show();
        Pump(() => w.ViewModel.State == ViewerState.Ended, TimeSpan.FromSeconds(10));
        Assert.True(w.ViewModel.IsLan);
        Assert.Equal("Cihaza ulaşılamadı", w.ViewModel.CardTitle);
        Assert.DoesNotContain("Relay", w.ViewModel.CardBody, StringComparison.Ordinal);
        w.Close();
    });
}
