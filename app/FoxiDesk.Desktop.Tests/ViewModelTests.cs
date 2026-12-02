using System.Net;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views;
using FoxiDesk.Desktop.Views.Controls;
using FoxiDesk.Desktop.Views.Logic;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S3-12: "Ortak ağ" ipucu — ağ profili → ipucu görünürlüğü (Network List Manager çağrılmaz).</summary>
public class PublicNetworkHintTests
{
    public static TheoryData<NetworkCategory[]?, bool> Cases => new()
    {
        { new[] { NetworkCategory.Public }, true },
        { new[] { NetworkCategory.Private }, false },
        { new[] { NetworkCategory.DomainAuthenticated }, false },
        // Biri Özel/Etki alanı: keşif o ağda çalışır (ör. kablolu Özel + VPN Ortak).
        { new[] { NetworkCategory.Public, NetworkCategory.Private }, false },
        { new[] { NetworkCategory.Public, NetworkCategory.DomainAuthenticated }, false },
        { new[] { NetworkCategory.Public, NetworkCategory.Public }, true },
        { Array.Empty<NetworkCategory>(), false },
        // Profil okunamadı (COM hatası): ipucu gizli.
        { null, false },
    };

    [WindowsTheory]
    [MemberData(nameof(Cases))]
    public void Hint_follows_connected_network_categories_in_lan_mode(NetworkCategory[]? categories, bool expected) =>
        Assert.Equal(expected, PublicNetworkHint.ShouldShow(lanMode: true, hasNetwork: true, categories));

    [WindowsFact]
    public void Hint_hidden_in_relay_mode_and_without_network()
    {
        NetworkCategory[] pub = [NetworkCategory.Public];
        Assert.False(PublicNetworkHint.ShouldShow(lanMode: false, hasNetwork: true, pub));
        Assert.False(PublicNetworkHint.ShouldShow(lanMode: true, hasNetwork: false, pub));
    }

    [WindowsFact]
    public void Hint_text_matches_design()
    {
        Assert.Equal("Bu ağ 'Ortak' olarak işaretli. Diğer bilgisayarlar sizi bulamayabilir. Ev veya iş ağıysa Windows'ta 'Özel' yapın.",
            PublicNetworkHint.Text);
        Assert.Equal(PublicNetworkHint.Text, new MainViewModel().PublicNetworkHintText);
    }
}

/// <summary>
/// S3-11: WPF görünüm modellerinin ve saf mantığın testleri (dispatcher'sız). Yalnızca Windows'ta derlenen/çalışan derleme
/// (net10.0-windows) olduğu için <see cref="WindowsFactAttribute"/> kullanılır.
/// </summary>
public class IdInputLogicTests
{
    [WindowsTheory]
    [InlineData("482-913-075", false, "482913075")]
    [InlineData("482.913.075", false, "482913075")]
    [InlineData("  482 913 075  ", false, "482913075")]
    [InlineData("482 913 075", false, "482913075")]
    [InlineData("482-913-075", true, "482913075")]
    [InlineData("192.168.1.20", true, "192.168.1.20")]
    [InlineData("192.168.1.20:45000", true, "192.168.1.20:45000")]
    [InlineData("ID: 482 913 075", false, "482913075")]
    public void CleanPaste_strips_separators_and_keeps_ipv4(string input, bool allowIp, string expected) =>
        Assert.Equal(expected, IdInputLogic.CleanPaste(input, allowIp));

    [WindowsFact]
    public void Reformat_groups_3_3_3_and_keeps_caret_after_same_digit()
    {
        Assert.Equal(("482 913", 7), IdInputLogic.Reformat("482913", 6));
        Assert.Equal(("482 913 075", 11), IdInputLogic.Reformat("482913075", 9));
        // "482 913" içinde 3. haneden sonra "5" yazıldı: "4825 913" → "482 591 3", imleç 5'in arkasında.
        Assert.Equal(("482 591 3", 5), IdInputLogic.Reformat("4825 913", 4));
        // Fazla hane kesilmez (doğrulama satır içi hata verir).
        Assert.Equal(("482 913 075 1", 13), IdInputLogic.Reformat("4829130751", 10));
    }

    [WindowsFact]
    public void Reformat_leaves_formatted_text_and_ipv4_alone()
    {
        Assert.Null(IdInputLogic.Reformat("482 913", 7));
        Assert.Null(IdInputLogic.Reformat("192.168.1.2", 3));
        Assert.Null(IdInputLogic.Reformat("10.0.0.1:45000", 5));
        Assert.Null(IdInputLogic.Reformat("", 0));
    }

    [WindowsFact]
    public void UiText_id_helpers()
    {
        Assert.Equal("482 913 075", UiText.FormatId("482913075"));
        Assert.Equal("— — —", UiText.FormatId(null));
        Assert.Equal("482913075", UiText.ParseId("482 913 075"));
        Assert.Equal("482913075", UiText.ParseId("482-913-075"));
        Assert.Null(UiText.ParseId("48291307"));
        Assert.Null(UiText.ParseId("4829130751"));
    }
}

public class LanDeviceListTests
{
    private static LanDevice Dev(string id, int lastOctet, DateTimeOffset seen) =>
        new(id, new IPEndPoint(IPAddress.Parse($"192.168.1.{lastOctet}"), LanHostOptions.DefaultPort), seen);

    [WindowsFact]
    public void Build_fades_after_8s_expires_after_30s_sorts_by_id_and_hides_own_id()
    {
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var list = LanDeviceList.Build(
        [
            Dev("907112563", 41, now.AddSeconds(-2)),
            Dev("221498307", 57, now.AddSeconds(-10)),
            Dev("613052884", 62, now.AddSeconds(-31)),
            Dev("482913075", 23, now),
        ], now, ownId: "482913075");

        Assert.Equal(new[] { "221498307", "907112563" }, list.Select(d => d.Id));
        Assert.True(list[0].Stale);
        Assert.Equal("10 sn önce", list[0].Ago);
        Assert.False(list[1].Stale);
        Assert.Equal("şimdi", list[1].Ago);
        Assert.Equal("192.168.1.41", list[1].Address); // varsayılan port yazılmaz
        Assert.Equal("907 112 563", list[1].IdText);
    }

    [WindowsFact]
    public void Build_shows_non_default_port()
    {
        var now = DateTimeOffset.UtcNow;
        var d = new LanDevice("221498307", new IPEndPoint(IPAddress.Parse("192.168.1.57"), 45001), now);
        Assert.Equal("192.168.1.57:45001", LanDeviceList.Build([d], now).Single().Address);
    }

    [WindowsFact]
    public void SetDevices_keeps_selection_by_id_across_refreshes()
    {
        var vm = new MainViewModel();
        var now = DateTimeOffset.UtcNow;
        vm.SetDevices(LanDeviceList.Build([Dev("111111111", 2, now), Dev("222222222", 3, now)], now));
        vm.SelectedDevice = vm.Devices[1];
        Assert.Equal("Bu ağdaki cihazlar · 2", vm.DevicesHeader);

        // Her saniye yeni nesnelerle yenilenir: seçim ID ile korunur.
        vm.SetDevices(LanDeviceList.Build([Dev("111111111", 2, now), Dev("222222222", 3, now), Dev("333333333", 4, now)], now.AddSeconds(1)));
        Assert.NotNull(vm.SelectedDevice);
        Assert.Equal("222222222", vm.SelectedDevice!.Id);
        Assert.Same(vm.Devices[1], vm.SelectedDevice);

        // Cihaz listeden düşünce seçim temizlenir.
        vm.SetDevices(LanDeviceList.Build([Dev("111111111", 2, now)], now));
        Assert.Null(vm.SelectedDevice);
        Assert.True(vm.HasDevices);
        vm.SetDevices([]);
        Assert.False(vm.HasDevices);
    }
}

public class ConsentViewModelTests
{
    private static readonly DateTime Opened = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private static (ConsentViewModel Vm, List<(ConsentResult Result, bool Block)> Decisions) Make(string name = "Ali Yılmaz")
    {
        var vm = new ConsentViewModel(new ConsentRequest(name, new string('a', 64), "482 913", false, null), Opened);
        var decisions = new List<(ConsentResult, bool)>();
        vm.Decided += (r, b) => decisions.Add((r, b));
        return (vm, decisions);
    }

    [WindowsFact]
    public void Permissions_default_to_view_only()
    {
        var (vm, _) = Make();
        Assert.False(vm.AllowControl);
        Assert.False(vm.AllowClipboard);
        Assert.False(vm.AllowFiles);
        Assert.True(vm.ViewOnly);
        Assert.Equal("Kabul et (yalnızca izleme)", vm.AcceptLabel);
        vm.AllowControl = true;
        Assert.False(vm.ViewOnly);
        Assert.Equal("Kabul et (kontrol dahil)", vm.AcceptLabel);
    }

    [WindowsFact]
    public void Accept_is_disabled_for_the_first_1_5_seconds()
    {
        var (vm, decisions) = Make();
        vm.Tick(Opened);
        Assert.False(vm.AcceptEnabled);
        Assert.False(vm.AcceptCommand.CanExecute(null));
        vm.Tick(Opened.AddMilliseconds(1499));
        Assert.False(vm.AcceptEnabled);
        Assert.True(vm.ArmProgress is > 0.99 and < 1);
        vm.AcceptCommand.Execute(null); // komut dışından da korunur
        Assert.Empty(decisions);

        vm.Tick(Opened.AddMilliseconds(1500));
        Assert.True(vm.AcceptEnabled);
        Assert.Equal(1.0, vm.ArmProgress);
        vm.AllowControl = true;
        vm.AcceptCommand.Execute(null);
        var (result, block) = Assert.Single(decisions);
        Assert.True(result.Accepted);
        Assert.False(block);
        Assert.Equal(new Permissions(View: true, Control: true, Clipboard: false, FileTransfer: false), result.Permissions);
    }

    [WindowsFact]
    public void Reject_is_the_default_and_decides_once()
    {
        var (vm, decisions) = Make();
        vm.Tick(Opened.AddSeconds(5));
        vm.RejectCommand.Execute(null);
        vm.AcceptCommand.Execute(null);
        vm.RejectIfUndecided();
        var (result, block) = Assert.Single(decisions);
        Assert.False(result.Accepted);
        Assert.False(block);
        Assert.Equal(Permissions.None, result.Permissions);
        Assert.True(vm.IsDecided);
    }

    [WindowsFact]
    public void Auto_rejects_after_30_seconds()
    {
        var (vm, decisions) = Make();
        vm.Tick(Opened.AddSeconds(19.5));
        Assert.Equal(11, vm.SecondsLeft);
        Assert.False(vm.FinalSeconds);
        vm.Tick(Opened.AddSeconds(20));
        Assert.Equal(10, vm.SecondsLeft);
        Assert.True(vm.FinalSeconds);
        Assert.Equal("10 sn sonra otomatik reddedilecek", vm.CountdownText);
        vm.Tick(Opened.AddSeconds(29.9));
        Assert.Empty(decisions);
        vm.Tick(Opened.AddSeconds(30));
        var (result, _) = Assert.Single(decisions);
        Assert.False(result.Accepted);
        Assert.Equal(0, vm.SecondsLeft);
    }

    [WindowsFact]
    public void Block_rejects_and_flags_device()
    {
        var (vm, decisions) = Make();
        vm.BlockCommand.Execute(null);
        var (result, block) = Assert.Single(decisions);
        Assert.False(result.Accepted);
        Assert.True(block);
    }

    [WindowsFact]
    public void Anonymous_peer_title()
    {
        var (vm, _) = Make("?");
        Assert.False(vm.HasName);
        Assert.Equal("Adını belirtmeyen biri", vm.TitleName);
        Assert.Equal("", vm.Initial);
    }
}

public class ConsentRejectTrackerTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [WindowsFact]
    public void Three_consecutive_rejects_start_10_minute_cooldown()
    {
        var t = new ConsentRejectTracker();
        Assert.False(t.Record(false, T0));
        Assert.False(t.Record(false, T0.AddSeconds(10)));
        Assert.False(t.IsCoolingDown(T0.AddSeconds(10)));
        Assert.True(t.Record(false, T0.AddSeconds(20)));
        Assert.True(t.IsCoolingDown(T0.AddSeconds(21)));
        Assert.True(t.IsCoolingDown(T0.AddSeconds(20).AddMinutes(10).AddTicks(-1)));
        Assert.False(t.IsCoolingDown(T0.AddSeconds(20).AddMinutes(10)));
        Assert.Equal(T0.AddSeconds(20).AddMinutes(10), t.CooldownUntilUtc);
    }

    [WindowsFact]
    public void Accept_resets_the_counter()
    {
        var t = new ConsentRejectTracker();
        t.Record(false, T0);
        t.Record(false, T0);
        t.Record(true, T0);
        Assert.False(t.Record(false, T0));
        Assert.False(t.Record(false, T0));
        Assert.False(t.IsCoolingDown(T0));
        Assert.True(t.Record(false, T0));
    }
}

public class SettingsViewModelTests
{
    private sealed class FakeActions : IMainActions
    {
        public List<(ThemeChoice Theme, AccentChoice Accent)> Previews { get; } = [];
        public void CopyId() { }
        public void Disconnect() { }
        public void ShowConsent() { }
        public void RetryHost() { }
        public void Connect(string input) { }
        public void ConnectDevice(LanDeviceItem device) { }
        public void ConnectRecent(RecentItem item) { }
        public void RefreshDevices() { }
        public void DismissFirewallHint() { }
        public void ShowUpdateDetails() { }
        public void RemoveRecent(RecentItem item) { }
        public void RenameRecent(RecentItem item) { }
        public void CopyRecentId(RecentItem item) { }
        public void SaveSettings(SettingsViewModel settings) { }
        public void PreviewAppearance(ThemeChoice theme, AccentChoice accent) => Previews.Add((theme, accent));
        public void OpenLogFolder() { }
        public void OpenNetworkSettings() { }
        public void OpenNetworkStatus() { }
    }

    private static AppSettings Source() => new()
    {
        ConnectionMode = ConnectionMode.Lan,
        DisplayName = "Ayşe",
        Theme = ThemeChoice.Light,
        BlockedFingerprints = [new string('b', 64)],
    };

    [WindowsFact]
    public void Dirty_follows_difference_from_saved_values()
    {
        var vm = new SettingsViewModel(Source(), "192.168.1.23");
        Assert.False(vm.IsDirty);
        Assert.False(vm.SaveCommand.CanExecute(null));
        vm.DisplayName = "Ayşe Demir";
        Assert.True(vm.IsDirty);
        vm.DisplayName = "Ayşe"; // geri yazıldı: kaydedilecek bir şey yok
        Assert.False(vm.IsDirty);
        vm.KeyboardMode = KeyboardMode.Text;
        Assert.True(vm.IsDirty);
    }

    [WindowsFact]
    public void Revert_rolls_back_values_and_theme_preview()
    {
        var actions = new FakeActions();
        var src = Source();
        var vm = new SettingsViewModel(src, null) { Actions = actions };
        vm.Theme = ThemeChoice.Dark;
        vm.Mode = ConnectionMode.Relay;
        vm.RelayHost = "relay.firma.com.tr";
        vm.UnblockCommand.Execute(vm.Blocked[0]);
        Assert.False(vm.HasBlocked);
        Assert.True(vm.IsDirty);
        Assert.Equal((ThemeChoice.Dark, src.EffectiveAccent), actions.Previews[^1]);

        vm.Revert();
        Assert.False(vm.IsDirty);
        Assert.Equal(ThemeChoice.Light, vm.Theme);
        Assert.Equal(ConnectionMode.Lan, vm.Mode);
        Assert.Equal("", vm.RelayHost);
        Assert.True(vm.HasBlocked);
        Assert.Equal((ThemeChoice.Light, src.EffectiveAccent), actions.Previews[^1]); // önizleme de geri alındı
        Assert.Single(src.BlockedFingerprints); // kaynak hiç değişmedi
    }

    [WindowsFact]
    public void TryApply_validates_relay_inline_and_writes_trimmed_values()
    {
        var src = Source();
        var vm = new SettingsViewModel(src, null) { Section = SettingsSection.General };
        vm.Mode = ConnectionMode.Relay;
        vm.RelayHost = "";
        vm.RelayPin = "32f7";
        Assert.False(vm.TryApply(src));
        Assert.True(vm.ConnectionHasError);
        Assert.Equal(SettingsSection.Connection, vm.Section);
        Assert.Equal(ConnectionMode.Lan, src.Mode); // hatalıyken hiçbir şey yazılmaz

        vm.RelayHost = "192.168.1.10";
        vm.RelayPort = "8443";
        vm.RelayPin = new string('a', 64);
        vm.DisplayName = "  Ayşe Demir  ";
        Assert.True(vm.TryApply(src));
        Assert.False(vm.IsDirty);
        Assert.Equal(ConnectionMode.Relay, src.Mode);
        Assert.Equal("192.168.1.10", src.RelayHost);
        Assert.Equal("Ayşe Demir", src.DisplayName);
    }

    [WindowsFact]
    public void Update_url_must_be_https()
    {
        var src = Source();
        var vm = new SettingsViewModel(src, null) { UpdateUrl = "http://guncelleme.firma.com.tr" };
        Assert.False(vm.TryApply(src));
        Assert.Equal(SettingsSection.Updates, vm.Section);
        Assert.NotNull(vm.UpdateUrlError);
    }

    [WindowsFact]
    public void New_settings_default_to_lan_with_empty_name()
    {
        var s = new AppSettings();
        Assert.True(s.NeedsFirstRun);
        Assert.True(s.IsLanMode);
        Assert.Equal("", s.DisplayName); // W-6
        Assert.Equal(AppSettings.DefaultAccent, s.EffectiveAccent);
    }
}

public class MainViewModelTests
{
    [WindowsFact]
    public void No_network_state_is_a_calm_warning_with_dim_id()
    {
        var vm = new MainViewModel { HostState = HostState.NoNetwork };
        Assert.Equal(PillKind.Warning, vm.PillKind);
        Assert.Equal("Ağ bağlantısı yok", vm.PillText);
        Assert.True(vm.IdDim);
        Assert.Contains("Wi-Fi", vm.HostSentence, StringComparison.Ordinal);
        Assert.Equal("", vm.HostBadge);
    }

    [WindowsFact]
    public void Rename_command_reaches_actions()
    {
        RecentItem? renamed = null;
        var actions = new RenameSpy(r => renamed = r);
        var vm = new MainViewModel { Actions = actions };
        var item = new RecentItem(new RecentDevice { Id = "482913075", Name = "Ayşe" }, DateTimeOffset.Now);
        vm.RenameRecentCommand.Execute(item);
        Assert.Same(item, renamed);
    }

    [WindowsFact]
    public void Recent_item_prefers_label_then_reported_name_then_id()
    {
        var now = DateTimeOffset.Now;
        Assert.Equal("Muhasebe PC", new RecentItem(new RecentDevice { Id = "482913075", Name = "Ayşe", Label = "Muhasebe PC" }, now).Title);
        Assert.Equal("Ayşe", new RecentItem(new RecentDevice { Id = "482913075", Name = "Ayşe" }, now).Title);
        var anon = new RecentItem(new RecentDevice { Id = "482913075", Name = "?" }, now);
        Assert.Equal("482 913 075", anon.Title);
        Assert.False(anon.HasName);
        Assert.StartsWith("Ad paylaşılmadı", anon.Subtitle, StringComparison.Ordinal);
    }

    private sealed class RenameSpy(Action<RecentItem> onRename) : IMainActions
    {
        public void CopyId() { }
        public void Disconnect() { }
        public void ShowConsent() { }
        public void RetryHost() { }
        public void Connect(string input) { }
        public void ConnectDevice(LanDeviceItem device) { }
        public void ConnectRecent(RecentItem item) { }
        public void RefreshDevices() { }
        public void DismissFirewallHint() { }
        public void ShowUpdateDetails() { }
        public void RemoveRecent(RecentItem item) { }
        public void RenameRecent(RecentItem item) => onRename(item);
        public void CopyRecentId(RecentItem item) { }
        public void SaveSettings(SettingsViewModel settings) { }
        public void PreviewAppearance(ThemeChoice theme, AccentChoice accent) { }
        public void OpenLogFolder() { }
        public void OpenNetworkSettings() { }
        public void OpenNetworkStatus() { }
    }
}

public class RenameSheetTests
{
    [WindowsFact]
    public void Normalize_trims_collapses_whitespace_and_caps_length()
    {
        Assert.Equal("Muhasebe PC", RenameSheetViewModel.Normalize("  Muhasebe\t\n  PC  "));
        Assert.Equal("", RenameSheetViewModel.Normalize("   "));
        Assert.Equal(RenameSheetViewModel.MaxLength, RenameSheetViewModel.Normalize(new string('x', 200)).Length);
    }

    [WindowsFact]
    public void Save_returns_label_once_and_cancel_returns_null()
    {
        var results = new List<string?>();
        var vm = new RenameSheetViewModel("482 913 075", "", "Ayşe", results.Add) { Name = "  Muhasebe  " };
        vm.SaveCommand.Execute(null);
        vm.CancelCommand.Execute(null);
        Assert.Equal(new string?[] { "Muhasebe" }, results);

        var cancelled = new List<string?>();
        new RenameSheetViewModel("482 913 075", "Eski", "", cancelled.Add).CancelCommand.Execute(null);
        Assert.Equal(new string?[] { null }, cancelled);
    }

    [WindowsFact]
    public void Hint_mentions_reported_name_or_id()
    {
        Assert.Contains("Ayşe", new RenameSheetViewModel("1", "", "Ayşe", _ => { }).Hint, StringComparison.Ordinal);
        Assert.Equal("Boş bırakırsanız ID gösterilir.", new RenameSheetViewModel("1", "", "", _ => { }).Hint);
    }
}

/// <summary>Güvenlik bilgi kutusu (PLAN §5 kural 12, design.md §2/§4.10): onaylı metin birebir, gizlenemez, değiştirilemez.</summary>
public class SecurityNoticeTests
{
    private const string Approved =
        "Sizi arayıp bu programı açmanızı isteyen birini tanımıyorsanız bağlantıyı reddedin. Bankalar ve devlet kurumları böyle bir şey istemez.";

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
        Assert.True(t.Join(TimeSpan.FromSeconds(30)), "STA iş parçacığı zaman aşımı");
        error?.Throw();
    }

    [WindowsFact]
    public void Text_is_exactly_the_approved_text() => Assert.Equal(Approved, SecurityNotice.Text);

    [WindowsFact]
    public void Cannot_be_hidden_collapsed_faded_or_rewritten() => RunSta(() =>
    {
        var n = new SecurityNotice();
        Assert.Equal(Approved, n.Message);
        n.Visibility = Visibility.Collapsed;
        Assert.Equal(Visibility.Visible, n.Visibility);
        n.Visibility = Visibility.Hidden;
        Assert.Equal(Visibility.Visible, n.Visibility);
        n.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        Assert.Equal(Visibility.Visible, n.Visibility);
        n.Opacity = 0;
        Assert.Equal(1.0, n.Opacity);
        n.SetValue(SecurityNotice.MessageProperty, "Kabul edin.");
        Assert.Equal(Approved, n.Message);
        Assert.Equal("Güvenlik notu: " + Approved, System.Windows.Automation.AutomationProperties.GetName(n));
        Assert.Equal(System.Windows.Automation.AutomationLiveSetting.Assertive, System.Windows.Automation.AutomationProperties.GetLiveSetting(n));
    });

    [WindowsFact]
    public void Has_no_close_or_collapse_affordance()
    {
        // Kapatılamaz / açılır alana konamaz: denetim içerik almaz ve görünürlük ya da metin için genel bir ayarlayıcı sunmaz.
        var t = typeof(SecurityNotice);
        Assert.False(typeof(System.Windows.Controls.ContentControl).IsAssignableFrom(t));
        Assert.False(typeof(System.Windows.Controls.Primitives.ToggleButton).IsAssignableFrom(t));
        Assert.Null(t.GetProperty(nameof(SecurityNotice.Message))!.SetMethod);
        Assert.DoesNotContain(t.GetProperties(), p => p.Name is "IsExpanded" or "IsClosable" or "CanClose");
    }
}
