using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S5-4: çoklu bağlantı — bant listesi, onay paneli uyarısı, ayar, viewer oturum listesi.</summary>
public class MultiSessionUiTests
{
    private const string Fp1 = "32f7ff1c9a0b4e5d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a39281706f5e4d3b051";
    private const string Fp2 = "32f7ff1c9a0b4e5d1111aaaa4e3d2c1b0a9f8e7d6c5b4a39281706f5e4d3c9e2";

    private static SessionInfo Info(string id, string name, string fp, bool control) =>
        new(id, name, fp, "482 913", new Permissions(true, control, false), DateTimeOffset.Now.AddMinutes(-2));

    [WindowsFact]
    public void Sessions_list_tracks_each_viewer_and_routes_disconnects()
    {
        var cut = new List<string>();
        var all = 0;
        var s = new HostSessionsViewModel(cut.Add, () => all++);
        Assert.Equal(0, s.Count);
        Assert.Null(s.MoreText);

        var a = s.Add(Info("s1", "Ali", Fp1, control: true));
        Assert.False(s.Multiple);
        Assert.Equal("Ali bağlı", s.Summary);
        Assert.Same(a, s.First);

        var b = s.Add(Info("s2", "Veli", Fp2, control: false));
        Assert.True(s.Multiple);
        Assert.Equal("2 kişi bağlı", s.Summary);
        Assert.Equal("ve 1 kişi daha bağlı", s.MoreText);
        Assert.Same(a, s.Add(Info("s1", "Ali", Fp1, control: true))); // aynı oturum iki kez eklenmez
        Assert.Equal(2, s.Count);

        // Her satırın düğmesi yalnızca kendi oturumunu keser.
        b.DisconnectCommand!.Execute(null);
        Assert.Equal(["s2"], cut);
        a.DisconnectCommand!.Execute(null);
        Assert.Equal(["s2", "s1"], cut);
        s.DisconnectAllCommand.Execute(null);
        Assert.Equal(1, all);

        Assert.True(s.Remove("s1"));
        Assert.False(s.Remove("s1"));
        Assert.Same(b, s.First);
        Assert.False(s.Multiple);
        Assert.Equal("Veli bağlı", s.Summary);
    }

    [WindowsFact]
    public void Session_row_shows_id_derived_from_verified_key_and_verb()
    {
        var vm = new SessionViewModel(Info("s1", "Ali", Fp1, control: false));
        var expected = UiText.FormatId(LanId.FromSpkiSha256(Convert.FromHexString(Fp1)));
        Assert.Equal(expected, vm.PeerId);
        Assert.True(vm.HasPeerId);
        Assert.Equal("görüntülüyor", vm.Verb);
        var bad = new SessionViewModel(Info("s2", "Ali", "zz", control: true));
        Assert.False(bad.HasPeerId);
        Assert.Equal("kontrol ediyor", bad.Verb);
    }

    [WindowsFact]
    public void Consent_panel_says_when_someone_is_already_connected()
    {
        var req = new ConsentRequest("Mehmet", Fp2, "111 222", false, null);
        var alone = new ConsentViewModel(req, DateTime.UtcNow);
        Assert.Null(alone.AlreadyConnectedText);
        var second = new ConsentViewModel(req, DateTime.UtcNow) { AlreadyConnected = "Ali bağlı" };
        Assert.Contains("Ali bağlı", second.AlreadyConnectedText);
        // Önceki onay devralınmaz: izinler yine kapalı başlar, Kabul et yine 1,5 sn pasif.
        Assert.False(second.AllowControl);
        Assert.False(second.AcceptEnabled);
        Assert.True(second.ViewOnly);
    }

    [WindowsFact]
    public void Max_viewers_setting_is_clamped_dirty_and_applied()
    {
        var src = new AppSettings { ConnectionMode = ConnectionMode.Lan };
        Assert.Equal(HostAgent.DefaultMaxSessions, src.MaxViewers);
        var vm = new SettingsViewModel(src, null);
        Assert.False(vm.IsDirty);
        vm.MaxViewers = 9;
        Assert.Equal(HostAgent.MaxSessionsLimit, vm.MaxViewers);
        Assert.True(vm.IsDirty);
        vm.MaxViewers = 0;
        Assert.Equal(1, vm.MaxViewers);
        vm.Revert();
        Assert.Equal(2, vm.MaxViewers);
        Assert.False(vm.IsDirty);
        vm.MaxViewers = 3;
        Assert.True(vm.TryApply(src));
        Assert.Equal(3, src.MaxViewers);
    }

    [WindowsFact]
    public void Viewer_session_list_shows_switcher_only_with_two_or_more()
    {
        var list = ViewerSessions.List;
        int before = list.Count;
        var a = ViewerSessions.AddSample("Ayşe", "482 913 075");
        Assert.Equal(before + 1, list.Count);
        var b = ViewerSessions.AddSample("907 112 563", "bağlı");
        Assert.True(list.Multiple);
        Assert.Contains($"({list.Count})", list.Tip);
        list.Remove(a);
        list.Remove(b);
        Assert.Equal(before, list.Count);
        Assert.Equal(before > 1, list.Multiple);
    }

    [WindowsFact]
    public void Main_window_disconnect_label_becomes_disconnect_all_with_more_sessions()
    {
        var vm = new MainViewModel();
        Assert.Equal("Bağlantıyı kes", vm.DisconnectLabel);
        vm.MoreSessionsText = "ve 1 kişi daha bağlı";
        Assert.Equal("Hepsini kes", vm.DisconnectLabel);
    }
}
