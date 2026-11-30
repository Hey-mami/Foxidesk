using FoxiDesk.Core.Platform;

namespace FoxiDesk.App.Host;

/// <summary>
/// Core'un <see cref="IConsentPrompt"/> isteğini arayüz iş parçacığına taşır ve <see cref="ConsentForm"/> gösterir.
/// - Engellenen cihaz (SPKI listesi) → pencere açılmadan ret.
/// - Art arda 3 ret → 10 dk boyunca yeni istekler sessizce reddedilir (YOL-HARITASI §4.3).
/// - Aynı anda tek onay penceresi; ikinci istek reddedilir.
/// </summary>
internal sealed class ConsentPromptAdapter(Control ui, AppSettings settings) : IConsentPrompt
{
    private static readonly ConsentResult Rejected = new(false, Permissions.None);
    private const int MaxConsecutiveRejects = 3;
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private int _consecutiveRejects;
    private DateTime _cooldownUntil = DateTime.MinValue;
    private ConsentForm? _open; // yalnızca UI iş parçacığında

    public Task<ConsentResult> AskAsync(ConsentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            if (DateTime.UtcNow < _cooldownUntil)
            {
                AppLog.Info("Onay isteği bekleme süresi nedeniyle otomatik reddedildi.");
                return Task.FromResult(Rejected);
            }
        }

        var tcs = new TaskCompletionSource<ConsentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            ui.BeginInvoke(() => Show(request, tcs, ct));
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            tcs.TrySetResult(Rejected);
        }
        return tcs.Task;
    }

    private void Show(ConsentRequest request, TaskCompletionSource<ConsentResult> tcs, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            tcs.TrySetCanceled(ct);
            return;
        }
        if (_open != null)
        {
            tcs.TrySetResult(Rejected);
            return;
        }
        if (settings.IsBlocked(request.PeerFingerprintHex))
        {
            AppLog.Info("Engellenen cihazdan gelen istek reddedildi.");
            tcs.TrySetResult(Rejected);
            return;
        }

        ConsentForm form;
        try
        {
            form = new ConsentForm(request);
        }
        catch (Exception ex)
        {
            // Pencere oluşturulamadı: istek askıda kalmasın, reddedilmiş sayılsın.
            AppLog.Error("Onay penceresi oluşturulamadı", ex);
            tcs.TrySetResult(Rejected);
            return;
        }

        CancellationTokenRegistration reg = default;
        _open = form;
        form.Decided += (result, block) =>
        {
            reg.Dispose();
            if (form.CancelledExternally)
            {
                // Host vazgeçti (bağlantı koptu / zaman aşımı): kullanıcı reddi değildir, 3 ret sayacını etkilemez.
                tcs.TrySetCanceled(ct.IsCancellationRequested ? ct : CancellationToken.None);
                return;
            }
            if (block)
            {
                settings.Block(request.PeerFingerprintHex);
                settings.Save();
            }
            Record(result.Accepted);
            tcs.TrySetResult(result);
        };
        form.FormClosed += (_, _) => _open = null; // Show() ile açılan form kapanınca kendini dispose eder

        try
        {
            form.Show();
        }
        catch (Exception ex)
        {
            AppLog.Error("Onay penceresi gösterilemedi", ex);
            _open = null;
            form.Dispose();
            tcs.TrySetResult(Rejected);
            return;
        }

        // İptal kaydı pencere tutamacı oluştuktan SONRA yapılır: daha önce iptal edilmişse geri çağrı hemen çalışır ve
        // BeginInvoke ile güvenle kapatır (önceden tutamaç yokken gelen iptal sessizce kayboluyor, istek askıda kalıyordu).
        // Geri çağrı ana pencere (ui) üzerinden marshal edilir; onay penceresi o arada kapanmışsa CancelExternal etkisizdir.
        reg = ct.Register(() => Ui.Post(ui, () =>
        {
            if (!form.IsDisposed) form.CancelExternal();
        }));
    }

    private void Record(bool accepted)
    {
        lock (_gate)
        {
            if (accepted)
            {
                _consecutiveRejects = 0;
                return;
            }
            if (++_consecutiveRejects >= MaxConsecutiveRejects)
            {
                _consecutiveRejects = 0;
                _cooldownUntil = DateTime.UtcNow + Cooldown;
                AppLog.Info("Art arda 3 ret: yeni istekler 10 dakika boyunca reddedilecek.");
            }
        }
    }
}
