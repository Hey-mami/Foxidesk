using System.Reflection;
using FoxiDesk.Core.Update;

namespace FoxiDesk.App;

/// <summary>
/// S3-3: açılışta ve 24 saatte bir imzalı güncelleme manifest'ini denetler; daha yeni sürüm varsa ana pencerede
/// kapatılabilir bir bilgi şeridi gösterir. İNDİRME/KURULUM YAPMAZ (Faz 8 sonunda Authenticode ile gelecek).
/// Log'a yalnızca meta veri yazılır (durum, sürüm, hata kodu).
/// </summary>
internal sealed class UpdateNotifier : IDisposable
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
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"{Ui.Product.Replace(' ', '-')}-Updater/1");
        return c;
    });

    private readonly Control _owner;
    private readonly Panel _strip;
    private readonly LinkLabel _text;
    private CancellationTokenSource? _cts;
    private UpdateManifest? _shown;

    public UpdateNotifier(Control owner)
    {
        _owner = owner;
        _strip = new Panel { Dock = DockStyle.Top, Height = 30, Visible = false, BackColor = Color.LightYellow, Padding = new Padding(12, 6, 6, 4) };
        _text = new LinkLabel { AutoSize = true, Dock = DockStyle.Left };
        _text.LinkClicked += (_, _) => ShowDetails();
        var close = new Button { Text = "×", Dock = DockStyle.Right, Width = 28, FlatStyle = FlatStyle.Flat };
        close.FlatAppearance.BorderSize = 0;
        close.Click += (_, _) => _strip.Visible = false;
        _strip.Controls.Add(_text);
        _strip.Controls.Add(close);
    }

    /// <summary>Ana pencereye eklenecek bilgi şeridi (başlangıçta gizli).</summary>
    public Control Strip => _strip;

    /// <summary>Ayarlara göre denetimi (yeniden) başlatır. Adres boşsa güncelleme denetimi kapalıdır.</summary>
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
            }, new FileUpdateStateStore(Path.Combine(AppPaths.DataDir, "update-state.json")));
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
                Ui.Post(_owner, () => Show(r.Manifest, r.Mandatory));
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

    private void Show(UpdateManifest m, bool mandatory)
    {
        if (_strip.IsDisposed) return;
        _shown = m;
        var head = mandatory
            ? $"Önemli güncelleme: {Ui.Product} {m.Version} mevcut — "
            : $"Yeni sürüm {m.Version} mevcut — ";
        const string link = "Ayrıntılar";
        _text.Text = head + link;
        _text.LinkArea = new LinkArea(head.Length, link.Length);
        _strip.BackColor = mandatory ? Color.MistyRose : Color.LightYellow;
        _strip.Visible = true;
    }

    private void ShowDetails()
    {
        if (_shown is not { } m) return;
        var notes = m.Notes.Length == 0 ? "(Sürüm notu yok.)" : m.Notes;
        MessageBox.Show(_owner,
            $"{Ui.Product} {m.Version} ({m.Released.LocalDateTime:d})\n\n{notes}\n\n" +
            "Bu sürümde güncelleme otomatik kurulmaz. Yeni sürümü yöneticinizden veya resmi indirme sayfasından alın.",
            $"{Ui.Product} – Güncelleme", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>AssemblyInformationalVersion (ör. "0.1.0+abc123"); SemVer değilse null.</summary>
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
        if (cts == null) return;
        // Dispose edilmez: döngü iptal edilmiş belirteci kullanmayı sürdürebilir (yarış yok, GC toplar).
        cts.Cancel();
    }

    public void Dispose() => Stop();
}
