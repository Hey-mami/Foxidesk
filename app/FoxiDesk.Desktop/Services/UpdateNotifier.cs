using System.Net.Http;
using System.Reflection;
using FoxiDesk.Core.Update;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// S3-3 (WinForms UpdateNotifier ile aynı): açılıştan 10 sn sonra ve 24 saatte bir imzalı manifest'i denetler; yeni sürüm
/// varsa <see cref="UpdateAvailable"/> (UI iş parçacığına aktarılır). İNDİRME/KURULUM YAPMAZ. Log'a yalnızca meta veri.
/// </summary>
public sealed class UpdateNotifier(Action<Action> post) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(10);

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"{UiText.Product.Replace(' ', '-')}-Updater/1");
        return c;
    });

    private CancellationTokenSource? _cts;

    /// <summary>Yeni sürüm (manifest, zorunlu mu) — UI iş parçacığında.</summary>
    public event Action<UpdateManifest, bool>? UpdateAvailable;

    /// <summary>Ayarlara göre denetimi (yeniden) başlatır. Adres boşsa denetim kapalıdır.</summary>
    public void Start(AppSettings settings)
    {
        Stop();
        var url = settings.UpdateBaseUrl.Trim();
        if (url.Length == 0) return;
        if (!AppSettings.IsValidUpdateUrl(url))
        {
            AppLog.Info("Güncelleme denetimi kapalı: adres https değil.");
            return;
        }
        var current = CurrentVersion();
        if (current is null)
        {
            AppLog.Info("Güncelleme denetimi kapalı: uygulama sürümü okunamadı.");
            return;
        }
        UpdateChecker checker;
        try
        {
            checker = new UpdateChecker(Http.Value, new UpdateCheckerOptions
            {
                BaseUri = new Uri(url),
                Channel = settings.UpdateChannel,
                CurrentVersion = current,
            }, new FileUpdateStateStore(AppPaths.UpdateStateFile));
        }
        catch (Exception e) when (e is UpdateException or ArgumentException or FormatException)
        {
            AppLog.Info($"Güncelleme denetimi kapalı: {e.GetType().Name}: {e.Message}");
            return;
        }
        var cts = _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(checker, current, cts.Token));
    }

    private async Task LoopAsync(UpdateChecker checker, SemVer current, CancellationToken ct)
    {
        try
        {
            await Task.Delay(FirstDelay, ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                await CheckOnceAsync(checker, current, ct).ConfigureAwait(false);
                await Task.Delay(Interval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Durduruldu.
        }
    }

    private async Task CheckOnceAsync(UpdateChecker checker, SemVer current, CancellationToken ct)
    {
        try
        {
            var r = await checker.CheckAsync(ct).ConfigureAwait(false);
            AppLog.Info($"Güncelleme denetimi: durum={r.Status}, mevcut={current}, manifest={r.Manifest.Version}, " +
                        $"kanal={r.Manifest.Channel}, zorunlu={r.Mandatory}");
            if (r.Status == UpdateCheckStatus.UpdateAvailable)
                post(() => UpdateAvailable?.Invoke(r.Manifest, r.Mandatory));
        }
        catch (UpdateException e)
        {
            AppLog.Info($"Güncelleme denetimi reddedildi/başarısız: kod={e.Code}, {e.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            AppLog.Info("Güncelleme denetimi zaman aşımına uğradı.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Info($"Güncelleme denetimi başarısız: {e.GetType().Name}");
        }
    }

    /// <summary>AssemblyInformationalVersion (ör. "0.2.0+abc123"); SemVer değilse null.</summary>
    private static SemVer? CurrentVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(UpdateNotifier).Assembly;
        var v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return SemVer.TryParse(v, out var s) ? s : null;
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        cts?.Cancel(); // Dispose edilmez: döngü iptal edilmiş belirteci kullanmayı sürdürebilir.
    }

    public void Dispose() => Stop();
}
