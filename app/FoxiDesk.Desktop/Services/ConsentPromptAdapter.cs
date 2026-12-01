using System.Windows.Threading;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// Core'un <see cref="IConsentPrompt"/> isteğini arayüz iş parçacığına taşır ve onay panelini gösterir
/// (WinForms ConsentPromptAdapter ile aynı kurallar):
/// - Engellenen cihaz (SPKI listesi) → pencere açılmadan ret.
/// - Art arda 3 ret → 10 dk boyunca yeni istekler otomatik reddedilir (YOL-HARITASI §4.3); kalan süre ana pencerede gösterilir.
/// - Aynı anda tek onay penceresi; ikinci istek reddedilir.
/// - Dışarıdan iptal (bağlantı koptu) ret sayılmaz.
/// </summary>
public sealed class ConsentPromptAdapter(Dispatcher ui, AppSettings settings) : IConsentPrompt
{
    private static readonly ConsentResult Rejected = new(false, Permissions.None);
    private const int MaxConsecutiveRejects = 3;
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private int _consecutiveRejects;
    private DateTime _cooldownUntil = DateTime.MinValue;
    private ConsentWindow? _open; // yalnızca UI iş parçacığında

    /// <summary>Onay paneli açıldı/kapandı (UI iş parçacığında).</summary>
    public event Action<bool>? PendingChanged;

    /// <summary>İstek dışarıdan geri çekildi (UI iş parçacığında): "Bağlantı isteği geri çekildi."</summary>
    public event Action? Withdrawn;

    /// <summary>Bekleme süresi başladı (UI iş parçacığında).</summary>
    public event Action? CooldownStarted;

    /// <summary>Bekleme süresi bitişi (UTC); geçmişte ise bekleme yok.</summary>
    public DateTime CooldownUntilUtc
    {
        get
        {
            lock (_gate) return _cooldownUntil;
        }
    }

    public bool IsPending => _open != null;

    /// <summary>Açık onay panelini öne getirir.</summary>
    public void BringToFront()
    {
        if (_open == null) return;
        if (_open.WindowState == System.Windows.WindowState.Minimized) _open.WindowState = System.Windows.WindowState.Normal;
        _open.Activate();
    }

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
        catch (Exception e) when (e is InvalidOperationException or TaskCanceledException)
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

        ConsentWindow window;
        try
        {
            window = new ConsentWindow(new ConsentViewModel(request, DateTime.UtcNow));
        }
        catch (Exception ex)
        {
            AppLog.Error("Onay penceresi oluşturulamadı", ex);
            tcs.TrySetResult(Rejected);
            return;
        }

        CancellationTokenRegistration reg = default;
        _open = window;
        window.ViewModel.Decided += (result, block) =>
        {
            reg.Dispose();
            if (window.CancelledExternally)
            {
                tcs.TrySetCanceled(ct.IsCancellationRequested ? ct : CancellationToken.None);
                Withdrawn?.Invoke();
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
        window.Closed += (_, _) =>
        {
            _open = null;
            PendingChanged?.Invoke(false);
        };

        try
        {
            window.Show();
        }
        catch (Exception ex)
        {
            AppLog.Error("Onay penceresi gösterilemedi", ex);
            _open = null;
            window.ViewModel.RejectIfUndecided();
            tcs.TrySetResult(Rejected);
            return;
        }
        PendingChanged?.Invoke(true);

        // İptal kaydı pencere oluştuktan SONRA (önceden iptal edildiyse geri çağrı hemen çalışır ve güvenle kapatır).
        reg = ct.Register(() => ui.BeginInvoke(() =>
        {
            window.CancelExternal(); // karar verildiyse etkisiz
        }));
    }

    private void Record(bool accepted)
    {
        var started = false;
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
                started = true;
                AppLog.Info("Art arda 3 ret: yeni istekler 10 dakika boyunca reddedilecek.");
            }
        }
        if (started) CooldownStarted?.Invoke();
    }
}
