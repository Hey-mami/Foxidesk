using System.Diagnostics;
using System.Net;
using System.Windows;
using System.Windows.Threading;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Policy;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Update;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Viewer;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views;
using FoxiDesk.Desktop.Views.Logic;
using FoxiDesk.Windows;
using FoxiDesk.Windows.Clipboard;
using FoxiDesk.Windows.Audit;
using FoxiDesk.Windows.Identity;
using FoxiDesk.Windows.Policy;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// Bileşim kökü ve ana pencere denetleyicisi — WinForms MainForm(+Lan) davranışının WPF karşılığı:
/// açılışta <see cref="HostAgent"/> (yerel ağ veya relay) + <see cref="LanDiscovery"/>, durum metinleri, oturum bantları ve
/// bildirim alanı, viewer açma (<see cref="ViewerRequest"/>), ayarlar, güncelleme bildirimi, kapatma.
/// </summary>
public sealed partial class AppHost : IMainActions, IDisposable
{
    private sealed record HostRuntime(HostAgent Agent, WindowsHostPlatform Platform, CancellationTokenSource Cts, Task Run, LanDiscovery? Discovery);

    private readonly Application _app;
    private readonly AppSettings _settings;
    private readonly CngDeviceIdentity _identity;
    private readonly Dispatcher _ui;
    private readonly MainViewModel _vm = new();
    private readonly ConsentPromptAdapter _consent;
    private readonly HostToolsUi _toolsUi;
    private readonly UpdateNotifier _updates;
    private readonly DispatcherTimer _timer;
    private MainWindow? _window;
    private HostRuntime? _host;
    private SessionBanners? _banners;
    /// <summary>S5-4: bu bilgisayara bağlı tüm izleyiciler (bant, tepsi, ana pencere).</summary>
    private readonly HostSessionsViewModel _sessions;
    /// <summary>S5-1: oturum başına sohbet + çizim (oturum kimliğine göre).</summary>
    private readonly Dictionary<string, HostCollab> _collabs = [];
    /// <summary>S6-0: sohbet/çizim olayları oturum kimliğine göre; oturumun HostCollab'ı oluşana kadar tamponlanır.</summary>
    private readonly CollabInbox _collabInbox = new();
    private TrayIcon? _tray;
    private IKnownHosts? _knownHosts;
    private string? _discoveryError;
    private UpdateManifest? _update;
    private bool _shuttingDown;
    private bool _closeAfterShutdown;
    private int _copyToken;
    private int _noticeToken;
    /// <summary>Yerel ağ modunda kullanılabilir IPv4 var mı (yoksa "Ağ bağlantısı yok", §5.2).</summary>
    private bool _hasNetwork = true;
    /// <summary>Bağlı ağların Windows profili (S3-12); null = okunamadı/henüz okunmadı (ipucu gizli).</summary>
    private IReadOnlyList<NetworkCategory>? _networkCategories;
    private int _profileToken;
    /// <summary>S4-2: servis bu bilgisayarda bağlantı kabul ediyor (kullanıcı uygulaması host çalıştırmaz).</summary>
    private FoxiDesk.Core.Service.ServiceStatus? _service;
    /// <summary>Servis modunda yalnızca ağdaki cihazları bulmak için keşif (duyuru yapmaz; duyuruyu servis yapar).</summary>
    private LanDiscovery? _serviceDiscovery;
    /// <summary>S6-2: son okunan Grup İlkesi (5 sn'de bir yenilenir; asıl yaptırım HostAgent'ta her bağlantıda yeniden okunur).</summary>
    private HostPolicy _policy = HostPolicyReader.Current();
    private int _policyTick;
    private int _serviceTick;

    public AppHost(Application app, AppSettings settings, CngDeviceIdentity identity)
    {
        _app = app;
        _settings = settings;
        _identity = identity;
        _ui = app.Dispatcher;
        _consent = new ConsentPromptAdapter(_ui, settings);
        _sessions = new HostSessionsViewModel(DisconnectSession, Disconnect);
        // S5-4: başka biri zaten bağlıyken gelen istekte onay paneli bunu açıkça söyler (onay devralınmaz).
        _consent.ConnectedSummary = () => _sessions.Count == 0 ? null : _sessions.Summary;
        _toolsUi = new HostToolsUi(_ui);
        _consent.PendingChanged += _ => UpdateHostState();
        _consent.CooldownStarted += UpdateHostState;
        _consent.Withdrawn += () => ShowNotice("Bağlantı isteği geri çekildi.");
        _updates = new UpdateNotifier(a => _ui.BeginInvoke(a));
        _updates.UpdateAvailable += OnUpdateAvailable;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => OnSecond();
        _vm.Actions = this;
        InitTools(); // S5-3
        _vm.LeavingDirtySettings = OnLeavingDirtySettings;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Page) && _vm.Page == MainPage.Settings && _vm.Settings is not { IsDirty: true })
                _vm.Settings = NewSettingsVm();
        };
        app.SessionEnding += (_, _) => OnWindowsShutdown();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    private void OnNetworkAvailabilityChanged(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e) => OnNetworkChanged(sender, e);

    /// <summary>Ağ adresi değişti (Wi-Fi bağlandı/koptu): mod rozeti ve "ağ yok" durumu yenilenir (iş parçacığı havuzundan gelir).</summary>
    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        try
        {
            _ui.BeginInvoke(() =>
            {
                if (_shuttingDown || _window == null) return;
                ApplyModeUi(recheckProfile: true);
                UpdateHostState();
            });
        }
        catch (InvalidOperationException)
        {
            // Dispatcher kapanıyor.
        }
    }

    public MainViewModel ViewModel => _vm;

    /// <summary>İlk kurulum (gerekirse) + ana pencere + host. false: kullanıcı sihirbazı kapattı (uygulama çıkar).</summary>
    public bool Start(bool commandLineMode)
    {
        if (_settings.NeedsFirstRun && !commandLineMode)
        {
            var fr = new FirstRunViewModel { MyId = LanId.For(_identity) };
            var wiz = new FirstRunWindow(fr) { Icon = AppIcons.Window };
            fr.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FirstRunViewModel.Mode))
                    fr.MyId = fr.Mode == ConnectionMode.Lan ? LanId.For(_identity) : null;
            };
            wiz.ShowDialog();
            if (!wiz.Completed) return false;
            fr.ApplyTo(_settings);
            _settings.Save();
        }

        _window = new MainWindow(_vm) { Icon = AppIcons.Window, CanClose = CanClose };
        // Kullanıcı Windows ayarlarında profili değiştirip geri dönünce ipucu güncellensin (adres değişmez, olay gelmez).
        _window.Activated += (_, _) =>
        {
            if (!_shuttingDown) RefreshNetworkProfile(recheck: false);
        };
        RefreshRecent();
        ApplyModeUi();
        _window.Show();
        _timer.Start();
        _updates.Start(_settings);
        if (!_settings.IsLanMode && !_settings.IsRelayConfigured)
        {
            _vm.HostState = HostState.NeedsSetup;
            return true;
        }
        StartHost();
        return true;
    }

    // ───────────────────────────── Host ─────────────────────────────

    private void StartHost()
    {
        if (_host != null || _shuttingDown) return;
        if (ServiceStatusReader.ReadFresh() is { } svc)
        {
            EnterServiceMode(svc);
            return;
        }
        var lan = _settings.IsLanMode;
        if (!lan && !_settings.IsRelayConfigured)
        {
            _vm.HostState = HostState.NeedsSetup;
            return;
        }

        WindowsHostPlatform? platform = null;
        LanDiscovery? discovery = null;
        try
        {
            platform = new WindowsHostPlatform(_consent, _settings.DisplayName);
            // Gelen dosya (S3-2): ad alıcıda temizlenmiş son dosya adıdır; içerik loglanmaz, dosya asla otomatik açılmaz.
            platform.Downloads.FileSaved += (name, _) => _ui.BeginInvoke(() => OnFileSaved(name));
            // S6-4: Olay Günlüğü kaynağı (MSI kaydeder) varsa denetim oraya da yazılır; yoksa yalnızca dosya.
            IAuditLog audit = EventLogAuditLog.SourceExists()
                ? new CompositeAuditLog(new JsonLinesAuditLog(AppPaths.AuditFile()), new EventLogAuditLog(DomainPolicy.WriteEventLog)) // hata avı 2: hafif okuma (UI iş parçacığında donma yok)
                : new JsonLinesAuditLog(AppPaths.AuditFile());
            var agent = lan
                ? new HostAgent(new LanHostOptions(), _identity, platform, audit) { ChatEnabled = true, AnnotationSupported = true } // S5-1
                : new HostAgent(_settings.ToEndpoint(), _identity, platform, audit) { ChatEnabled = true, AnnotationSupported = true };
            agent.MaxSessions = _policy.EffectiveMaxViewers(_settings.MaxViewers); // S5-4: her bağlantı yine ayrı onaylanır; S6-2: ilke önce gelir
            agent.Policy = HostPolicyReader.Current; // S6-2: her gelen bağlantıda yeniden okunur (yaptırım Core'da)
            agent.IdAssigned += id => _ui.BeginInvoke(() =>
            {
                if (_host?.Agent == agent) _vm.MyId = id;
            });
            agent.StatusChanged += _ => _ui.BeginInvoke(() =>
            {
                if (_host?.Agent == agent) UpdateHostState();
            });
            agent.ConnectionError += e =>
            {
                AppLog.Info($"{(lan ? "Yerel ağ dinleyici" : "Relay bağlantı")} hatası: kod={e.Code}, {e.Message}");
                _ui.BeginInvoke(() =>
                {
                    if (_host?.Agent == agent) UpdateHostState();
                });
            };
            // S5-3: oturum araçları. Kullanıcı uygulamasında katılımsız erişim yok: yeniden başlatma her seferinde sorulur.
            agent.Tools = new FoxiDesk.Windows.Tools.WindowsSessionTools(() => _toolsUi, () => false, serviceMode: false);
            agent.SessionStarted += info => _ui.BeginInvoke(() => OnSessionStarted(agent, info));
            agent.SessionEnded += (info, reason) =>
            {
                _collabInbox.Remove(info.SessionId); // S6-0: bekleyen sohbet/çizim atılır
                _ui.BeginInvoke(() => OnSessionEnded(info, reason));
            };
            // S6-0: tek abonelik; onaydan hemen sonra gelen sohbet/çizim HostCollab oluşana kadar bekler (kaybolmaz).
            agent.ChatReceived += (info, m) => _collabInbox.PostChat(info.SessionId, m);
            agent.AnnotationReceived += (info, e) => _collabInbox.PostAnnotation(info.SessionId, e);
            // S5-2: bant aktarım göstergesi ve "Dosya alabilir" izninin güncel durumu (yalnızca ad/boyut; yol yok).
            // S5-4: oturum kimliğine göre ilgili satıra.
            agent.SessionFileActivity += (id, a) => _ui.BeginInvoke(() =>
            {
                if (_host?.Agent == agent) _sessions.Find(id)?.OnFileActivity(a);
            });
            agent.SessionPermissionsChangedFor += (id, p) => _ui.BeginInvoke(() =>
            {
                if (_host?.Agent == agent) _sessions.Find(id)?.ApplyFileRead(p.FileRead);
            });

            var cts = new CancellationTokenSource();
            var run = Task.Run(() => agent.RunAsync(cts.Token));
            _ = run.ContinueWith(t =>
            {
                if (!t.IsFaulted) return;
                AppLog.Error("Host döngüsü hata ile bitti", t.Exception?.GetBaseException());
                _ui.BeginInvoke(() =>
                {
                    if (_host?.Agent != agent) return;
                    _vm.HostError = new ErrorText("Bağlantı kabul edilemiyor", "Bağlantı kabul etme başlatılamadı. Ayrıntı app.log dosyasında.");
                    _vm.HostErrorCode = "error";
                    _vm.HostState = HostState.Error;
                });
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            if (lan)
            {
                discovery = new LanDiscovery(LanId.For(_identity));
                discovery.SetAnnounceName(AnnouncedName()); // S6-4: yalnızca ilke açtıysa
                var d = discovery;
                d.DevicesChanged += _ => _ui.BeginInvoke(() =>
                {
                    if (_host?.Discovery == d) RefreshDevices();
                });
                d.Error += code =>
                {
                    AppLog.Info($"Yerel ağ keşif hatası: kod={code}");
                    _ui.BeginInvoke(() =>
                    {
                        if (_host?.Discovery != d) return;
                        _discoveryError = code;
                        RefreshDevices();
                    });
                };
            }

            _host = new HostRuntime(agent, platform, cts, run, discovery);
            platform = null;
            _discoveryError = null;
            discovery?.Start();
            discovery = null;
            _vm.MyId = agent.Id;
            UpdateHostState();
            RefreshDevices();
        }
        catch (Exception ex)
        {
            AppLog.Error("Host başlatılamadı", ex);
            _vm.HostError = new ErrorText("Bağlantı kabul edilemiyor", "Bağlantı kabul etme başlatılamadı. Ayrıntı app.log dosyasında.");
            _vm.HostErrorCode = "error";
            _vm.HostState = HostState.Error;
        }
        finally
        {
            platform?.Dispose();
            if (discovery != null) _ = discovery.DisposeAsync().AsTask();
        }
    }

    // ───────────────────────────── Servis modu (S4-2) ─────────────────────────────

    /// <summary>
    /// Servis kurulu ve çalışıyor: bağlantıları servis kabul eder (onay paneli ve bant servis ajanı tarafından gösterilir).
    /// Bu uygulama yalnızca servisin ID'sini gösterir ve viewer olarak çalışır.
    /// </summary>
    private void EnterServiceMode(FoxiDesk.Core.Service.ServiceStatus svc)
    {
        _service = svc;
        _vm.MyId = svc.Id;
        _vm.HostError = null;
        _vm.HostState = !_policy.IncomingAllowed && svc.State != "in_session" ? HostState.Managed : svc.State switch
        {
            "online" or "in_session" when svc.Id != null => HostState.Ready,
            "reconnecting" => HostState.Reconnecting,
            "needs_setup" => HostState.NeedsSetup,
            _ => HostState.Starting,
        };
        if (_settings.IsLanMode && _serviceDiscovery == null)
        {
            try
            {
                _serviceDiscovery = new LanDiscovery(UiText.ParseId(svc.Id ?? "") ?? LanId.For(_identity));
                _serviceDiscovery.DevicesChanged += _ => _ui.BeginInvoke(RefreshDevices);
                _serviceDiscovery.Start();
            }
            catch (Exception ex)
            {
                AppLog.Error("Yerel ağ keşfi başlatılamadı (servis modu)", ex);
            }
        }
        RefreshDevices();
    }

    /// <summary>Servis durumu her 5 sn'de yeniden okunur; servis durduysa uygulama kendi host'unu başlatır.</summary>
    private void PollService()
    {
        if (_service == null || ++_serviceTick % 5 != 0) return;
        if (ServiceStatusReader.ReadFresh() is { } svc)
        {
            EnterServiceMode(svc);
            return;
        }
        AppLog.Info("Servis artık çalışmıyor; uygulama bağlantıları kendisi kabul edecek.");
        _service = null;
        var d = _serviceDiscovery;
        _serviceDiscovery = null;
        if (d != null) _ = d.DisposeAsync().AsTask();
        StartHost();
    }

    private async Task StopHostAsync()
    {
        if (_serviceDiscovery is { } sd)
        {
            _serviceDiscovery = null;
            try { await sd.DisposeAsync(); }
            catch (Exception ex) { AppLog.Error("Yerel ağ keşfi kapatılamadı", ex); }
        }
        _service = null;
        var h = _host;
        _host = null;
        if (h == null)
        {
            CloseSessionUi();
            return;
        }
        // S6-0: önce oturumlar kesilir, bant/oturum arayüzü EN SON kapanır — akış sürerken bantsız an olmasın.
        try { h.Agent.DisconnectActiveSession(); }
        catch (Exception ex) { AppLog.Error("Oturumlar kesilemedi", ex); }
        await h.Cts.CancelAsync();
        if (h.Discovery != null)
        {
            try
            {
                await h.Discovery.DisposeAsync();
            }
            catch (Exception ex)
            {
                AppLog.Error("Yerel ağ keşfi kapatılamadı", ex);
            }
            RefreshDevices();
        }
        try
        {
            await h.Run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // İptal/zaman aşımı beklenir; hata ContinueWith'te loglandı.
        }
        try
        {
            await h.Agent.DisposeAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("HostAgent kapatılamadı", ex);
        }
        CloseSessionUi(); // oturumlar bitti (veya ajan kapandı): şimdi bant kapanabilir
        h.Platform.Dispose();
        h.Cts.Dispose();
        _vm.MyId = null;
    }

    /// <summary>Windows kapanışı: kapanışı ENGELLEMEDEN, en fazla 2 sn eşzamanlı durdurma (WinForms ile aynı).</summary>
    private void OnWindowsShutdown()
    {
        _shuttingDown = true;
        _closeAfterShutdown = true;
        var h = _host;
        _host = null;
        try
        {
            h?.Agent.DisconnectActiveSession(); // S6-0: önce oturumlar, sonra bant
            h?.Cts.Cancel();
        }
        catch (Exception ex)
        {
            AppLog.Error("Kapatma sırasında hata", ex);
        }
        try
        {
            CloseSessionUi();
        }
        catch (Exception ex)
        {
            AppLog.Error("Kapatma sırasında hata", ex);
        }
        if (h == null) return;
        try
        {
            h.Cts.Cancel();
            var stop = Task.Run(async () =>
            {
                if (h.Discovery != null) await h.Discovery.DisposeAsync().ConfigureAwait(false);
                try { await h.Run.ConfigureAwait(false); }
                catch (Exception) { /* iptal beklenir */ }
                await h.Agent.DisposeAsync().ConfigureAwait(false);
                h.Platform.Dispose();
            });
            if (!stop.Wait(TimeSpan.FromSeconds(2)))
                AppLog.Info("Windows kapanışı: host zamanında durmadı, beklenmeden çıkılıyor.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Kapatma sırasında hata", ex);
        }
    }

    /// <summary>Host durumu + onay/bekleme/oturum → "Bu bilgisayar" kartı.</summary>
    private void UpdateHostState()
    {
        if (_service != null) return; // servis modu: durum servis dosyasından (PollService)
        var agent = _host?.Agent;
        var cooldownLeft = _consent.CooldownUntilUtc - DateTime.UtcNow;
        _vm.CooldownMinutes = (int)Math.Ceiling(Math.Max(0, cooldownLeft.TotalMinutes));
        if (agent == null)
        {
            if (_vm.HostState is not (HostState.Error or HostState.NeedsSetup)) _vm.HostState = HostState.Starting;
            return;
        }
        var lan = agent.IsLanMode;
        var s = agent.Status;
        if (!_policy.IncomingAllowed && s != HostAgentStatus.InSession && !_vm.InSession)
        {
            // S6-2: kurum gelen bağlantıları kapatmış. Ajan gelen isteği zaten reddeder; ID duyurulmaz, durum açıkça söylenir.
            if (lan) _host?.Discovery?.SetAnnounce(null);
            _vm.HostError = null;
            _vm.HostState = HostState.Managed;
            return;
        }
        if (s is HostAgentStatus.Connecting or HostAgentStatus.Reconnecting && agent.LastError is { } error)
        {
            // Bağlanamıyorsa "bağlanıyor…" yerine nedeni göster; ajan arka planda denemeyi sürdürür.
            _vm.HostError = UiText.Error(error.Code, hostSide: true, lan: lan);
            _vm.HostErrorCode = error.Code;
            _vm.HostState = HostState.Error;
            if (lan) _host?.Discovery?.SetAnnounce(null);
            return;
        }
        if (lan) _host?.Discovery?.SetAnnounce(s is HostAgentStatus.Online or HostAgentStatus.InSession ? agent.LanPort : null);
        if (lan && !_hasNetwork && s != HostAgentStatus.InSession && !_vm.InSession)
        {
            // Dinleyici açık kalır; ağ gelince (NetworkAddressChanged) durum kendiliğinden "Bağlantı bekleniyor"a döner.
            _vm.HostState = HostState.NoNetwork;
            return;
        }
        _vm.HostState = s switch
        {
            HostAgentStatus.InSession => HostState.InSession,
            HostAgentStatus.Online when _consent.IsPending => HostState.ConsentPending,
            HostAgentStatus.Online when cooldownLeft > TimeSpan.Zero => HostState.Cooldown,
            HostAgentStatus.Online => HostState.Ready,
            HostAgentStatus.Reconnecting => HostState.Reconnecting,
            _ => HostState.Starting,
        };
        if (_vm.InSession && _vm.HostState != HostState.InSession) _vm.HostState = HostState.InSession;
    }

    private void ApplyModeUi(bool recheckProfile = false)
    {
        var lan = _settings.IsLanMode;
        _vm.IsLanMode = lan;
        if (lan)
        {
            var ip = UiText.LocalIPv4();
            _hasNetwork = ip != null;
            _vm.ModeBadgeText = ip == null ? "Yerel ağ · ağ yok" : $"Yerel ağ · {ip}";
            _vm.ModeBadgeTip = "Sunucusuz: yalnızca bu ağdaki bilgisayarlar";
        }
        else
        {
            _hasNetwork = true; // sunucu modunda ağ hatası bağlantı hatası olarak gösterilir
            _vm.ModeBadgeText = "Sunucu";
            _vm.ModeBadgeTip = _settings.IsRelayConfigured ? $"Sunucu: {_settings.RelayHost}:{_settings.RelayPort}" : "Sunucu ayarlanmamış";
        }
        _vm.ShowFirewallHint = lan && !_settings.LanFirewallHintDismissed;
        ApplyPublicNetworkHint();
        RefreshNetworkProfile(recheckProfile);
        _vm.TargetError = null;
        RefreshDevices();
    }

    private void OnSecond()
    {
        _sessions.Tick(DateTimeOffset.Now);
        PollService();
        PollPolicy();
        if (_settings.IsLanMode) RefreshDevices(); // "x sn önce"
        if (_vm.HostState == HostState.Cooldown || _consent.CooldownUntilUtc > DateTime.UtcNow) UpdateHostState();
    }

    /// <summary>S6-2: Grup İlkesi değiştiyse (gpupdate) durum, sınır ve açık Ayarlar sayfası güncellenir.</summary>
    private void PollPolicy()
    {
        if (++_policyTick % 5 != 0) return;
        // Hata avı 2 (W-6): ad yayını ilkesi (AllowLanNameBroadcast) kapatılınca/açılınca duyuru yeniden başlatmasız güncellenir.
        _host?.Discovery?.SetAnnounceName(AnnouncedName());
        var p = HostPolicyReader.Current();
        if (p == _policy) return;
        AppLog.Info("Kurum ilkesi değişti.");
        _policy = p;
        if (_host != null) _host.Agent.MaxSessions = _policy.EffectiveMaxViewers(_settings.MaxViewers);
        if (_service is { } svc) EnterServiceMode(svc);
        else UpdateHostState();
        if (_vm.Page == MainPage.Settings && _vm.Settings is not { IsDirty: true }) _vm.Settings = NewSettingsVm();
    }

    // ───────────────────────────── Oturum (host) ─────────────────────────────

    /// <summary>
    /// S5-4: her yeni izleyici bant listesine eklenir (bant zaten açıksa aynı bant büyür — bantsız an olmaz) ve
    /// bildirim balonu bu kişiyi ayrıca duyurur.
    /// </summary>
    private void OnSessionStarted(HostAgent agent, SessionInfo info)
    {
        if (_host?.Agent != agent)
        {
            // S6-0: host durdurulurken/başka ajan: bu oturum bantsız akmasın — hemen kesilir.
            try { agent.DisconnectSession(info.SessionId); }
            catch (Exception ex) { AppLog.Error("Geç oturum kesilemedi", ex); }
            _collabInbox.Remove(info.SessionId);
            return;
        }
        _hostHistory.Started(info); // S5-3 (oturum başına kayıt)
        var session = _sessions.Add(info);
        WireSessionFiles(session); // S5-2
        if (_banners == null)
        {
            _banners = new SessionBanners(_sessions); // her monitörde bir bant (W-4)
            _banners.Show();
        }
        if (!_collabs.ContainsKey(info.SessionId))
        {
            var collab = new HostCollab(agent, session, () => _banners?.BringToFront()); // S5-1: oturum başına
            _collabs[info.SessionId] = collab;
            _collabInbox.Attach(info.SessionId, collab); // S6-0: tamponda bekleyenler şimdi teslim edilir
        }
        var peer = session.PeerName;
        var who = session.HasPeerId ? $"{peer} ({session.PeerId})" : peer;
        _tray ??= new TrayIcon($"{UiText.Product}: {_sessions.Summary}", Disconnect, ShowMain);
        _tray.SetText($"{UiText.Product}: {_sessions.Summary}", _sessions.Multiple);
        _tray.Balloon(_sessions.Multiple
            ? $"{who} de bu bilgisayara bağlandı. Şu anda {_sessions.Count} kişi bağlı; her birini üstteki banttan kesebilirsiniz."
            : $"{who} bu bilgisayara bağlandı. Bağlantıyı istediğiniz an üstteki banttan kesebilirsiniz.", warning: true);
        SyncSessionsVm();
        UpdateHostState();
    }

    /// <summary>S5-2: oturum satırındaki "Dosyalarıma erişebilir" anahtarı ve "Durdur" düğmesi (oturum başına).</summary>
    private void WireSessionFiles(SessionViewModel session)
    {
        var agent = _host?.Agent;
        var id = session.SessionId;
        session.FileReadSupported = agent?.SupportsFileRead == true;
        session.FileReadRequested += on =>
        {
            if (agent != null && agent.SetFileReadAllowed(id, on))
            {
                session.ApplyFileRead(on);
                AppLog.Info($"Dosya alabilir izni {(on ? "açıldı" : "kapatıldı")}.");
            }
        };
        session.CancelTransferRequested += () => agent?.CancelFileTransfers(id);
    }

    private void OnSessionEnded(SessionInfo info, string reason)
    {
        _sessions.Remove(info.SessionId);
        _collabInbox.Remove(info.SessionId);
        if (_collabs.Remove(info.SessionId, out var collab)) collab.Dispose(); // S5-1: o kişinin sohbet/çizimi kapanır
        AppLog.Info($"Host oturumu bitti ({reason}); bağlı kalan: {_sessions.Count}.");
        _hostHistory.Ended(info.SessionId, reason); // S5-3
        if (_sessions.Count == 0) CloseSessionUi();
        else
        {
            _tray?.SetText($"{UiText.Product}: {_sessions.Summary}", _sessions.Multiple);
            SyncSessionsVm();
        }
        UpdateHostState();
    }

    private void SyncSessionsVm()
    {
        _vm.Session = _sessions.First;
        _vm.MoreSessionsText = _sessions.MoreText;
    }

    private void CloseSessionUi()
    {
        foreach (var c in _collabs.Values) c.Dispose(); // S5-1: sohbet pencereleri + çizim kaplamaları kapanır, geçmiş silinir
        _collabs.Clear();
        _collabInbox.Clear();
        _hostHistory.Ended(null, "closed"); // S5-3: açık kalan kayıt varsa kapanır
        _banners?.CloseAll();
        _banners = null;
        _tray?.Dispose();
        _tray = null;
        _sessions.Clear();
        _sessions.IncomingFile = null;
        SyncSessionsVm();
    }

    private void OnFileSaved(string name)
    {
        var text = $"Dosya alındı: {name} (İndirilenler\\{UiText.Product})";
        _tray?.Balloon(text, warning: false);
        ShowNotice(text);
        if (_sessions.Count > 0)
        {
            var s = _sessions;
            s.IncomingFile = $"Dosya alındı: {name}";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (s.IncomingFile == $"Dosya alındı: {name}") s.IncomingFile = null;
            };
            t.Start();
        }
    }

    /// <summary>Tüm bağlantıları keser (tepsi menüsü, ana pencere, banttaki "Hepsini kes").</summary>
    public void Disconnect()
    {
        try
        {
            _host?.Agent.DisconnectActiveSession();
        }
        catch (Exception ex)
        {
            AppLog.Error("Oturum kesilemedi", ex);
        }
    }

    /// <summary>S5-4: yalnızca bir izleyiciyi keser (banttaki satırın "Bağlantıyı kes" düğmesi); diğerleri sürer.</summary>
    private void DisconnectSession(string sessionId)
    {
        try
        {
            _host?.Agent.DisconnectSession(sessionId);
        }
        catch (Exception ex)
        {
            AppLog.Error("Oturum kesilemedi", ex);
        }
    }

    public void ShowMain()
    {
        if (_window == null)
        {
            // İlk kurulum sihirbazı açıkken ikinci kopya: sihirbaz öne gelir (§5.8).
            var wiz = _app.Windows.OfType<FirstRunWindow>().FirstOrDefault();
            if (wiz == null) return;
            if (wiz.WindowState == WindowState.Minimized) wiz.WindowState = WindowState.Normal;
            wiz.Activate();
            return;
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Show();
        _window.Activate();
    }

    private void ShowNotice(string text)
    {
        _vm.Notice = text;
        var token = ++_noticeToken;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (token == _noticeToken) _vm.Notice = null;
        };
        t.Start();
    }

    // ───────────────────────────── IMainActions ─────────────────────────────

    public void CopyId()
    {
        if (string.IsNullOrEmpty(_vm.MyId)) return;
        if (!TrySetClipboard(UiText.FormatId(_vm.MyId))) return;
        _vm.CopyLabel = "✓ Kopyalandı";
        var token = ++_copyToken;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (token == _copyToken) _vm.CopyLabel = "Kopyala";
        };
        t.Start();
    }

    private static bool TrySetClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false; // Pano meşgul; kullanıcı tekrar deneyebilir.
        }
    }

    public void ShowConsent() => _consent.BringToFront();

    public void RetryHost() => _ = RestartHostAsync();

    /// <summary>Hata avı 2: "ateşle ve unut" çağrılarında istisna sessizce kaybolmaz — loglanır ve hata durumu gösterilir.</summary>
    private async Task RestartHostAsync()
    {
        try
        {
            await StopHostAsync();
            _vm.HostError = null;
            _vm.HostState = HostState.Starting;
            ApplyModeUi();
            StartHost();
        }
        catch (Exception ex)
        {
            AppLog.Error("Host yeniden başlatılamadı", ex);
            _vm.HostError = new ErrorText("Bağlantı kabul edilemiyor", "Bağlantı kabul etme yeniden başlatılamadı. Ayrıntı app.log dosyasında.");
            _vm.HostErrorCode = "error";
            _vm.HostState = HostState.Error;
        }
    }

    public void RefreshDevices()
    {
        var discovery = Discovery;
        _vm.SetDevices(LanDeviceList.Build(discovery?.Devices ?? [], DateTimeOffset.UtcNow, _vm.MyId));
        _vm.IsScanning = discovery != null && _discoveryError == null;
        _vm.DiscoveryError = _discoveryError != null ? UiText.Error(_discoveryError, lan: true) : null;
        // UDP 45100 meşgul/engelli: bağlantı kabulü sürer, ama bu bilgisayar diğerlerini otomatik bulamayabilir (kartta bilgi).
        _vm.HostWarning = _service != null
            ? new ErrorText($"{UiText.Product} servisi bağlantıları kabul ediyor",
                "Bu bilgisayara gelen bağlantılar servis tarafından kabul edilir: onay penceresi ve üstteki bant yine bu ekranda görünür."
                + (_service.UnattendedEnabled && _policy.UnattendedAllowed ? " Katılımsız erişim AÇIK (Ayarlar › Güvenlik)." : ""))
            : _discoveryError != null ? UiText.HostDiscoveryWarning(_discoveryError, UiText.LocalIPv4()) : null;
    }

    private LanDiscovery? Discovery => _host?.Discovery ?? _serviceDiscovery;

    void IMainActions.RefreshDevices()
    {
        Discovery?.Refresh();
        RefreshDevices();
    }

    public void DismissFirewallHint()
    {
        _settings.LanFirewallHintDismissed = true;
        _settings.Save();
        _vm.ShowFirewallHint = false;
    }

    /// <summary>S6-3/S6-4: Grup İlkesi (HKLM\Software\Policies\&lt;Ürün&gt;); her okumada güncel.</summary>
    private static readonly ManagedPolicyRegistrySource DomainPolicy = new();

    /// <summary>S6-4: yerel ağ duyurusunda bilgisayar adı — yalnızca ilke <c>AllowLanNameBroadcast=1</c> ise.</summary>
    private static string? AnnouncedName()
    {
        if (!DomainPolicy.AnnounceComputerName()) return null;
        var name = Environment.MachineName;
        return HostNames.IsValidComputerName(name) ? name : null;
    }

    /// <summary>Katılımsız bağlanma bilgisi: şifre (S4-2) veya Windows hesabı (S6-3); ikisi birden asla.</summary>
    private sealed record UnattendedAuth(string? Password, IDomainAuthClient? Domain)
    {
        public static readonly UnattendedAuth None = new(null, null);
        public ViewerOptions Apply(ViewerOptions o) => o with { UnattendedPassword = Password, DomainAuth = Domain };
    }

    /// <summary>
    /// S4-2: "Katılımsız bağlan" seçiliyse şifreyi bir kez alır. Seçili ama boşsa false (hata gösterilir).
    /// S6-3: "Windows hesabımla bağlan" seçiliyse şifre yok; Kerberos istemcisi (NTLM yalnızca bu bilgisayarın ilkesi izin verirse).
    /// </summary>
    private bool TryTakeAuth(out UnattendedAuth auth)
    {
        auth = UnattendedAuth.None;
        if (!_vm.UnattendedConnect) return true;
        if (_vm.DomainConnect)
        {
            auth = new UnattendedAuth(null, new NegotiateDomainClient { AllowNtlm = DomainPolicy.ReadFlag(ManagedPolicyRegistrySource.DomainAuthAllowNtlm) == true });
            return true;
        }
        var password = _vm.TakeUnattendedPassword();
        if (password != null)
        {
            auth = new UnattendedAuth(password, null);
            return true;
        }
        _vm.Page = MainPage.Connect;
        _vm.TargetError = "Katılımsız bağlanmak için şifreyi girin (veya seçeneği kapatın).";
        return false;
    }

    public void Connect(string input)
    {
        if (!TryTakeAuth(out var auth)) return;
        ConnectWith(input, auth);
    }

    private void ConnectWith(string input, UnattendedAuth auth)
    {
        _vm.ConnectError = null;
        if (_settings.IsLanMode)
        {
            ConnectLan(input, auth);
            return;
        }
        var id = UiText.ParseId(input);
        if (id == null)
        {
            var n = UiText.DigitCount(input);
            _vm.TargetError = n == 0 ? "9 haneli bir ID girin (ör. 482 913 075)." : $"9 haneli bir ID girin (şu an {n} hane).";
            return;
        }
        if (id == _vm.MyId)
        {
            _vm.TargetError = "Bu sizin kendi ID'niz. Bağlanmak istediğiniz bilgisayarın ID'sini girin.";
            return;
        }
        if (!_settings.IsRelayConfigured)
        {
            _vm.TargetError = "Önce Ayarlar > Bağlantı'dan sunucuyu ayarlayın.";
            return;
        }
        var known = OpenKnownHosts();
        if (known == null) return;
        var relay = _settings.ToEndpoint();
        var identity = _identity;
        var name = _settings.DisplayName;
        OpenViewer(UiText.FormatId(id), known, lan: false, address: "",
            async ct => await ViewerConnector.ConnectAsync(relay, identity, id, name, known,
                auth.Apply(await Viewer.ViewerVideo.OptionsAsync()), ct));
    }

    /// <summary>
    /// Yerel ağ: girdi 9 haneli ID (listeden adres bulunur), IPv4 adresi[:port] veya (S6-4) bilgisayar/DNS adı olabilir.
    /// Ad önce duyurulan adlarda aranır (aynı ad birden fazla cihazdaysa ID ile seçilmesi istenir), yoksa DNS ile çözülür.
    /// Her durumda kimlik TLS'te doğrulanır ve türetilen ID gösterilir.
    /// </summary>
    private void ConnectLan(string input, UnattendedAuth auth)
    {
        var text = input.Trim();
        var devices = Discovery?.Devices ?? [];
        var id = UiText.ParseId(text);
        if (id != null)
        {
            if (id == _vm.MyId)
            {
                _vm.TargetError = "Bu sizin kendi ID'niz. Bağlanmak istediğiniz bilgisayarın ID'sini girin.";
                return;
            }
            var dev = devices.FirstOrDefault(d => d.Id == id);
            if (dev == null)
            {
                // Uygulama yeni açıldıysa duyuru henüz gelmemiş olabilir: ağa sorgu gönder, kısa bir süre bekle.
                _ = ConnectLanWhenSeenAsync(id, auth);
                return;
            }
            StartLanViewer(dev.Endpoint, id, UiText.FormatId(id), auth);
            return;
        }
        if (!UiText.TryParseLanEndpoint(text, out var ep, out var portGiven))
        {
            if (text.Any(char.IsAsciiLetter) && HostNames.IsValidDnsName(text))
            {
                ConnectLanName(text, devices, auth);
                return;
            }
            _vm.TargetError = "9 haneli bir ID, geçerli bir IP adresi veya bilgisayar adı girin.";
            return;
        }
        // Duyurudan bilinen ID varsa onu da doğrula; yoksa koruma güvenlik kodu + TOFU (türetilen ID bağlanınca gösterilir).
        var known = devices.FirstOrDefault(d => d.Endpoint.Address.Equals(ep.Address) && (!portGiven || d.Endpoint.Port == ep.Port));
        if (known != null && !portGiven) ep = known.Endpoint;
        StartLanViewer(ep, known?.Id, ep.ToString(), auth);
    }

    /// <summary>
    /// ID duyurularda yoksa: yerel ağa sorgu gönderir ve en çok 3 sn cevap bekler (yeni açılan uygulama ilk duyuruyu
    /// henüz almamış olabilir). Bulunursa bağlanır, yoksa açıklayıcı hata. UI iş parçacığında çalışır.
    /// </summary>
    private async Task ConnectLanWhenSeenAsync(string id, UnattendedAuth auth)
    {
        try
        {
            var discovery = Discovery;
            discovery?.Refresh();
            LanDevice? dev = null;
            for (int i = 0; i < 12 && dev == null; i++)
            {
                await Task.Delay(250);
                dev = (Discovery?.Devices ?? []).FirstOrDefault(d => d.Id == id);
            }
            if (dev == null)
            {
                _vm.TargetError = $"Bu ID ağda bulunamadı. Diğer bilgisayarda {UiText.Product}'in açık olduğundan emin olun ya da IP adresini yazın (ör. 192.168.1.20).";
                return;
            }
            StartLanViewer(dev.Endpoint, id, UiText.FormatId(id), auth);
        }
        catch (Exception ex)
        {
            AppLog.Error("Yerel ağda ID aranırken hata", ex);
            _vm.TargetError = "Bağlantı başlatılamadı. Ayrıntı için app.log dosyasına bakın.";
        }
    }

    /// <summary>S6-4: ada göre bağlan (duyurulan ad → ID doğrulanır; yoksa DNS → anahtar TLS'te doğrulanır, ID gösterilir).</summary>
    private void ConnectLanName(string name, IReadOnlyCollection<LanDevice> devices, UnattendedAuth auth)
    {
        switch (LanNames.Find(devices, name, out var named))
        {
            case LanNameMatch.One when named is not null:
                if (named.Id == _vm.MyId)
                {
                    _vm.TargetError = "Bu sizin kendi bilgisayarınız. Bağlanmak istediğiniz bilgisayarın adını girin.";
                    return;
                }
                StartLanViewer(named.Endpoint, named.Id, $"{named.Name} · {UiText.FormatId(named.Id)}", auth);
                return;
            case LanNameMatch.Ambiguous:
                _vm.TargetError = "Bu adla ağda birden fazla cihaz var (biri adı taklit ediyor olabilir). Listeden ID'sine bakarak seçin.";
                return;
        }
        StartLanNameViewer(name, null, auth);
    }

    private void StartLanNameViewer(string hostName, string? expectedId, UnattendedAuth auth)
    {
        var known = OpenKnownHosts();
        if (known == null) return;
        var identity = _identity;
        var name = _settings.DisplayName;
        OpenViewer(expectedId is null ? hostName : $"{hostName} · {UiText.FormatId(expectedId)}", known, lan: true, address: hostName,
            async ct => await ViewerConnector.ConnectLanByNameAsync(hostName, expectedId, identity, name, known,
                auth.Apply(await Viewer.ViewerVideo.OptionsAsync()), ct));
    }

    public void ConnectDevice(LanDeviceItem device)
    {
        if (!TryTakeAuth(out var auth)) return;
        StartLanViewer(device.Endpoint, device.Id, device.Title, auth);
    }

    public void ConnectRecent(RecentItem item)
    {
        if (!TryTakeAuth(out var auth)) return;
        var d = item.Device;
        if (d.Lan != _settings.IsLanMode)
        {
            _vm.Page = MainPage.Connect;
            _vm.TargetError = d.Lan
                ? "Bu cihaz yerel ağ kaydı. Bağlanmak için Ayarlar > Bağlantı'dan yerel ağ moduna geçin."
                : "Bu cihaz sunucu kaydı. Bağlanmak için Ayarlar > Bağlantı'dan sunucu moduna geçin.";
            return;
        }
        if (!d.Lan)
        {
            ConnectWith(d.Id, auth);
            return;
        }
        var dev = (Discovery?.Devices ?? []).FirstOrDefault(x => x.Id == d.Id);
        if (dev != null)
        {
            StartLanViewer(dev.Endpoint, d.Id, UiText.FormatId(d.Id), auth);
            return;
        }
        if (UiText.TryParseLanEndpoint(d.Address, out var ep, out _))
        {
            StartLanViewer(ep, d.Id, UiText.FormatId(d.Id), auth); // ID TLS'te doğrulanır (LanIdMismatch)
            return;
        }
        if (d.Address.Any(char.IsAsciiLetter) && HostNames.IsValidDnsName(d.Address))
        {
            StartLanNameViewer(d.Address, d.Id, auth); // S6-4: adla kaydedilmiş; ID yine doğrulanır
            return;
        }
        _vm.Page = MainPage.Connect;
        _vm.TargetError = "Bu cihaz şu anda ağda görünmüyor. Diğer bilgisayarda uygulamanın açık olduğundan emin olun.";
    }

    private void StartLanViewer(IPEndPoint endpoint, string? expectedId, string label, UnattendedAuth auth)
    {
        var known = OpenKnownHosts();
        if (known == null) return;
        var identity = _identity;
        var name = _settings.DisplayName;
        OpenViewer(label, known, lan: true, address: endpoint.ToString(),
            async ct => await ViewerConnector.ConnectLanAsync(endpoint, expectedId, identity, name, known,
                auth.Apply(await Viewer.ViewerVideo.OptionsAsync()), ct));
    }

    private void OpenViewer(string label, IKnownHosts known, bool lan, string address, Func<CancellationToken, Task<ViewerSession>> connect)
    {
        _vm.TargetError = null;
        var request = new ViewerRequest(
            label,
            connect,
            (targetId, spki) => known.Trust(targetId, spki),
            () => new WinClipboard());
        try
        {
            var w = new ViewerWindow(request)
            {
                IsLan = lan,
                KeyboardMode = _settings.KeyboardMode == KeyboardMode.Text ? ViewerKeyboardMode.Text : ViewerKeyboardMode.Physical,
                Icon = AppIcons.Window,
                History = SessionHistoryStores.Default, // S5-3
            };
            w.HostMacReceived += (peerId, mac) => OnHostMac(peerId, lan, mac); // S5-3: Wake-on-LAN
            // Onay alınınca cihaz "Cihazlar" listesine yazılır (WinForms ViewerForm.Connected ile aynı an).
            w.Connected += (peerId, peerName) =>
            {
                _settings.TouchRecent(peerId, UiText.PeerNameOrNull(peerName) ?? "", lan, address);
                _settings.Save();
                RefreshRecent();
            };
            w.KeyboardModeChanged += mode =>
            {
                _settings.KeyboardMode = mode == ViewerKeyboardMode.Text ? KeyboardMode.Text : KeyboardMode.Physical;
                _settings.Save();
            };
            w.Show();
        }
        catch (Exception ex)
        {
            AppLog.Error("Viewer penceresi açılamadı", ex);
            _vm.ConnectError = new ErrorText("Bağlantı penceresi açılamadı", "Ayrıntı app.log dosyasında.");
        }
    }

    private IKnownHosts? OpenKnownHosts()
    {
        try
        {
            return _knownHosts ??= new FileKnownHosts(AppPaths.KnownHostsFile);
        }
        catch (Exception ex)
        {
            AppLog.Error("Bilinen cihazlar dosyası açılamadı", ex);
            _vm.Page = MainPage.Connect;
            _vm.ConnectError = new ErrorText("Bilinen cihazlar dosyası açılamadı", "Ayrıntı app.log dosyasında.");
            return null;
        }
    }

    private void RefreshRecent()
    {
        var now = DateTimeOffset.Now;
        _vm.SetRecent(_settings.RecentDevices.Select(d => new RecentItem(d, now)));
    }

    public void RemoveRecent(RecentItem item)
    {
        _settings.RecentDevices.Remove(item.Device);
        _settings.Save();
        RefreshRecent();
    }

    public void RenameRecent(RecentItem item)
    {
        var d = item.Device;
        _vm.Sheet = new RenameSheetViewModel(UiText.FormatId(d.Id), d.Label, UiText.PeerNameOrNull(d.Name) ?? "", label =>
        {
            _vm.Sheet = null;
            if (label == null) return;
            d.Label = label;
            _settings.Save();
            RefreshRecent();
        });
    }

    public void CopyRecentId(RecentItem item) => TrySetClipboard(UiText.FormatId(item.Device.Id));

    // ───────────────────────────── Ayarlar ─────────────────────────────

    private SettingsViewModel NewSettingsVm()
    {
        var vm = new SettingsViewModel(_settings, _settings.IsLanMode ? UiText.LocalIPv4() : null, _policy) { Actions = this };
        vm.Unattended = UnattendedSettingsSummary.Build(ServiceStatusReader.ReadFresh(), ServiceStatusReader.IsInstalled(), _policy);
        vm.ManageUnattended = () => ServiceCommands.LaunchElevated("--unattended-admin");
        vm.InstallService = () => ServiceCommands.LaunchElevated("--install-service");
        return vm;
    }

    public void PreviewAppearance(ThemeChoice theme, AccentChoice accent) => ThemeManager.Apply(theme, accent);

    public void SaveSettings(SettingsViewModel settings) => TrySaveSettings(settings);

    private bool TrySaveSettings(SettingsViewModel s)
    {
        var before = (_settings.RelayHost, _settings.RelayPort, _settings.RelayPin, _settings.DisplayName, _settings.Mode);
        var updateBefore = (_settings.UpdateBaseUrl, _settings.UpdateChannel);
        if (!s.TryApply(_settings)) return false;
        _settings.Save();
        ThemeManager.Apply(_settings.Theme, _settings.EffectiveAccent);
        if (updateBefore != (_settings.UpdateBaseUrl, _settings.UpdateChannel)) _updates.Start(_settings);
        var after = (_settings.RelayHost, _settings.RelayPort, _settings.RelayPin, _settings.DisplayName, _settings.Mode);
        _vm.Settings = NewSettingsVm();
        if (_host != null) _host.Agent.MaxSessions = _policy.EffectiveMaxViewers(_settings.MaxViewers); // S5-4: süren oturumlar kesilmez
        if (before != after || _host == null) _ = RestartHostAsync();
        else ApplyModeUi();
        return true;
    }

    private void OnLeavingDirtySettings(MainPage target)
    {
        var s = _vm.Settings;
        if (s == null)
        {
            _vm.ForcePage(target);
            return;
        }
        _vm.Sheet = new MessageSheetViewModel
        {
            Title = "Değişiklikler kaydedilmedi",
            Body = "Ayarlarda yaptığınız değişiklikleri kaydetmek istiyor musunuz?",
            Icon = SheetIcon.Info,
            PrimaryText = "Kaydet",
            SecondaryText = "Kaydetme",
            Primary = new RelayCommand(() =>
            {
                _vm.Sheet = null;
                if (TrySaveSettings(s)) _vm.ForcePage(target);
            }),
            Secondary = new RelayCommand(() =>
            {
                _vm.Sheet = null;
                s.Revert();
                _vm.ForcePage(target);
            }),
            Cancel = new RelayCommand(() => _vm.Sheet = null),
        };
    }

    public void OpenLogFolder() => Launch(AppPaths.DataDir);

    public void OpenNetworkSettings() => Launch("ms-settings:network");

    public void OpenNetworkStatus() => Launch("ms-settings:network-status");

    // ───────────────────────────── Ağ profili (S3-12) ─────────────────────────────

    private void ApplyPublicNetworkHint() =>
        _vm.ShowPublicNetworkHint = PublicNetworkHint.ShouldShow(_settings.IsLanMode, _hasNetwork, _networkCategories);

    /// <summary>
    /// Bağlı ağların profilini arka planda okur (NLM COM, UI iş parçacığını bekletmez) ve ipucunu günceller.
    /// <paramref name="recheck"/>: adres değişince Windows ağı birkaç saniye sonra sınıflandırır; bir kez daha bakılır.
    /// Asla fırlatmaz: hata günlüğe yazılır, ipucu gizlenir.
    /// </summary>
    private void RefreshNetworkProfile(bool recheck)
    {
        if (!_settings.IsLanMode)
        {
            _networkCategories = null;
            ApplyPublicNetworkHint();
            return;
        }
        var token = ++_profileToken;
        _ = Task.Run(async () =>
        {
            try
            {
                for (var pass = 0; pass < (recheck ? 2 : 1); pass++)
                {
                    if (pass > 0) await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    var cats = NetworkProfile.ConnectedCategories();
                    await _ui.InvokeAsync(() =>
                    {
                        if (_shuttingDown || token != _profileToken) return;
                        _networkCategories = cats;
                        ApplyPublicNetworkHint();
                    });
                }
            }
            catch (Exception e)
            {
                AppLog.Error("Ağ profili güncellenemedi", e);
                try
                {
                    _ = _ui.BeginInvoke(() =>
                    {
                        _networkCategories = null;
                        ApplyPublicNetworkHint();
                    });
                }
                catch (InvalidOperationException)
                {
                    // Dispatcher kapanıyor.
                }
            }
        });
    }

    private static void Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error("Açılamadı", e);
        }
    }

    // ───────────────────────────── Güncelleme ─────────────────────────────

    private void OnUpdateAvailable(UpdateManifest m, bool mandatory)
    {
        _update = m;
        _vm.UpdateVersion = $"{UiText.Product} {m.Version}";
        _vm.UpdateMandatory = mandatory;
        _vm.UpdateVisible = true;
    }

    public void ShowUpdateDetails()
    {
        if (_update is not { } m) return;
        _vm.Sheet = UpdateSheet(m, () => _vm.Sheet = null);
    }

    /// <summary>Güncelleme ayrıntıları sheet'i (ekran görüntüsü modu da kullanır).</summary>
    public static MessageSheetViewModel UpdateSheet(UpdateManifest m, Action close)
    {
        var cmd = new RelayCommand(close);
        return new MessageSheetViewModel
        {
            Title = $"{UiText.Product} {m.Version}",
            Body = $"Yayın tarihi: {m.Released.LocalDateTime:d MMMM yyyy}",
            Notes = m.Notes.Length == 0 ? "(Sürüm notu yok.)" : m.Notes,
            Footnote = "Güncelleme otomatik kurulmaz. Yeni sürümü BT yöneticinizden veya resmi indirme sayfasından alın.",
            Icon = SheetIcon.Update,
            PrimaryText = "Tamam",
            Primary = cmd,
            Cancel = cmd,
        };
    }

    // ───────────────────────────── Kapatma ─────────────────────────────

    /// <summary>× / Alt+F4: oturum açıksa sheet (U-15); değilse host'u durdurup çıkar.</summary>
    private bool CanClose()
    {
        if (_closeAfterShutdown) return true;
        if (_shuttingDown) return false;
        if (_vm.Session is { } s)
        {
            _vm.Sheet = CloseSheet(_sessions.Multiple ? $"{_sessions.Count} kişinin" : s.PeerNameInSentence, () =>
            {
                _vm.Sheet = null;
                _ = ShutdownAsync();
            }, () => _vm.Sheet = null);
            return false;
        }
        _ = ShutdownAsync();
        return false;
    }

    /// <summary>Kapatma onayı sheet'i (§5.2 3l): Vazgeç renkli ve varsayılan.</summary>
    public static MessageSheetViewModel CloseSheet(string peerInSentence, Action closeAnyway, Action cancel)
    {
        var c = new RelayCommand(cancel);
        return new MessageSheetViewModel
        {
            Title = "Bağlantı açık",
            Body = $"Kapatırsanız {peerInSentence} bağlantısı kesilir ve {UiText.Product} kapanır.",
            Icon = SheetIcon.Warning,
            PrimaryText = "Vazgeç",
            SecondaryText = "Bağlantıyı kes ve kapat",
            Primary = c,
            Secondary = new RelayCommand(closeAnyway),
            Cancel = c,
        };
    }

    private async Task ShutdownAsync()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _updates.Stop();
        _timer.Stop();
        _window?.Hide();
        foreach (var w in _app.Windows.OfType<ViewerWindow>().ToList()) w.Close();
        try
        {
            await StopHostAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Kapatma sırasında hata", ex);
        }
        _closeAfterShutdown = true;
        _window?.Close();
        _app.Shutdown(0);
    }

    public void Dispose()
    {
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _timer.Stop();
        _updates.Dispose();
        _tray?.Dispose();
        _tray = null;
    }
}
