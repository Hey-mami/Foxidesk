using System.Net;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views;
using FoxiDesk.Desktop.Views.Logic;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S6-3/S6-4 arayüz mantığı: "Windows hesabımla bağlan", ad ile bağlanma, ad çakışması, doğrulanmış kullanıcı.</summary>
public class DomainUiTests
{
    [WindowsFact]
    public void Domain_method_never_reads_the_password()
    {
        var vm = new MainViewModel();
        int reads = 0;
        vm.UnattendedPasswordSource = () => { reads++; return "gizli"; };
        vm.UnattendedConnect = true;
        Assert.True(vm.PasswordConnect);
        Assert.Equal("gizli", vm.TakeUnattendedPassword());
        vm.PasswordConnect = false;
        Assert.True(vm.DomainConnect);
        Assert.Null(vm.TakeUnattendedPassword());
        Assert.Equal(1, reads);
        vm.DomainConnect = false;
        Assert.True(vm.PasswordConnect);
    }

    [WindowsTheory]
    [InlineData("MUHASEBE-PC03", true, "MUHASEBE-PC03")]
    [InlineData("  pc03.corp.example ", true, "pc03.corp.example")]
    [InlineData("MUHASEBE-PC03", false, "03")]
    public void Paste_keeps_computer_names_only_on_lan(string input, bool allowIp, string expected) =>
        Assert.Equal(expected, IdInputLogic.CleanPaste(input, allowIp));

    [WindowsFact]
    public void Names_are_not_grouped_like_ids()
    {
        Assert.Null(IdInputLogic.Reformat("PC123456", 8));
        Assert.Null(IdInputLogic.Reformat("pc-123456", 9));
    }

    [WindowsFact]
    public void Device_list_shows_name_next_to_id_and_flags_collisions()
    {
        var now = DateTimeOffset.UtcNow;
        LanDevice Dev(string id, string? name, int last) =>
            new(id, new IPEndPoint(IPAddress.Parse("192.168.1." + last), 45000), now) { Name = name };
        var list = LanDeviceList.Build(
        [
            Dev("111111111", "MUHASEBE-PC03", 10), Dev("222222222", "DEPO-PC", 11), Dev("333333333", "depo-pc", 12), Dev("444444444", null, 13),
        ], now);
        Assert.Equal("MUHASEBE-PC03 · 111 111 111", list[0].Title);
        Assert.False(list[0].NameCollision);
        Assert.True(list[1].NameCollision);
        Assert.True(list[2].NameCollision);
        Assert.Equal("444 444 444", list[3].Title);
        Assert.False(list[3].NameCollision);
    }

    [WindowsFact]
    public void Banner_prefers_verified_domain_user_over_declared_name()
    {
        var info = new SessionInfo("s1", "Sahte Ad", new string('a', 64), "123 456", new Permissions(true, true, false), DateTimeOffset.Now)
        {
            Unattended = true,
            DomainUser = "CORP\\ali",
        };
        Assert.Equal("CORP\\ali", new SessionViewModel(info).PeerName);
        Assert.Equal("Sahte Ad", new SessionViewModel(info with { DomainUser = null }).PeerName);
    }

    [WindowsFact]
    public void Viewer_texts_cover_domain_and_name_codes()
    {
        Assert.Contains("Windows hesabıyla", ViewerText.EndTitle("domain_denied"), StringComparison.Ordinal);
        Assert.Contains("Kerberos", ViewerText.EndReason("domain_auth_failed"), StringComparison.Ordinal);
        Assert.Contains("bilet", ViewerText.EndReason("domain_spn_mismatch"), StringComparison.Ordinal);
        Assert.Equal("Güvenlik uyarısı", ViewerText.EndTitle("domain_spn_mismatch"));
        Assert.Equal("Windows hesabıyla doğrulanıyor: pc03.corp.example", ViewerText.DomainAuthInProgress("pc03.corp.example"));
        Assert.Equal("Ad bulunamadı", ViewerText.ErrorTitle("lan_name_not_found", lan: true));
        Assert.Contains("DNS", ViewerText.LanMessage(LanErrorCodes.NameNotFound), StringComparison.Ordinal);
    }
}
