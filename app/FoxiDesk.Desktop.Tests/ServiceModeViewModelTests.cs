using System.IO;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Service;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S4-2: onay panelindeki izin listesi seçeneği, katılımsız erişim yönetici penceresi kuralları, Ayarlar özeti.</summary>
public sealed class ServiceModeViewModelTests
{
    private static readonly DateTime Opened = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static ConsentViewModel Consent(bool offer) =>
        new(new ConsentRequest("Ali", new string('a', 64), "482 913", false, null, offer), Opened);

    [WindowsFact]
    public void Allowlist_option_is_unchecked_by_default_and_only_offered_in_service_mode()
    {
        var vm = Consent(offer: true);
        Assert.True(vm.OfferUnattended);
        Assert.False(vm.AllowUnattended);
        ConsentResult? result = null;
        vm.Decided += (r, _) => result = r;
        vm.Tick(Opened.AddSeconds(2));
        vm.AcceptCommand.Execute(null);
        Assert.True(result!.Accepted);
        Assert.False(result.AllowUnattended);

        var plain = Consent(offer: false);
        plain.AllowUnattended = true; // seçenek sunulmadıysa işaretlenemez
        Assert.False(plain.AllowUnattended);
    }

    [WindowsFact]
    public void Allowlist_opt_in_is_reported_only_with_accept()
    {
        var vm = Consent(offer: true);
        vm.AllowUnattended = true;
        ConsentResult? result = null;
        vm.Decided += (r, _) => result = r;
        vm.RejectCommand.Execute(null);
        Assert.False(result!.Accepted);
        Assert.False(result.AllowUnattended);

        var ok = Consent(offer: true);
        ok.AllowUnattended = true;
        ok.Decided += (r, _) => result = r;
        ok.Tick(Opened.AddSeconds(2));
        ok.AcceptCommand.Execute(null);
        Assert.True(result!.AllowUnattended);
    }

    [WindowsFact]
    public void Admin_view_model_enforces_password_and_both_factors()
    {
        string dir = Directory.CreateTempSubdirectory("foxiadm").FullName;
        try
        {
            var store = new ServiceConfigStore(Path.Combine(dir, "service.json"));
            var vm = new UnattendedAdminViewModel(store);
            Assert.False(vm.Enabled); // varsayılan kapalı

            vm.Enabled = true;
            Assert.NotNull(vm.Save("", ""));                         // şifre yok
            Assert.NotNull(vm.Save("kisa", "kisa"));                 // < 12
            Assert.NotNull(vm.Save("uzun-sifre-1234", "farkli-1234")); // eşleşmiyor
            Assert.NotNull(vm.Save("uzun-sifre-1234", "uzun-sifre-1234")); // izinli cihaz yok
            Assert.False(store.Read().Unattended.Enabled);

            vm.NewFingerprint = "zz";
            vm.AddCommand.Execute(null);
            Assert.NotNull(vm.Error);
            vm.NewFingerprint = new string('B', 64);
            vm.NewName = "Teknisyen";
            vm.AddCommand.Execute(null);
            Assert.Single(vm.Devices);

            Assert.Null(vm.Save("uzun-sifre-1234", "uzun-sifre-1234"));
            var c = store.Read();
            Assert.True(c.Unattended.Enabled);
            Assert.Equal(600_000, c.Unattended.Password!.Iterations);
            Assert.Equal(new string('b', 64), Assert.Single(c.Unattended.AllowedDevices).Spki);
            Assert.DoesNotContain("uzun-sifre-1234", File.ReadAllText(store.FilePath), StringComparison.Ordinal);

            // Şifre ayarlıyken boş bırakmak şifreyi değiştirmez; kapatmak serbest.
            vm.Enabled = false;
            Assert.Null(vm.Save("", ""));
            Assert.False(store.Read().Unattended.Enabled);
            Assert.NotNull(store.Read().Unattended.Password);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [WindowsFact]
    public void Settings_summary_reflects_service_state()
    {
        var notInstalled = UnattendedSettingsSummary.Build(null, installed: false);
        Assert.True(notInstalled.CanInstall);
        Assert.False(notInstalled.CanManage);

        var off = UnattendedSettingsSummary.Build(new ServiceStatus { Updated = DateTimeOffset.UtcNow }, installed: true);
        Assert.Equal("Katılımsız erişim kapalı", off.Title);
        Assert.True(off.CanManage);

        var s = new ServiceStatus { Updated = DateTimeOffset.UtcNow, UnattendedEnabled = true, PasswordSet = true };
        s.AllowedDevices.Add(new AllowedDeviceStatus { Spki = new string('a', 64), Name = "Ali" });
        var on = UnattendedSettingsSummary.Build(s, installed: true);
        Assert.Equal("Katılımsız erişim AÇIK", on.Title);
        Assert.Single(on.Devices);
    }
}
