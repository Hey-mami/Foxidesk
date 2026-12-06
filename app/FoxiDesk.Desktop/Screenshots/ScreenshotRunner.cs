using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Update;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Screenshots;

/// <summary>
/// Ekran görüntüsü modu (S3-5, design.md §9): <c>FoxiDesk.exe --screenshots &lt;klasör&gt; [--theme light|dark]
/// [--accent blue|indigo|teal|graphite|orange]</c>. Her pencere/durumu örnek görünüm modelleriyle (ağ yok, ayar/log yazılmaz)
/// ekran dışında çizer ve 1× ile 2× PNG kaydeder: <c>&lt;nn&gt;-&lt;ekran&gt;-&lt;durum&gt;-&lt;tema&gt;-&lt;vurgu&gt;[@2x].png</c>.
/// Mica çizilemez: görüntüler düz yedek renklerle alınır (CI'da esas alınan, §9).
/// </summary>
public static class ScreenshotRunner
{
    private const string Fp1 = "32f7ff1c9a0b4e5d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a39281706f5e4d3b051";
    private const string Fp2 = "32f7ff1c9a0b4e5d1111aaaa4e3d2c1b0a9f8e7d6c5b4a39281706f5e4d3c9e2";

    private static StreamWriter? _log;
    private static StreamWriter? _layout;
    private static bool _writePngs = true;
    private static readonly Dictionary<string, int> LayoutTotals = [];
    /// <summary>Senaryonun çizimden sonra geri alınacak durumu (ör. örnek viewer oturum listesi).</summary>
    private static Action? _afterRender;

    public static int Run(string[] args)
    {
        if (args.Length < 2)
            return 2;
        _writePngs = args[0] != "--layout-report";
        var dir = Path.GetFullPath(args[1]);
        var theme = ThemeChoice.Light;
        var accent = AppSettings.DefaultAccent;
        for (var i = 2; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--theme":
                    theme = args[i + 1].Equals("dark", StringComparison.OrdinalIgnoreCase) ? ThemeChoice.Dark : ThemeChoice.Light;
                    break;
                case "--accent":
                    if (!Enum.TryParse(args[i + 1], ignoreCase: true, out accent)) return 2;
                    break;
                default:
                    return 2;
            }
        }
        Directory.CreateDirectory(dir);
        // Ekran görüntüsü modu: disk/ağ/sistem kancası yok; DWM (Mica) çağrısı yok, dönen halkalar durağan.
        AppLog.Enabled = false;
        AppSettings.Persist = false;
        Backdrop.Enabled = false;
        Views.Controls.Spinner.Animate = false;

        var suffix = $"{theme.ToString().ToLowerInvariant()}-{accent.ToString().ToLowerInvariant()}";
        _log = new StreamWriter(Path.Combine(dir, $"screenshots-{suffix}.log"), append: false, Encoding.UTF8) { AutoFlush = true };
        _layout = new StreamWriter(Path.Combine(dir, $"layout-{suffix}.txt"), append: false, Encoding.UTF8) { AutoFlush = true };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log($"CRASH (AppDomain): {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log($"UNOBSERVED: {e.Exception}");
            e.SetObserved();
        };

        var failures = 0;
        try
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) =>
            {
                Log($"DISPATCHER: {e.Exception}");
                failures++;
                e.Handled = true;
            };
            app.InitializeComponent();
            app.InstallBrandResources();
            ThemeManager.Initialize(app, theme, accent, watchSystem: false);

            foreach (var (name, make) in Scenarios())
            {
                Log($"START {name}");
                try
                {
                    try
                    {
                        var w = make();
                        Render(w, dir, $"{name}-{suffix}");
                    }
                    finally
                    {
                        var cleanup = _afterRender;
                        _afterRender = null;
                        cleanup?.Invoke();
                    }
                    Log($"OK    {name}");
                }
                catch (Exception e)
                {
                    failures++;
                    Log($"FAIL  {name}: {e}");
                }
            }
            app.Shutdown();
        }
        catch (Exception e)
        {
            failures++;
            Log($"FATAL: {e}");
        }
        Log(failures == 0 ? "Tamam." : $"{failures} hata.");
        var totals = string.Join(", ", LayoutTotals.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        _layout.WriteLine($"LAYOUT-TOTAL {suffix}: {(totals.Length == 0 ? "temiz" : totals)}");
        Log($"LAYOUT-TOTAL {suffix}: {(totals.Length == 0 ? "temiz" : totals)}");
        _layout.Dispose();
        _log.Dispose();
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Hem log dosyasına hem stdout'a, hemen boşaltarak (çökme olursa son satır görünsün).</summary>
    private static void Log(string line)
    {
        try
        {
            _log?.WriteLine(line);
            Console.Out.WriteLine(line);
            Console.Out.Flush();
        }
        catch (Exception)
        {
            // Günlük yazılamazsa sürdür.
        }
    }

    // ───────────────────────────── Senaryolar ─────────────────────────────

    private static IEnumerable<(string Name, Func<Window> Make)> Scenarios()
    {
        FirstRunWindow FirstRun(FirstRunStep step, Action<FirstRunViewModel>? edit = null)
        {
            var vm = new FirstRunViewModel { MyId = "482913075" };
            edit?.Invoke(vm);
            vm.Step = step;
            return new FirstRunWindow(vm);
        }
        yield return ("01-firstrun-mode", () => FirstRun(FirstRunStep.Mode));
        yield return ("02-firstrun-firewall", () => FirstRun(FirstRunStep.Firewall));
        yield return ("03-firstrun-server-error", () => FirstRun(FirstRunStep.Server, vm =>
        {
            vm.Mode = ConnectionMode.Relay;
            vm.RelayHost = "192.168.1.10";
            vm.RelayPin = "32f7ff1c";
            vm.RelayPinError = "Sunucu kimliği tam olarak 64 onaltılık karakter (0-9, a-f) olmalı.";
        }));
        yield return ("04-firstrun-name", () => FirstRun(FirstRunStep.Name));
        yield return ("05-firstrun-ready", () => FirstRun(FirstRunStep.Ready));

        yield return ("10-main-host-ready-lan", () => Main(vm => vm.ShowFirewallHint = false));
        yield return ("11-main-host-firewallhint", () => Main(vm => vm.ShowFirewallHint = true));
        yield return ("12-main-host-starting", () => Main(vm =>
        {
            vm.MyId = null;
            vm.HostState = HostState.Starting;
        }));
        yield return ("13-main-host-error-relay", () => Main(vm =>
        {
            Relay(vm);
            vm.HostError = UiText.Error("unreachable", hostSide: true);
            vm.HostErrorCode = "unreachable";
            vm.HostState = HostState.Error;
        }));
        yield return ("14-main-host-consentpending", () => Main(vm => vm.HostState = HostState.ConsentPending));
        yield return ("15-main-host-session", () => Main(vm =>
        {
            vm.Session = new SessionViewModel(SampleSession(control: true));
            vm.HostState = HostState.InSession;
        }));
        // S5-4: iki kişi bağlı — kartta "ve 1 kişi daha bağlı", düğme "Hepsini kes".
        yield return ("15b-main-host-two-sessions", () => Main(vm =>
        {
            var all = TwoSessions();
            vm.Session = all.First;
            vm.MoreSessionsText = all.MoreText;
            vm.HostState = HostState.InSession;
        }));
        yield return ("16-main-host-cooldown", () => Main(vm =>
        {
            vm.CooldownMinutes = 8;
            vm.HostState = HostState.Cooldown;
        }));
        yield return ("17-main-host-update", () => Main(vm =>
        {
            vm.UpdateVersion = "FoxiDesk 0.4.0";
            vm.UpdateVisible = true;
        }));
        yield return ("18-main-host-notice", () => Main(vm => vm.Notice = "Bağlantı isteği geri çekildi."));
        yield return ("19-main-host-nonetwork", () => Main(vm =>
        {
            vm.ModeBadgeText = "Yerel ağ · ağ yok";
            vm.HostState = HostState.NoNetwork;
        }));
        yield return ("19b-main-host-discoverywarning", () => Main(vm =>
            vm.HostWarning = UiText.HostDiscoveryWarning(FoxiDesk.Core.Net.LanErrorCodes.DiscoveryPortInUse, "192.168.1.23")));
        // S3-12: bağlı ağ Windows'ta "Ortak" — engellemeyen ipucu + "Ağ ayarlarını aç".
        yield return ("19d-main-host-publicnetwork", () => Main(vm => vm.ShowPublicNetworkHint = true));
        yield return ("19c-main-host-portinuse", () => Main(vm =>
        {
            vm.HostError = UiText.Error(FoxiDesk.Core.Net.LanErrorCodes.PortInUse, hostSide: true, lan: true);
            vm.HostErrorCode = FoxiDesk.Core.Net.LanErrorCodes.PortInUse;
            vm.HostState = HostState.Error;
        }));

        yield return ("20-main-connect-devices", () => Main(vm =>
        {
            vm.Page = MainPage.Connect;
            vm.SetDevices(SampleDevices());
            vm.SelectedDevice = vm.Devices[0];
        }));
        yield return ("21-main-connect-empty", () => Main(vm => vm.Page = MainPage.Connect));
        yield return ("22-main-connect-inlineerror", () => Main(vm =>
        {
            vm.Page = MainPage.Connect;
            vm.SetDevices(SampleDevices().Take(2));
            vm.TargetText = "482 913 0";
            vm.TargetError = "9 haneli bir ID veya geçerli bir IP adresi girin.";
        }));
        yield return ("23-main-connect-relay", () => Main(vm =>
        {
            Relay(vm);
            vm.Page = MainPage.Connect;
            vm.SetRecent(SampleRecent());
        }));
        yield return ("24-main-connect-session", () => Main(vm =>
        {
            vm.Page = MainPage.Connect;
            vm.SetDevices(SampleDevices());
            vm.Session = new SessionViewModel(SampleSession(control: false));
            vm.HostState = HostState.InSession;
        }));
        // S6-3: katılımsız bağlanma yöntemi "Windows hesabımla bağlan" seçili.
        yield return ("25-main-connect-domain", () => Main(vm =>
        {
            vm.Page = MainPage.Connect;
            vm.SetDevices(SampleNamedDevices());
            vm.UnattendedConnect = true;
            vm.DomainConnect = true;
            vm.TargetText = "MUHASEBE-PC03";
        }));
        // S6-4: duyurulan bilgisayar adları (ilkeyle açık) + aynı ad iki cihazda uyarısı.
        yield return ("26-main-connect-names", () => Main(vm =>
        {
            vm.Page = MainPage.Connect;
            vm.SetDevices(SampleNamedDevices());
            vm.SelectedDevice = vm.Devices[0];
        }));
        yield return ("27-main-connect-name-ambiguous", () => Main(vm =>
        {
            vm.Page = MainPage.Connect;
            vm.SetDevices(SampleNamedDevices());
            vm.TargetText = "DEPO-PC";
            vm.TargetError = "Bu adla ağda birden fazla cihaz var (biri adı taklit ediyor olabilir). Listeden ID'sine bakarak seçin.";
        }));

        yield return ("30-main-devices-list", () => Main(vm =>
        {
            vm.Page = MainPage.Devices;
            vm.SetRecent(SampleRecent());
        }));
        yield return ("31-main-devices-empty", () => Main(vm => vm.Page = MainPage.Devices));
        // S5-3: oturum geçmişi (dolu / boş), sistem bilgisi, yeniden başlatma onayı (host).
        yield return ("33-main-history", () => Main(vm =>
        {
            vm.Page = MainPage.History;
            vm.SetHistory(SampleHistory());
        }));
        yield return ("34-main-history-empty", () => Main(vm => vm.Page = MainPage.History));
        yield return ("65-credentials", () => new CredentialWindow("Ayşe Demir — Muhasebe", _ => { }, () => { }));
        yield return ("63-sysinfo", () => new SystemInfoWindow(Viewer.Logic.SystemInfoText.Sample(), "Ayşe Demir — Muhasebe"));
        yield return ("64-restart-confirm", () =>
            new RestartConfirmWindow(new RestartConfirmViewModel("Ali Yılmaz — X Bilişim", DateTime.UtcNow), live: false));
        yield return ("32-main-devices-rename", () => Main(vm =>
        {
            vm.Page = MainPage.Devices;
            vm.SetRecent(SampleRecent());
            vm.Sheet = new RenameSheetViewModel("482 913 075", "Muhasebe bilgisayarı", "Ayşe Demir — Muhasebe", _ => { });
        }));

        yield return ("40-main-settings-general", () => Main(vm => Settings(vm, SettingsSection.General)));
        yield return ("41-main-settings-connection-lan", () => Main(vm => Settings(vm, SettingsSection.Connection)));
        yield return ("42-main-settings-connection-relay-error", () => Main(vm =>
        {
            Settings(vm, SettingsSection.Connection);
            var s = vm.Settings!;
            s.Mode = ConnectionMode.Relay;
            s.RelayHost = "relay.firma.com.tr";
            s.RelayPin = "32f7 ff1c";
            s.TryApply(new AppSettings());
            s.Section = SettingsSection.Connection;
        }));
        yield return ("43-main-settings-security", () => Main(vm => Settings(vm, SettingsSection.Security)));
        // S6-2: Grup İlkesi ile yönetilen bilgisayar: "Kurum ilkeleri" kartı, kilitli "En fazla kişi", katılımsız erişim kapalı.
        yield return ("43b-main-settings-security-managed", () => Main(vm =>
        {
            var policy = FoxiDesk.Core.Policy.HostPolicy.Read(new FoxiDesk.Core.Policy.MemoryPolicySource()
                .Set(FoxiDesk.Core.Policy.PolicyNames.AllowUnattended, 0)
                .Set(FoxiDesk.Core.Policy.PolicyNames.AllowFileRead, 0)
                .Set(FoxiDesk.Core.Policy.PolicyNames.MaxViewers, 1)
                .Set(FoxiDesk.Core.Policy.PolicyNames.AllowRemoteRestart, 0));
            Settings(vm, SettingsSection.Security, policy);
            vm.Settings!.Unattended = UnattendedSettingsSummary.Build(null, installed: true, policy);
        }));
        yield return ("16-main-host-managed", () => Main(vm => vm.HostState = HostState.Managed));
        yield return ("44-main-settings-updates", () => Main(vm => Settings(vm, SettingsSection.Updates)));
        yield return ("45-main-settings-about", () => Main(vm => Settings(vm, SettingsSection.About)));

        yield return ("50-sheet-close", () => Main(vm =>
        {
            vm.Session = new SessionViewModel(SampleSession(control: true));
            vm.HostState = HostState.InSession;
            vm.Sheet = AppHost.CloseSheet("Ali Yılmaz'ın", () => { }, () => { });
        }));
        yield return ("51-sheet-update", () => Main(vm =>
        {
            vm.UpdateVersion = "FoxiDesk 0.4.0";
            vm.UpdateVisible = true;
            vm.Sheet = AppHost.UpdateSheet(new UpdateManifest("FoxiDesk", "stable", SemVer.Parse("0.4.0"), null,
                new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
                "• Yeni WPF arayüzü\n• Yerel ağda cihaz bulma iyileştirildi\n• Dosya gönderiminde ilerleme göstergesi", []), () => { });
        }));
        yield return ("52-sheet-keychanged", () => Main(vm =>
        {
            vm.Page = MainPage.Connect;
            vm.Sheet = new KeyChangedViewModel("482913075", Fp1, Fp2, _ => { });
        }));

        yield return ("60-consent-open", () => Consent(SampleRequest("Ali Yılmaz — X Bilişim"), 0.6, null));
        yield return ("61-consent-final", () => Consent(SampleRequest("Ali Yılmaz — X Bilişim"), 23, vm => vm.AllowControl = true));
        yield return ("62-consent-anonymous-details", () => Consent(SampleRequest(""), 5, vm =>
        {
            vm.AllowFiles = true;
            vm.ShowDetails = true;
        }));
        // S5-4: biri zaten bağlıyken gelen ikinci istek — panel bunu açıkça söyler, onay ayrı verilir.
        yield return ("63-consent-second-viewer", () =>
        {
            var opened = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
            var vm = new ConsentViewModel(SampleRequest("Mehmet Kaya"), opened) { AlreadyConnected = "Ali Yılmaz — X Bilişim bağlı" };
            vm.Tick(opened.AddSeconds(3));
            return new ConsentWindow(vm, live: false);
        });
        // S5-2: "Dosya alabilir" (ayrı izin, varsayılan kapalı; burada açılmış hâli).
        yield return ("64-consent-fileread", () => Consent(SampleRequest("Ali Yılmaz — X Bilişim") with { OfferFileRead = true }, 23, vm =>
        {
            vm.AllowFiles = true;
            vm.AllowFileRead = true;
        }));
        // S6-2: Grup İlkesi dosya izinlerini yasaklamış: iki dosya seçeneği de gösterilmez.
        yield return ("64b-consent-policy-nofiles", () => Consent(SampleRequest("Ali Yılmaz — X Bilişim") with { OfferFileRead = false, OfferFileTransfer = false }, 23, null));

        var n = 80;
        foreach (var st in new[] { "connecting", "consent", "connected", "viewonly", "filedrop", "filexfer", "error", "fullscreen" })
        {
            var state = st;
            yield return ($"{n++}-viewer-{state}", () => Viewer.ViewerWindow.CreateSample(state));
        }
        // Dar pencere (§4.7): metinler gizlenir, ölçek/klavye/yenile "⋯" menüsüne taşınır; "Bağlantıyı kes" yerinde kalır.
        yield return ($"{n++}-viewer-narrow", () =>
        {
            var w = Viewer.ViewerWindow.CreateSample("connected");
            w.Width = 760;
            return w;
        });
        yield return ($"{n++}-viewer-medium", () =>
        {
            var w = Viewer.ViewerWindow.CreateSample("viewonly");
            w.Width = 960;
            return w;
        });
        // En dar pencere (MinWidth 640, S3-12): monitör listesi, pano ve dosya da "⋯" menüsünde; ad iki satır.
        yield return ($"{n++}-viewer-narrowest", () =>
        {
            var w = Viewer.ViewerWindow.CreateSample("connected");
            w.Width = 640;
            return w;
        });
        yield return ($"{n++}-viewer-narrowest-viewonly", () =>
        {
            var w = Viewer.ViewerWindow.CreateSample("viewonly");
            w.Width = 640;
            return w;
        });
        // S5-4: iki viewer oturumu açık — araç çubuğunda "Oturumlar" geçiş düğmesi (geniş ve en dar pencere).
        foreach (var width in new[] { 1100, 640 })
        {
            var wd = width;
            yield return ($"{n++}-viewer-sessions-{wd}", () =>
            {
                var a = Viewer.ViewerSessions.AddSample("Ayşe Demir — Muhasebe", "482 913 075 · bağlı");
                var b = Viewer.ViewerSessions.AddSample("907 112 563", "907 112 563 · bağlı");
                _afterRender = () =>
                {
                    Viewer.ViewerSessions.List.Remove(a);
                    Viewer.ViewerSessions.List.Remove(b);
                };
                var w = Viewer.ViewerWindow.CreateSample("connected");
                w.Width = wd;
                return w;
            });
        }
        // S5-1: sohbet yan paneli açık; ekranda çizim paleti (okunmamış rozeti ile); dar pencerede sohbet.
        yield return ("93-viewer-chat", () => Viewer.ViewerWindow.CreateSample("chat"));
        yield return ("94-viewer-annotate", () => Viewer.ViewerWindow.CreateSample("annotate"));
        yield return ("95-viewer-chat-narrow", () =>
        {
            var w = Viewer.ViewerWindow.CreateSample("chat");
            w.Width = 800;
            return w;
        });
        yield return ($"{n++}-viewer-tools-menu", Viewer.ViewerWindow.CreateToolsSample); // S5-3
        // S7: Ctrl+Shift+D ölçüm paneli (örnek sayılar); geniş ve en dar pencere.
        yield return ("97-viewer-metrics", () => Viewer.ViewerWindow.CreateSample("metrics"));
        yield return ("98-viewer-metrics-narrow", () =>
        {
            var w = Viewer.ViewerWindow.CreateSample("metrics");
            w.Width = 640;
            return w;
        });

        yield return ("70-banner-control", () => new SessionBannerWindow(Sessions(SampleSession(control: true)), null, default, live: false));
        yield return ("71-banner-view", () => new SessionBannerWindow(Sessions(SampleSession(control: false)), null, default, live: false));
        yield return ("72-banner-file", () =>
        {
            var s = Sessions(SampleSession(control: true));
            s.IncomingFile = "Dosya alındı: rapor.xlsx";
            return new SessionBannerWindow(s, null, default, live: false);
        });
        // S5-4: iki izleyici — her satırda ad + ID + izinler + kendi "Bağlantıyı kes"; sağda "Hepsini kes".
        // S6-0: her satırda kendi "Dosyalarıma erişebilir" düğmesi (ilkinde açık, ikincisinde kapalı/soluk).
        yield return ("73-banner-two-viewers", () =>
        {
            var all = TwoSessions();
            foreach (var s in all.Items) s.FileReadSupported = true;
            all.Items[0].ApplyFileRead(true);
            return new SessionBannerWindow(all, null, default, live: false);
        });
        yield return ("74-banner-four-viewers", () =>
        {
            var s = TwoSessions();
            s.Add(new SessionInfo("s3", "", Fp1.Replace('3', '7'), "111 222", new Permissions(true, false, false), DateTimeOffset.Now.AddMinutes(-1)));
            s.Add(new SessionInfo("s4", "Destek Ekibi — Zeynep", Fp2.Replace('2', '8'), "333 444", new Permissions(true, true, true, true), DateTimeOffset.Now.AddSeconds(-20)));
            return new SessionBannerWindow(s, null, default, live: false);
        });
        // S5-1: bantta sohbet (2 okunmamış) ve çizim düğmeleri; host sohbet penceresi.
        yield return ("75-banner-collab", () =>
        {
            var all = TwoSessions();
            foreach (var s in all.Items)
            {
                s.ChatEnabled = true;
                s.AnnotationEnabled = true;
            }
            var first = all.Items[0];
            first.Chat.Receive("Merhaba, bağlandım. Ekranınızda gösteriyorum.", DateTimeOffset.Now);
            first.Chat.Receive("Sağ alttaki simgeye bakın.", DateTimeOffset.Now);
            return new SessionBannerWindow(all, null, default, live: false);
        });
        yield return ("76-host-chat", () =>
        {
            var s = new SessionViewModel(SampleSession(control: true));
            var t = new DateTimeOffset(2026, 11, 20, 10, 41, 0, TimeSpan.FromHours(3));
            s.Chat.PeerName = s.PeerName;
            s.Chat.SetSender(_ => Task.FromResult(FoxiDesk.Core.Net.ChatSendStatus.Sent));
            s.Chat.AddSystem(Views.Chat.ChatTexts.Started, t);
            s.Chat.Receive("Merhaba, yazıcı sorununa bakmak için bağlandım. Ekranınızda kırmızı okla gösteriyorum.", t.AddMinutes(1));
            s.Chat.AddMine("Tamam, görüyorum. Teşekkürler!", t.AddMinutes(2));
            s.Chat.Draft = "Şimdi deniyorum.";
            return new Views.Chat.HostChatWindow(s.Chat);
        });
        // S5-2: karşı taraf dosya indiriyor; bantta ilerleme + "Durdur", klasör simgesi (Dosya alabilir açık).
        yield return ("77-banner-transfer", () =>
        {
            var all = Sessions(SampleSession(control: true));
            var s = all.Items[0];
            s.FileReadSupported = true;
            s.ApplyFileRead(true);
            s.OnFileActivity(new FileActivity(FileDirection.ToViewer, FileActivityState.Progress, "Teklif 2026.pdf", 2_418_342, 1_088_254, null));
            return new SessionBannerWindow(all, null, default, live: false);
        });
        // S5-2: viewer dosya yöneticisi (iki bölme + aktarım kuyruğu) ve izin yokken uzak bölme.
        yield return ("97-files-queue", () => Viewer.FileManager.FileManagerSample.Create("queue"));
        yield return ("98-files-noperm", () => Viewer.FileManager.FileManagerSample.Create("noperm"));
    }

    private static MainWindow Main(Action<MainViewModel> edit)
    {
        var vm = new MainViewModel
        {
            IsLanMode = true,
            ModeBadgeText = "Yerel ağ · 192.168.1.23",
            MyId = "482913075",
            HostState = HostState.Ready,
        };
        edit(vm);
        return new MainWindow(vm);
    }

    private static void Relay(MainViewModel vm)
    {
        vm.IsLanMode = false;
        vm.ModeBadgeText = "Sunucu";
        vm.ModeBadgeTip = "Sunucu: 192.168.1.10:8443";
    }

    private static void Settings(MainViewModel vm, SettingsSection section, FoxiDesk.Core.Policy.HostPolicy? policy = null)
    {
        var s = new AppSettings
        {
            ConnectionMode = ConnectionMode.Lan,
            DisplayName = "Ayşe Demir — Muhasebe",
            UpdateBaseUrl = "https://guncelleme.firma.com.tr",
            BlockedFingerprints = [Fp1, Fp2],
        };
        s.BlockedAt[Fp1] = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        vm.Page = MainPage.Settings;
        vm.Settings = new SettingsViewModel(s, "192.168.1.23", policy) { Section = section, Theme = ThemeManager.Theme, Accent = ThemeManager.Accent };
        if (section == SettingsSection.General) vm.Settings.DisplayName = "Ayşe Demir — Muhasebe ";
    }

    private static ConsentWindow Consent(ConsentRequest req, double secondsSinceOpen, Action<ConsentViewModel>? edit)
    {
        var opened = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        var vm = new ConsentViewModel(req, opened);
        edit?.Invoke(vm);
        vm.Tick(opened.AddSeconds(secondsSinceOpen));
        return new ConsentWindow(vm, live: false);
    }

    private static ConsentRequest SampleRequest(string name) => new(name, Fp1, "482 913", false, null);

    private static HostSessionsViewModel Sessions(params SessionInfo[] infos)
    {
        var s = new HostSessionsViewModel(_ => { }, () => { });
        foreach (var i in infos) s.Add(i);
        return s;
    }

    private static HostSessionsViewModel TwoSessions() => Sessions(
        SampleSession(control: true),
        new SessionInfo("s2", "Mehmet Kaya", Fp2, "907 112", new Permissions(View: true, Control: false, Clipboard: true),
            DateTimeOffset.Now.AddMinutes(-3).AddSeconds(-41)));

    private static SessionInfo SampleSession(bool control) =>
        new("s1", "Ali Yılmaz — X Bilişim", Fp1, "482 913",
            new Permissions(View: true, Control: control, Clipboard: false, FileTransfer: control),
            DateTimeOffset.Now.AddMinutes(-12).AddSeconds(-4));

    private static IEnumerable<LanDeviceItem> SampleDevices() =>
    [
        new("482913075", new IPEndPoint(IPAddress.Parse("192.168.1.23"), 45000), "şimdi", false),
        new("907112563", new IPEndPoint(IPAddress.Parse("192.168.1.41"), 45000), "şimdi", false),
        new("221498307", new IPEndPoint(IPAddress.Parse("192.168.1.57"), 45001), "4 sn önce", false),
        new("613052884", new IPEndPoint(IPAddress.Parse("192.168.1.62"), 45000), "18 sn önce", true),
    ];

    /// <summary>S6-4: ad duyuran cihazlar; "DEPO-PC" iki cihazda (çakışma uyarısı).</summary>
    private static IEnumerable<LanDeviceItem> SampleNamedDevices() =>
    [
        new("482913075", new IPEndPoint(IPAddress.Parse("192.168.1.23"), 45000), "şimdi", false, "MUHASEBE-PC03"),
        new("907112563", new IPEndPoint(IPAddress.Parse("192.168.1.41"), 45000), "şimdi", false, "DEPO-PC", nameCollision: true),
        new("221498307", new IPEndPoint(IPAddress.Parse("192.168.1.57"), 45001), "4 sn önce", false, "DEPO-PC", nameCollision: true),
        new("613052884", new IPEndPoint(IPAddress.Parse("192.168.1.62"), 45000), "18 sn önce", true),
    ];

    private static IEnumerable<FoxiDesk.Core.Diagnostics.SessionRecord> SampleHistory()
    {
        var now = DateTimeOffset.Now;
        return
        [
            new(now.AddHours(-2), now.AddHours(-2).AddMinutes(18), FoxiDesk.Core.Diagnostics.SessionDirection.Outgoing, "482913075",
                "Ayşe Demir — Muhasebe", ["view", "control", "clipboard", "shortcuts", "sysinfo"], "closed"),
            new(now.AddDays(-1), now.AddDays(-1).AddMinutes(4), FoxiDesk.Core.Diagnostics.SessionDirection.Incoming, "3f9a0c11d2e4b6a8",
                "Ali Yılmaz — X Bilişim", ["view"], "closed"),
            new(now.AddDays(-3), now.AddDays(-3).AddMinutes(52), FoxiDesk.Core.Diagnostics.SessionDirection.Outgoing, "907112563",
                "", ["view", "control", "file", "restart"], "restart"),
        ];
    }

    private static IEnumerable<RecentItem> SampleRecent()
    {
        var now = DateTimeOffset.Now;
        return
        [
            new(new RecentDevice { Id = "482913075", Name = "Ayşe Demir — Muhasebe", Lan = true, LastUsed = now.AddHours(-1) }, now),
            new(new RecentDevice { Id = "907112563", Name = "Mehmet Kaya", LastUsed = now.AddDays(-1) }, now),
            new(new RecentDevice { Id = "221498307", Name = "", LastUsed = now.AddDays(-5) }, now),
        ];
    }

    // ───────────────────────────── Çizim ─────────────────────────────

    private static void Render(Window w, string dir, string name)
    {
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -30000;
        w.Top = -30000;
        Log("      show");
        w.Show();
        Log("      shown");
        try
        {
            Pump();
            if (w.Content is not FrameworkElement root) throw new InvalidOperationException("Pencere içeriği yok.");
            root.UpdateLayout();
            Pump();
            var width = root.ActualWidth;
            var height = root.ActualHeight;
            if (width < 1 || height < 1) throw new InvalidOperationException($"Boyut 0 ({width}×{height}).");
            foreach (var scale in new[] { 1, 2 })
            {
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale),
                    96 * scale, 96 * scale, PixelFormats.Pbgra32);
                var bg = new DrawingVisual();
                using (var dc = bg.RenderOpen())
                {
                    // Bant: alt köşeler pencere bölgesiyle kırpılır; görüntüde masaüstü yerine Brush.Bg görünür.
                    var brush = w is not SessionBannerWindow && w.Background is SolidColorBrush { Color.A: > 0 } b ? b : (Brush)Application.Current.Resources["Brush.Bg"];
                    dc.DrawRectangle(brush, null, new Rect(0, 0, width, height));
                }
                rtb.Render(bg);
                Log($"      render {scale}x");
                rtb.Render(root);
                if (scale == 1) Layout(name, root, rtb);
                if (!_writePngs) break;
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var f = File.Create(Path.Combine(dir, scale == 1 ? $"{name}.png" : $"{name}@2x.png"));
                enc.Save(f);
            }
        }
        finally
        {
            if (w is SessionBannerWindow banner) banner.CloseBanner();
            else if (w is Views.Chat.HostChatWindow chat) chat.CloseForGood();
            else if (w is Viewer.FileManager.FileManagerWindow fm) fm.ForceClose(); // kuyruk doluyken "iptal edilsin mi?" kutusu açılmasın
            else w.Close();
            Pump();
        }
    }

    /// <summary>Düzen öz denetimi (S3-11): bulgular layout-*.txt'ye; okuma hatası çizimi bozmaz.</summary>
    private static void Layout(string name, FrameworkElement root, RenderTargetBitmap rtb)
    {
        try
        {
            var issues = LayoutReport.Analyze(root, rtb);
            LayoutReport.Write(_layout!, name, issues);
            foreach (var i in issues.Distinct())
                LayoutTotals[i.Kind] = LayoutTotals.TryGetValue(i.Kind, out var n) ? n + 1 : 1;
        }
        catch (Exception e)
        {
            Log($"LAYOUT-ERROR {name}: {e.GetType().Name}: {e.Message}");
        }
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }
}
