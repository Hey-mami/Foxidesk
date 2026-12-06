using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Tests;

public class CredentialTextTests
{
    [Fact]
    public void Composes_user_tab_password_enter()
    {
        Assert.Equal("FIRMA\\ali\tGizli!1\n", CredentialText.Compose("FIRMA\\ali", "Gizli!1", pressEnter: true));
        Assert.Equal("ali@firma.local\tGizli!1", CredentialText.Compose("ali@firma.local", "Gizli!1", pressEnter: false));
    }

    [Fact]
    public void Password_only_when_user_empty()
    {
        Assert.Equal("Şifre123\n", CredentialText.Compose("", "Şifre123", pressEnter: true));
        Assert.Null(CredentialText.Compose(null, "", pressEnter: true));
    }

    [Fact]
    public void Control_characters_are_stripped_so_fields_cannot_press_keys()
    {
        Assert.Equal("ali\tab\n", CredentialText.Compose("al\ri", "a\nb\t", pressEnter: true));
    }

    [Fact]
    public void Rejects_overlong_input()
    {
        Assert.Null(CredentialText.Compose(new string('a', 300), new string('b', 300), pressEnter: true));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("ali", true)]
    [InlineData("FIRMA\\ali", true)]
    [InlineData("ali@firma.local", true)]
    [InlineData("\\ali", false)]
    [InlineData("FIRMA\\", false)]
    [InlineData("A\\B\\C", false)]
    [InlineData("@firma", false)]
    public void Validates_user_name_shape(string user, bool ok) => Assert.Equal(ok, CredentialText.LooksValidUser(user));
}
