using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S5-3: oturum araçları arayüzü — kısayollar, sistem tuşu süzgeci, sistem bilgisi, geçmiş, Uyandır.</summary>
public class SessionToolsUiTests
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

    private static void Pump(TimeSpan time)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < time)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    // ── Kısayollar ───────────────────────────────────────────────────────────
    [WindowsFact]
    public void Shortcut_catalog_has_required_items()
    {
        var ids = RemoteShortcuts.All.Select(s => s.Id).ToArray();
        Assert.Equal(["cad", "win", "alttab", "ctrlesc", "taskmgr", "lock", "run", "explorer", "desktop", "prtsc"], ids);
        Assert.Equal(ShortcutKind.SecureAttention, RemoteShortcuts.Find("cad")!.Kind);
        Assert.Equal(ShortcutKind.Lock, RemoteShortcuts.Find("lock")!.Kind);
        Assert.Null(RemoteShortcuts.Find("nope"));
    }

    [WindowsFact]
    public void Shortcut_sequence_presses_in_order_and_releases_in_reverse()
    {
        var seq = RemoteShortcuts.Find("taskmgr")!.Sequence().ToArray();
        Assert.Equal(
        [
            (RemoteShortcuts.Ctrl, false, false), (RemoteShortcuts.Shift, false, false), (RemoteShortcuts.Esc, false, false),
            (RemoteShortcuts.Esc, true, false), (RemoteShortcuts.Shift, true, false), (RemoteShortcuts.Ctrl, true, false),
        ], seq);
        var win = RemoteShortcuts.Find("run")!.Sequence().First();
        Assert.Equal((RemoteShortcuts.Win, false, true), win); // Win extended
    }

    // ── Sistem tuşu süzgeci ──────────────────────────────────────────────────
    [WindowsFact]
    public void Filter_captures_system_combos_only_when_active()
    {
        var f = new SystemKeyFilter { CaptureModifiers = false };
        Assert.False(f.Process(0x41, up: false, active: true));                 // 'A' normal yoldan
        Assert.False(f.Process(0x41, up: true, active: true));
        Assert.True(f.Process(SystemKeyFilter.VkLWin, up: false, active: true)); // Win
        Assert.True(f.Process(0x52, up: false, active: true));                  // Win+R → R da
        Assert.True(f.Process(0x52, up: true, active: true));
        Assert.True(f.Process(SystemKeyFilter.VkLWin, up: true, active: true));
        Assert.False(f.HasCaptured);

        Assert.False(f.Process(SystemKeyFilter.VkTab, up: false, active: true)); // Alt yokken Tab yerel
        f.Process(SystemKeyFilter.VkTab, up: true, active: true);
        Assert.False(f.Process(SystemKeyFilter.VkLMenu, up: false, active: true)); // metin modunda Alt alınmaz
        Assert.True(f.Process(SystemKeyFilter.VkTab, up: false, active: true));    // Alt+Tab
        Assert.True(f.Process(SystemKeyFilter.VkTab, up: true, active: false));    // basılışı alındıysa bırakılış da
        f.Process(SystemKeyFilter.VkLMenu, up: true, active: true);

        Assert.False(f.Process(SystemKeyFilter.VkLWin, up: false, active: false)); // kapalıyken hiçbir şey
    }

    [WindowsFact]
    public void Filter_takes_modifiers_in_physical_mode_and_reports_stuck_keys()
    {
        var f = new SystemKeyFilter { CaptureModifiers = true };
        Assert.True(f.Process(SystemKeyFilter.VkLControl, up: false, active: true));
        Assert.True(f.Process(SystemKeyFilter.VkEscape, up: false, active: true)); // Ctrl+Esc
        Assert.True(f.Process(SystemKeyFilter.VkEscape, up: false, active: false)); // otomatik tekrar
        var stuck = f.TakeCaptured();
        Assert.Equal(2, stuck.Count);
        Assert.False(f.HasCaptured);
        Assert.False(f.Process(SystemKeyFilter.VkEscape, up: true, active: true)); // artık bizim değil
    }

    [WindowsFact]
    public void Filter_takes_print_screen_alone()
    {
        var f = new SystemKeyFilter();
        Assert.True(f.Process(SystemKeyFilter.VkSnapshot, up: false, active: true));
        Assert.True(f.Process(SystemKeyFilter.VkSnapshot, up: true, active: true));
    }

    // ── Biçimleme ────────────────────────────────────────────────────────────
    [WindowsFact]
    public void System_info_rows_and_copy_text()
    {
        var info = SystemInfoText.Sample();
        var rows = SystemInfoText.Rows(info);
        Assert.Contains(rows, r => r.Label == "Bilgisayar adı" && r.Value == "MUHASEBE-PC");
        Assert.Contains(rows, r => r.Label == "İşlemci" && r.Value.EndsWith("(10 çekirdek)", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Label == @"Disk C:\" && r.Value.Contains("boş", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Label == "Ekran 1" && r.Value == "1920×1080 · birincil");
        Assert.Contains(rows, r => r.Label == "Açık kalma süresi" && r.Value == "3 gün 4 sa");
        var text = SystemInfoText.PlainText(info, "Ayşe");
        Assert.StartsWith("Sistem bilgisi — Ayşe\r\n", text, StringComparison.Ordinal);
        Assert.Contains("IP adresleri: 192.168.1.20", text, StringComparison.Ordinal);
        var empty = info with { UserName = null, Displays = [], Disks = [], IpAddresses = [], Uptime = TimeSpan.Zero };
        Assert.Contains(SystemInfoText.Rows(empty), r => r.Label == "Oturumdaki kullanıcı" && r.Value == "—");
    }

    [WindowsTheory]
    [InlineData(0, "0 kbit/sn")]
    [InlineData(-5, "0 kbit/sn")]
    [InlineData(640_000, "640 kbit/sn")]
    [InlineData(2_400_000, "2,4 Mbit/sn")]
    public void Bitrate_text(double bps, string expected) => Assert.Equal(expected, ViewerViewModel.FormatBitrate(bps));

    [WindowsFact]
    public void Restart_reasons_have_friendly_text()
    {
        foreach (var r in new[] { "rejected", "timeout", "no_permission", "unavailable", "busy", "connection_lost", "error", "x" })
            Assert.False(string.IsNullOrWhiteSpace(ViewerViewModel.RestartReasonText(r)));
        Assert.Equal("Karşı taraf kabul etmedi.", ViewerViewModel.RestartReasonText("rejected"));
    }

    // ── Görünüm modeli (örnek kip, ağ yok) ───────────────────────────────────
    [WindowsFact]
    public void Tools_follow_permissions_and_host_capabilities() => RunSta(() =>
    {
        var vm = ViewerWindow.CreateSample("connected").ViewModel;
        Assert.True(vm.CanUseShortcuts);
        Assert.True(vm.CanSendShortcut("win"));
        Assert.True(vm.CanSendShortcut("lock"));
        Assert.False(vm.CanSendShortcut("cad")); // örnek oturum SAS desteklemiyor
        Assert.True(vm.CanRestart);
        Assert.True(vm.CanSystemInfo);
        Assert.True(vm.CanScreenshot);
        Assert.False(vm.CaptureSystemKeys); // varsayılan KAPALI
        Assert.Equal("Dengeli", vm.PresetText);

        var viewOnly = ViewerWindow.CreateSample("viewonly").ViewModel;
        Assert.False(viewOnly.CanUseShortcuts);
        Assert.False(viewOnly.CanSendShortcut("win"));
        Assert.False(viewOnly.CanRestart);
        Assert.False(viewOnly.SystemKeyCaptureActive);
        Assert.True(viewOnly.CanSetQuality);
    });

    [WindowsFact]
    public void Screenshot_file_name_is_safe() => RunSta(() =>
    {
        var vm = ViewerWindow.CreateSample("connected").ViewModel;
        var name = vm.ScreenshotFileName(new DateTime(2026, 12, 4, 9, 5, 7));
        Assert.Matches(@"^[A-Za-z0-9]+-482913075-20261204-090507\.png$", name);
    });

    [WindowsFact]
    public void Tool_windows_render() => RunSta(() =>
    {
        var w = ViewerWindow.CreateSample("connected");
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -20000;
        w.Top = -20000;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Show();
        w.OpenToolsMenuForSample();
        Pump(TimeSpan.FromMilliseconds(200));
        Assert.True(w.ViewModel.CaptureSystemKeys);
        w.Close();

        var info = new SystemInfoWindow(SystemInfoText.Sample(), "Ayşe Demir") { Left = -20000, Top = -20000, ShowActivated = false };
        info.WindowStartupLocation = WindowStartupLocation.Manual;
        info.Show();
        Pump(TimeSpan.FromMilliseconds(100));
        var rtb = new RenderTargetBitmap((int)info.ActualWidth, (int)info.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(info);
        info.Close();
    });

    // ── Geçmiş ve Uyandır ────────────────────────────────────────────────────
    [WindowsFact]
    public void History_items_format_metadata()
    {
        var r = new SessionRecord(DateTimeOffset.Now.AddMinutes(-75), DateTimeOffset.Now, SessionDirection.Incoming, "ab", "",
            [SessionFeatures.View, SessionFeatures.Control], "closed");
        var item = new SessionHistoryItem(r);
        Assert.True(item.Incoming);
        Assert.Equal("Adını paylaşmayan biri", item.Title);
        Assert.Equal("1 sa 15 dk", item.DurationText);
        Assert.Equal("ekran, kontrol", item.FeaturesText);
        Assert.Equal("42 sn", SessionHistoryItem.FormatDuration(TimeSpan.FromSeconds(42)));

        var vm = new MainViewModel();
        Assert.False(vm.HasHistory);
        vm.SetHistory([r, r]);
        Assert.True(vm.HasHistory);
        Assert.Equal(2, vm.History.Count);
        Assert.Equal("Oturum geçmişi", (vm.Page = MainPage.History) == MainPage.History ? vm.PageTitle : "");
    }

    [WindowsFact]
    public void Recent_device_keeps_valid_mac_for_wake()
    {
        var s = new AppSettings();
        s.TouchRecent("482913075", "Ayşe", lan: true, "192.168.1.20");
        Assert.False(new RecentItem(s.RecentDevices[0], DateTimeOffset.Now).CanWake);
        Assert.False(s.SetRecentMac("482913075", lan: true, "not-a-mac"));
        Assert.False(s.SetRecentMac("482913075", lan: true, "01-00-5E-00-00-01")); // çoklu yayın
        Assert.True(s.SetRecentMac("482913075", lan: true, "00:1a:2b:3c:4d:5e"));
        Assert.False(s.SetRecentMac("482913075", lan: true, "00-1A-2B-3C-4D-5E")); // değişmedi
        Assert.Equal("00-1A-2B-3C-4D-5E", s.RecentDevices[0].Mac);
        s.TouchRecent("482913075", "Ayşe", lan: true, "");
        Assert.Equal("00-1A-2B-3C-4D-5E", s.RecentDevices[0].Mac); // yeniden bağlanınca korunur
        Assert.True(new RecentItem(s.RecentDevices[0], DateTimeOffset.Now).CanWake);
        Assert.False(s.SetRecentMac("999999999", lan: true, "00-1A-2B-3C-4D-5E")); // kayıtsız cihaz
    }

    [WindowsFact]
    public void Host_history_records_permissions_as_features()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fd-hh-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SessionHistoryStore(Path.Combine(dir, "h.jsonl"));
            var h = new HostSessionHistory(store);
            h.Started(new FoxiDesk.Core.Net.SessionInfo("s1", "Teknisyen", new string('a', 64), "123 456",
                new Permissions(true, true, false, true), DateTimeOffset.Now) { Unattended = true });
            h.Ended(null, "closed");
            h.Ended(null, "closed");
            var r = Assert.Single(store.ReadAll());
            Assert.Equal(SessionDirection.Incoming, r.Direction);
            Assert.Equal(16, r.PeerId.Length);
            Assert.Equal([SessionFeatures.View, SessionFeatures.Control, SessionFeatures.File, SessionFeatures.Unattended], r.Features);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (DirectoryNotFoundException) { }
        }
    }
}
