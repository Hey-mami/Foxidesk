using System.IO;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Policy;
using FoxiDesk.Core.Service;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S6-2: Grup İlkesi ile kilitli ayarlar — arayüz gösterir, kullanıcı ayarını ezmez, değişikliğe izin vermez.</summary>
public sealed class ManagedSettingsTests
{
    private static HostPolicy Policy(params (string Name, int Value)[] values)
    {
        var src = new MemoryPolicySource();
        foreach (var (n, v) in values)
            src.Set(n, v);
        return HostPolicy.Read(src);
    }

    [WindowsFact]
    public void Unmanaged_settings_page_shows_no_policy_card_and_is_editable()
    {
        var vm = new SettingsViewModel(new AppSettings { ConnectionMode = ConnectionMode.Lan }, null);
        Assert.False(vm.IsManaged);
        Assert.False(vm.MaxViewersLocked);
        Assert.True(vm.MaxViewersEditable);
        Assert.Empty(vm.PolicyLines);
    }

    [WindowsFact]
    public void Max_viewers_policy_is_shown_locked_and_never_written_to_user_settings()
    {
        var src = new AppSettings { ConnectionMode = ConnectionMode.Lan, MaxViewers = 3 };
        var vm = new SettingsViewModel(src, null, Policy((PolicyNames.MaxViewers, 1)));
        Assert.True(vm.IsManaged);
        Assert.True(vm.MaxViewersLocked);
        Assert.False(vm.MaxViewersEditable);
        Assert.Equal(1, vm.MaxViewers);           // ilke değeri gösterilir
        Assert.Equal("Bu ayar kurumunuz tarafından yönetiliyor.", vm.ManagedNote);
        Assert.Contains("Aynı anda en fazla kişi: 1", vm.PolicyLines);

        vm.MaxViewers = 4;                         // kilitli: yok sayılır
        Assert.Equal(1, vm.MaxViewers);
        Assert.False(vm.IsDirty);

        vm.DisplayName = "Ayşe";                   // başka bir ayar kaydedilir
        Assert.True(vm.TryApply(src));
        Assert.Equal(3, src.MaxViewers);           // kullanıcının kendi seçimi korunur (ilke kalkınca geri gelir)
        Assert.Equal("Ayşe", src.DisplayName);
    }

    [WindowsFact]
    public void Unattended_summary_and_admin_window_are_locked_when_policy_forbids()
    {
        var policy = Policy((PolicyNames.AllowUnattended, 0));
        var running = new ServiceStatus { UnattendedEnabled = true, PasswordSet = true, SasAvailable = true };
        var summary = UnattendedSettingsSummary.Build(running, installed: true, policy);
        Assert.False(summary.Enabled);
        Assert.Contains("kurumunuz tarafından", summary.Title, StringComparison.Ordinal);
        Assert.Empty(summary.Devices);
        // İlke yokken eski davranış.
        Assert.True(UnattendedSettingsSummary.Build(running, installed: true).Enabled);

        string dir = Directory.CreateTempSubdirectory("foxipol").FullName;
        try
        {
            var store = new ServiceConfigStore(Path.Combine(dir, "service.json"));
            var vm = new UnattendedAdminViewModel(store, Policy((PolicyNames.AllowUnattended, 0), (PolicyNames.AllowRemoteRestart, 0)));
            Assert.True(vm.EnableLocked);
            Assert.False(vm.EnableEditable);
            Assert.True(vm.RestartLocked);
            vm.NewFingerprint = new string('B', 64);
            vm.AddCommand.Execute(null);
            vm.Enabled = true;
            Assert.Equal(vm.PolicyNote, vm.Save("uzun-sifre-1234", "uzun-sifre-1234"));
            Assert.False(store.Read().Unattended.Enabled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [WindowsFact]
    public void Policy_forbidding_unattended_still_allows_turning_off_removing_devices_and_clearing_password()
    {
        string dir = Directory.CreateTempSubdirectory("foxipol").FullName;
        try
        {
            var store = new ServiceConfigStore(Path.Combine(dir, "service.json"));
            store.Update(c =>
            {
                c.Unattended.Enabled = true;
                c.Unattended.Password = UnattendedAccess.HashPassword("uzun-sifre-1234");
                c.Unattended.AllowedDevices = [new AllowedDevice { Spki = new string('a', 64), Name = "A" }, new AllowedDevice { Spki = new string('b', 64), Name = "B" }];
            });
            var vm = new UnattendedAdminViewModel(store, Policy((PolicyNames.AllowUnattended, 0)));
            Assert.True(vm.EnableLocked);
            Assert.True(vm.EnableEditable);           // işaretli: kapatılabilir
            vm.RemoveCommand.Execute(vm.Devices[0]);
            Assert.Null(vm.Save("", ""));             // açık kalan eski ayar + cihaz çıkarma: AÇMA değil, kaydedilir
            Assert.Single(store.Read().Unattended.AllowedDevices);

            vm.Enabled = false;
            Assert.False(vm.EnableEditable);          // kapatıldı: yeniden açılamaz
            Assert.Null(vm.Save("", ""));
            Assert.False(store.Read().Unattended.Enabled);

            vm.ClearPasswordCommand.Execute(null);
            Assert.False(vm.PasswordSet);
            Assert.Null(store.Read().Unattended.Password);

            vm.Enabled = true;                        // kapalı → açık: reddedilir
            Assert.Equal(vm.PolicyNote, vm.Save("uzun-sifre-1234", "uzun-sifre-1234"));
            Assert.False(store.Read().Unattended.Enabled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [WindowsFact]
    public void Consent_hides_file_send_option_when_policy_forbids()
    {
        var opened = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
        var req = new ConsentRequest("Ali", new string('a', 64), "482 913", false, null, OfferFileRead: false, OfferFileTransfer: false);
        var vm = new ConsentViewModel(req, opened);
        Assert.False(vm.OfferFiles);
        vm.AllowFiles = true;
        Assert.False(vm.AllowFiles);
        ConsentResult? result = null;
        vm.Decided += (r, _) => result = r;
        vm.Tick(opened.AddSeconds(2));
        vm.AcceptCommand.Execute(null);
        Assert.False(result!.Permissions.FileTransfer);

        var normal = new ConsentViewModel(new ConsentRequest("Ali", new string('a', 64), "482 913", false, null), opened);
        Assert.True(normal.OfferFiles); // varsayılan: sunulur (kullanıcı yine kendisi işaretler)
    }

    [WindowsFact]
    public void Managed_host_state_has_clear_text()
    {
        var vm = new MainViewModel { HostState = HostState.Managed };
        Assert.Equal("Gelen bağlantılar kapalı", vm.PillText);
        Assert.Contains("kurumunuz", vm.HostSentence, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.IdDim);
    }
}
