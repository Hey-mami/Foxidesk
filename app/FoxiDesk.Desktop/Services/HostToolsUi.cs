using System.Windows.Threading;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Views;
using FoxiDesk.Windows.Tools;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// S5-3: oturum araçlarının host tarafındaki arayüzü — yeniden başlatma onay penceresi ve kilitleme. Kullanıcı
/// uygulamasında (host) ve servis modunun arayüz ajanında aynı sınıf kullanılır. Aynı anda tek onay penceresi.
/// </summary>
public sealed class HostToolsUi(Dispatcher ui) : IHostToolsUi
{
    private RestartConfirmWindow? _open;

    /// <summary>Kullanıcı yeniden başlatmayı onayladı/reddetti (bant/geçmiş için).</summary>
    public event Action<bool>? RestartAnswered;

    public Task<RestartConfirmation> ConfirmRestartAsync(string peerName, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<RestartConfirmation>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.BeginInvoke(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetResult(RestartConfirmation.No); // iptal: Hayır
                return;
            }
            if (_open != null)
            {
                tcs.TrySetResult(RestartConfirmation.Busy); // hata avı 2: zaten açık bir istek — "reddedildi" değil
                return;
            }
            try
            {
                var vm = new RestartConfirmViewModel(peerName, DateTime.UtcNow);
                var w = new RestartConfirmWindow(vm) { Icon = AppIcons.Window };
                _open = w;
                var reg = ct.Register(() => ui.BeginInvoke(() =>
                {
                    vm.RejectIfUndecided();
                    if (w.IsVisible) w.Close();
                }));
                vm.Decided += yes =>
                {
                    reg.Dispose();
                    AppLog.Info(yes ? "Uzaktan yeniden başlatma onaylandı." : "Uzaktan yeniden başlatma reddedildi.");
                    RestartAnswered?.Invoke(yes);
                    tcs.TrySetResult(yes ? RestartConfirmation.Yes : RestartConfirmation.No);
                };
                w.Closed += (_, _) =>
                {
                    if (_open == w) _open = null;
                    tcs.TrySetResult(RestartConfirmation.No);
                };
                w.Show();
            }
            catch (Exception ex)
            {
                AppLog.Error("Yeniden başlatma onay penceresi açılamadı", ex);
                _open = null;
                tcs.TrySetResult(RestartConfirmation.Unavailable);
            }
        });
        return tcs.Task;
    }

    public void LockWorkstation()
    {
        try
        {
            WindowsSessionTools.LockCurrentSession();
            AppLog.Info("Bilgisayar uzaktan kilitlendi.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Bilgisayar kilitlenemedi", ex);
        }
    }
}
