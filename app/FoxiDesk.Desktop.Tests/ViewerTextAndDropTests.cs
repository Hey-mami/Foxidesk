using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Tests;

public class ViewerTextAndDropTests
{
    [Theory]
    [InlineData("482913075", "482 913 075")]
    [InlineData("482 913-075", "482 913 075")]
    [InlineData("192.168.1.23", "192.168.1.23")]
    [InlineData("", "— — —")]
    public void FormatTarget(string input, string expected) => Assert.Equal(expected, ViewerText.FormatTarget(input));

    [Fact]
    public void PeerName_EmptyOrQuestionMarkIsNull()
    {
        Assert.Null(ViewerText.PeerNameOrNull("?"));
        Assert.Null(ViewerText.PeerNameOrNull("  "));
        Assert.Equal("Ayşe", ViewerText.PeerNameOrNull(" Ayşe "));
    }

    [Fact]
    public void LanMessages_DoNotMentionRelay()
    {
        foreach (var code in new[] { "unreachable", "timeout", "io", "bad_request" })
            Assert.DoesNotContain("Relay", ViewerText.LanMessage(code), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ViewerText.RelayMessage("tls"), ViewerText.LanMessage("tls"));
        Assert.Equal("Bağlantı hatası (xyz).", ViewerText.RelayMessage("xyz"));
    }

    [Fact]
    public void FileMessages_MatchWinForms()
    {
        Assert.Equal("Dosya gönderildi: a.txt (karşı tarafın İndirilenler klasörüne)", ViewerText.FileMessage(null, "a.txt"));
        Assert.Equal("Bağlantı koptu; dosya gönderilemedi.", ViewerText.FileMessage(FileTransferReasons.ConnectionLost, "a"));
        Assert.True(ViewerText.FileRetryable(FileTransferReasons.Io));
        Assert.False(ViewerText.FileRetryable(FileTransferReasons.Rejected));
    }

    [Fact]
    public void FormatBytes_UsesTurkishDecimals()
    {
        Assert.Equal("512 B", ViewerText.FormatBytes(512));
        Assert.Equal("27,7 MB", ViewerText.FormatBytes(29_045_555));
        Assert.Equal("~20 sn", ViewerText.FormatEta(19.2));
        Assert.Equal("", ViewerText.FormatEta(double.NaN));
    }

    private static FileDropVerdict Check(string[]? paths, bool canSend = true, bool sending = false, bool dir = false, long size = 100) =>
        FileDropCheck.Evaluate(paths, canSend, sending, "Ayşe", _ => dir, _ => size);

    [Fact]
    public void Drop_SingleFile_Ok()
    {
        var v = Check([System.IO.Path.Combine("x", "rapor.xlsx")], size: 29_045_555);
        Assert.True(v.Ok);
        Assert.Equal("Bırakın — rapor.xlsx gönderilecek", v.Title);
        Assert.Contains("27,7 MB", v.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Drop_Rejections()
    {
        Assert.Contains("dosya izni vermedi", Check([@"C:\a"], canSend: false).Detail, StringComparison.Ordinal);
        Assert.Equal(ViewerText.FileMulti, Check([@"C:\a", @"C:\b"]).Detail);
        Assert.Equal(ViewerText.FileFolder, Check([@"C:\dir"], dir: true).Detail);
        Assert.Equal(ViewerText.FileMessage(FileTransferReasons.Busy, ""), Check([@"C:\a"], sending: true).Detail);
        Assert.Equal(ViewerText.FileMessage(FileTransferReasons.TooLarge, ""), Check([@"C:\a"], size: ViewerText.MaxFileBytes + 1).Detail);
        Assert.False(Check(null).Ok);
        Assert.True(Check([@"C:\a"], size: ViewerText.MaxFileBytes).Ok);
    }
}
