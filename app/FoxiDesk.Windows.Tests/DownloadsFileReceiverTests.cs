using FoxiDesk.Core;
using FoxiDesk.Tests.TestSupport;
using FoxiDesk.Windows.Files;

namespace FoxiDesk.Windows.Tests;

/// <summary>S3-2: İndirilenler alıcısı — .part → yeniden adlandırma, üzerine yazmama, Mark-of-the-Web (Zone.Identifier ADS).</summary>
public sealed class DownloadsFileReceiverTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "foxidl-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private static string Hash => new('0', 64);

    private static string Write(DownloadsFileReceiver r, string name, byte[] data)
    {
        using var sink = r.Begin(name, data.Length, Hash);
        sink.Data.Write(data);
        return sink.Commit();
    }

    [WindowsFact]
    public void Commit_writes_file_with_mark_of_the_web_and_no_leftovers()
    {
        var r = new DownloadsFileReceiver(_dir);
        (string, string)? saved = null;
        r.FileSaved += (n, f) => saved = (n, f);
        byte[] data = [1, 2, 3, 4, 5];

        Assert.Equal("rapor.pdf", Write(r, "rapor.pdf", data));

        string path = Path.Combine(_dir, "rapor.pdf");
        Assert.Equal(data, File.ReadAllBytes(path));
        Assert.Equal(DownloadsFileReceiver.ZoneIdentifier, File.ReadAllText(path + ":Zone.Identifier"));
        Assert.Contains("ZoneId=3", File.ReadAllText(path + ":Zone.Identifier"), StringComparison.Ordinal);
        Assert.Equal(("rapor.pdf", Path.GetFullPath(_dir)), saved);
        Assert.Equal(["rapor.pdf"], Directory.GetFiles(_dir).Select(Path.GetFileName));
        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
    }

    [WindowsFact]
    public void Folder_upload_writes_into_safe_subfolders_and_refuses_junctions()
    {
        var r = new DownloadsFileReceiver(_dir);
        using (var sink = r.Begin("x.txt", ["Proje", "alt"], 1, Hash))
        {
            sink.Data.Write([7]);
            Assert.Equal("x.txt", sink.Commit());
        }
        Assert.Equal([7], File.ReadAllBytes(Path.Combine(_dir, "Proje", "alt", "x.txt")));
        Assert.Throws<IOException>(() => r.Begin("x.txt", [".."], 1, Hash));
        // Junction: hedef klasörün dışına yazılmaz.
        string outside = Directory.CreateDirectory(_dir + "-out").FullName;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_dir, "link"), outside);
            Assert.Throws<IOException>(() => r.Begin("x.txt", ["link"], 1, Hash));
        }
        catch (UnauthorizedAccessException) { /* sembolik bağlantı yetkisi yok: atla */ }
        catch (IOException) { /* sembolik bağlantı yetkisi yok: atla */ }
        finally { Directory.Delete(outside, true); }
    }

    [WindowsFact]
    public void File_roots_exclude_app_data_and_have_safe_ids()
    {
        var roots = new WindowsFileRoots();
        var list = roots.GetRoots();
        Assert.NotEmpty(list);
        Assert.All(list, r => Assert.DoesNotContain(':', r.Id));
        Assert.Equal(list.Count, list.Select(r => r.Id).Distinct().Count());
        Assert.Contains(roots.ExcludedPaths, p => p.EndsWith(Brand.ProductName, StringComparison.Ordinal));
    }

    [WindowsFact]
    public void Existing_files_are_never_overwritten()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "eski");
        var r = new DownloadsFileReceiver(_dir);

        Assert.Equal("a (1).txt", Write(r, "a.txt", [1]));
        Assert.Equal("a (2).txt", Write(r, "a.txt", [2]));
        Assert.Equal("eski", File.ReadAllText(Path.Combine(_dir, "a.txt")));
        Assert.Equal([2], File.ReadAllBytes(Path.Combine(_dir, "a (2).txt")));
        Assert.Equal(DownloadsFileReceiver.ZoneIdentifier, File.ReadAllText(Path.Combine(_dir, "a (2).txt") + ":Zone.Identifier"));
    }

    [WindowsFact]
    public async Task End_to_end_transfer_lands_in_folder_with_mark_of_the_web()
    {
        var perms = new FoxiDesk.Core.Platform.Permissions(true, false, false, FileTransfer: true);
        await using var h = await Harness.StartAsync(FakeConsent.Accept(perms));
        h.Platform.FilesOverride = new DownloadsFileReceiver(_dir);
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);

        string src = Path.Combine(Path.GetTempPath(), "foxisrc-" + Guid.NewGuid().ToString("N") + ".bin");
        var data = new byte[3 * 1024 * 1024 + 17];
        Random.Shared.NextBytes(data);
        await File.WriteAllBytesAsync(src, data);
        try
        {
            var r = await v.SendFileAsync(src, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(r.Ok, r.Reason);
            string dst = Path.Combine(_dir, Path.GetFileName(src));
            Assert.Equal(data, await File.ReadAllBytesAsync(dst));
            Assert.Equal(DownloadsFileReceiver.ZoneIdentifier, await File.ReadAllTextAsync(dst + ":Zone.Identifier"));
            Assert.Single(Directory.GetFiles(_dir)); // .part kalmadı
        }
        finally
        {
            File.Delete(src);
        }
    }

    [WindowsFact]
    public void Abort_removes_partial_file()
    {
        var r = new DownloadsFileReceiver(_dir);
        var sink = r.Begin("yarim.bin", 100, Hash);
        sink.Data.Write(new byte[50]);
        Assert.Single(Directory.GetFiles(_dir));
        sink.Abort();
        sink.Dispose();
        Assert.Empty(Directory.GetFiles(_dir));

        using (var s2 = r.Begin("dispose.bin", 10, Hash))
            s2.Data.Write(new byte[5]); // Commit yok → Dispose siler
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [WindowsTheory]
    [InlineData(@"..\evil.dll")]
    [InlineData(@"C:\Windows\evil.dll")]
    [InlineData("a:b")]
    [InlineData("..")]
    public void Path_names_are_refused_even_if_core_is_bypassed(string name) =>
        Assert.Throws<IOException>(() => new DownloadsFileReceiver(_dir).Begin(name, 1, Hash));

    [WindowsFact]
    public void Default_folder_is_downloads_product_subfolder()
    {
        var r = new DownloadsFileReceiver();
        string folder = r.Folder;
        Assert.Equal(Brand.ProductName, Path.GetFileName(folder));
        Assert.True(Directory.Exists(Path.GetDirectoryName(folder)), "İndirilenler klasörü yok: " + folder);
    }

    [Fact]
    public void Numbered_names()
    {
        Assert.Equal("a (1).txt", DownloadsFileReceiver.Numbered("a.txt", 1));
        Assert.Equal("a.tar (3).gz", DownloadsFileReceiver.Numbered("a.tar.gz", 3));
        Assert.Equal("README (2)", DownloadsFileReceiver.Numbered("README", 2));
        Assert.Equal(".gitignore (1)", DownloadsFileReceiver.Numbered(".gitignore", 1));
    }
}
