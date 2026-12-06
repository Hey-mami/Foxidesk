using System.IO;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer.FileManager;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S5-2: dosya yöneticisi görünüm modeli (sahte uzak taraf + geçici klasörler), onay ve oturum kartı.</summary>
public sealed class FileManagerViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fd-fm-" + Guid.NewGuid().ToString("N"));

    public FileManagerViewModelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task<(FileManagerViewModel Vm, SampleRemoteFiles Remote)> OpenAsync(bool read = true, bool write = true)
    {
        var remote = new SampleRemoteFiles(read, write);
        var vm = new FileManagerViewModel(remote, _dir);
        await vm.InitializeAsync();
        return (vm, remote);
    }

    [WindowsFact]
    public async Task Browses_remote_roots_and_folders_but_never_opens_links_or_files()
    {
        var (vm, _) = await OpenAsync();
        Assert.Equal(_dir, vm.Local.Path);
        Assert.Equal(["Belgeler", "Masaüstü", "Yerel Disk (C:)"], vm.Remote.Rows.Select(r => r.Display).Order(StringComparer.Ordinal).ToArray());
        await vm.OpenRowAsync(vm.Remote.Rows.First(r => r.Name == "desktop"), remote: true);
        Assert.Equal("desktop", vm.Remote.Path);
        Assert.True(vm.Remote.CanGoUp);
        Assert.Equal("Faturalar", vm.Remote.Rows[0].Name); // klasörler önce

        var link = vm.Remote.Rows.Single(r => r.IsLink);
        await vm.OpenRowAsync(link, remote: true);
        Assert.Equal("desktop", vm.Remote.Path); // bağlantı izlenmez

        var file = vm.Remote.Rows.First(r => !r.IsDirectory);
        await vm.OpenRowAsync(file, remote: true);
        Assert.Equal("desktop", vm.Remote.Path); // dosya açılmaz

        await vm.UpRemoteAsync();
        Assert.Equal("", vm.Remote.Path);
    }

    [WindowsFact]
    public async Task Without_read_permission_remote_pane_explains_and_downloads_are_ignored()
    {
        var (vm, remote) = await OpenAsync(read: false);
        Assert.False(vm.CanDownload);
        Assert.Empty(vm.Remote.Rows);
        Assert.Contains("Dosya alabilir", vm.Remote.Message, StringComparison.Ordinal);
        Assert.Empty(remote.ListCalls); // izin yokken listeleme hiç istenmez
        vm.EnqueueDownloads([new FileRow { Name = "a.txt", Display = "a.txt", Path = "desktop/a.txt" }]);
        Assert.Empty(vm.Queue);
    }

    [WindowsFact]
    public async Task Host_turning_permission_off_clears_remote_pane()
    {
        var (vm, remote) = await OpenAsync();
        Assert.NotEmpty(vm.Remote.Rows);
        remote.SetPermissions(read: false, write: true);
        Assert.False(vm.CanDownload);
        Assert.Empty(vm.Remote.Rows);
        Assert.NotNull(vm.Remote.Message);
    }

    [WindowsFact]
    public async Task Downloads_file_into_local_folder_without_overwriting()
    {
        var (vm, _) = await OpenAsync();
        await vm.OpenRemoteAsync("documents");
        var row = vm.Remote.Rows.Single(r => r.Name == "notlar.txt");
        vm.EnqueueDownloads([row]);
        await vm.WhenIdle;
        vm.EnqueueDownloads([row]);
        await vm.WhenIdle;
        Assert.All(vm.Queue, i => Assert.Equal(TransferState.Done, i.State));
        Assert.True(File.Exists(Path.Combine(_dir, "notlar.txt")));
        Assert.True(File.Exists(Path.Combine(_dir, "notlar (1).txt")));
        Assert.Contains(vm.Local.Rows, r => r.Name == "notlar (1).txt"); // yerel bölme yenilendi
    }

    [WindowsFact]
    public async Task Downloads_whole_folder_recursively_into_a_new_folder_and_skips_links()
    {
        var (vm, _) = await OpenAsync();
        await vm.OpenRemoteAsync("desktop");
        var folder = vm.Remote.Rows.Single(r => r.Name == "Faturalar");
        var link = vm.Remote.Rows.Single(r => r.IsLink);
        vm.EnqueueDownloads([folder, link]);
        Assert.Single(vm.Queue); // bağlantı kuyruğa girmez
        await vm.WhenIdle;
        vm.EnqueueDownloads([folder]);
        await vm.WhenIdle;

        Assert.All(vm.Queue, i => Assert.Equal(TransferState.Done, i.State));
        Assert.True(File.Exists(Path.Combine(_dir, "Faturalar", "Ocak.pdf")));
        Assert.True(File.Exists(Path.Combine(_dir, "Faturalar", "Şubat.pdf")));
        Assert.True(File.Exists(Path.Combine(_dir, "Faturalar", "Eski", "2025.zip")));
        Assert.True(File.Exists(Path.Combine(_dir, "Faturalar (1)", "Eski", "2025.zip"))); // ikinci indirme ayrı klasöre
        Assert.Equal("3 dosya indirildi", vm.Queue[0].Status);
    }

    [WindowsTheory]
    [InlineData(RemoteFileReasons.NoPermission)]
    [InlineData(RemoteFileReasons.ConnectionLost)]
    public async Task Folder_download_failing_while_scanning_fails_item_and_queue_continues(string reason)
    {
        // S6-0: klasör taranırken izin kalkarsa/bağlantı koparsa öğe "Running"de takılmaz, kuyruk sürer.
        var (vm, remote) = await OpenAsync();
        await vm.OpenRemoteAsync("desktop");
        var folder = vm.Remote.Rows.Single(r => r.Name == "Faturalar");
        await vm.OpenRemoteAsync("documents");
        var file = vm.Remote.Rows.Single(r => r.Name == "notlar.txt");
        remote.ListFault = p => p.StartsWith("desktop/Faturalar", StringComparison.Ordinal) ? new RemoteFileException(reason) : null;
        vm.EnqueueDownloads([folder]);
        vm.EnqueueDownloads([file]);
        await vm.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TransferState.Failed, vm.Queue[0].State);
        Assert.Equal(ViewerText.RemoteFileMessage(reason), vm.Queue[0].Status);
        Assert.Equal(TransferState.Done, vm.Queue[1].State);
        Assert.False(vm.HasActiveTransfers);
    }

    [WindowsFact]
    public async Task Unexpected_error_fails_only_that_item_and_runner_keeps_going()
    {
        var (vm, remote) = await OpenAsync();
        await vm.OpenRemoteAsync("documents");
        var row = vm.Remote.Rows.Single();
        int calls = 0;
        remote.DownloadFault = _ => Interlocked.Increment(ref calls) == 1 ? new InvalidOperationException("beklenmeyen") : null;
        vm.EnqueueDownloads([row, row]);
        await vm.WhenIdle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TransferState.Failed, vm.Queue[0].State);
        Assert.Equal(TransferState.Done, vm.Queue[1].State);
        Assert.False(vm.HasActiveTransfers);
    }

    [WindowsFact]
    public async Task Uploads_folder_tree_with_relative_remote_folders_and_skips_hidden()
    {
        var src = Path.Combine(_dir, "Proje");
        Directory.CreateDirectory(Path.Combine(src, "alt"));
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        File.WriteAllText(Path.Combine(src, "alt", "b.txt"), "b");
        var hidden = Path.Combine(src, "gizli.txt");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var single = Path.Combine(_dir, "tek.txt");
        File.WriteAllText(single, "t");

        var (vm, remote) = await OpenAsync();
        vm.EnqueueUploads([src, single, Path.Combine(_dir, "yok.txt")]);
        Assert.Equal(2, vm.Queue.Count); // var olmayan yol atlanır
        await vm.WhenIdle;

        Assert.All(vm.Queue, i => Assert.Equal(TransferState.Done, i.State));
        Assert.Contains((Path.Combine(src, "a.txt"), (string?)"Proje"), remote.Uploaded);
        Assert.Contains((Path.Combine(src, "alt", "b.txt"), (string?)"Proje/alt"), remote.Uploaded);
        Assert.Contains((single, (string?)null), remote.Uploaded);
        Assert.DoesNotContain(remote.Uploaded, u => u.Path == hidden);
    }

    [WindowsFact]
    public async Task Without_write_permission_uploads_are_ignored()
    {
        var f = Path.Combine(_dir, "x.txt");
        File.WriteAllText(f, "x");
        var (vm, _) = await OpenAsync(write: false);
        Assert.False(vm.CanUpload);
        Assert.Contains("gönderme izni vermedi", vm.RemoteNote, StringComparison.Ordinal);
        vm.EnqueueUploads([f]);
        Assert.Empty(vm.Queue);
    }

    [WindowsFact]
    public async Task Cancel_stops_running_and_waiting_items()
    {
        var (vm, remote) = await OpenAsync();
        remote.Hang = true;
        await vm.OpenRemoteAsync("documents");
        var row = vm.Remote.Rows.Single();
        vm.EnqueueDownloads([row, row]);
        Assert.Equal(TransferState.Running, vm.Queue[0].State);
        Assert.True(vm.HasActiveTransfers);
        vm.CancelAll();
        await vm.WhenIdle;
        Assert.All(vm.Queue, i => Assert.Equal(TransferState.Cancelled, i.State));
        Assert.False(File.Exists(Path.Combine(_dir, "notlar.txt")));
        vm.ClearFinishedCommand.Execute(null);
        Assert.Empty(vm.Queue);
    }

    [WindowsFact]
    public async Task Disconnect_cancels_and_disables_both_directions()
    {
        var (vm, remote) = await OpenAsync();
        remote.Hang = true;
        await vm.OpenRemoteAsync("documents");
        vm.EnqueueDownloads([vm.Remote.Rows.Single()]);
        vm.OnDisconnected();
        await vm.WhenIdle;
        Assert.Equal(TransferState.Cancelled, vm.Queue[0].State);
        Assert.False(vm.CanDownload);
        Assert.False(vm.CanUpload);
        Assert.Empty(vm.Remote.Rows);
    }

    [WindowsFact]
    public void Local_walk_respects_depth_limit()
    {
        var src = Path.Combine(_dir, "K");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "iyi.txt"), "1");
        var deep = src;
        for (int i = 0; i < FileManagerViewModel.MaxFolderDepth + 2; i++)
            deep = Directory.CreateDirectory(Path.Combine(deep, "d")).FullName;
        File.WriteAllText(Path.Combine(deep, "derin.txt"), "2");
        var (files, skipped) = FileManagerViewModel.WalkLocal(src, "K");
        Assert.Contains(files, f => f.Path.EndsWith("iyi.txt", StringComparison.Ordinal) && f.RemoteFolder == "K");
        Assert.DoesNotContain(files, f => f.Path.EndsWith("derin.txt", StringComparison.Ordinal)); // derinlik sınırı
        Assert.True(skipped >= 1);
    }

    [WindowsFact]
    public void Consent_file_read_is_off_by_default_and_only_when_offered()
    {
        var opened = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var vm = new ConsentViewModel(new ConsentRequest("Ali", new string('a', 64), "482 913", false, null, OfferFileRead: true), opened);
        Assert.True(vm.OfferFileRead);
        Assert.False(vm.AllowFileRead);
        ConsentResult? result = null;
        vm.Decided += (r, _) => result = r;
        vm.AllowFileRead = true;
        vm.Tick(opened.AddSeconds(2));
        vm.AcceptCommand.Execute(null);
        Assert.True(result!.Permissions.FileRead);

        var plain = new ConsentViewModel(new ConsentRequest("Ali", new string('a', 64), "482 913", false, null), opened);
        Assert.False(plain.OfferFileRead);
        plain.AllowFileRead = true;
        Assert.False(plain.AllowFileRead); // platform desteklemiyorsa açılamaz
    }

    [WindowsFact]
    public void Session_card_shows_transfer_and_forwards_toggle_requests()
    {
        var s = new SessionViewModel(new SessionInfo("s1", "Ali", new string('a', 64), "482 913",
            new Permissions(true, true, false, false, FileRead: false), DateTimeOffset.UtcNow));
        Assert.False(s.FileRead);
        bool? requested = null;
        s.FileReadRequested += on => requested = on;
        s.FileRead = true;
        Assert.True(requested);
        Assert.False(s.FileRead); // Core onaylayana dek değişmez
        s.ApplyFileRead(true);
        Assert.True(s.FileRead);

        s.OnFileActivity(new FileActivity(FileDirection.ToViewer, FileActivityState.Progress, "rapor.pdf", 200, 50, null));
        Assert.True(s.IsTransferring);
        Assert.Equal("Dosya gönderiliyor: rapor.pdf · %25", s.TransferText);
        var cancelled = false;
        s.CancelTransferRequested += () => cancelled = true;
        s.CancelTransferCommand.Execute(null);
        Assert.True(cancelled);
        s.OnFileActivity(new FileActivity(FileDirection.ToViewer, FileActivityState.Finished, "rapor.pdf", 200, 200, null));
        Assert.False(s.IsTransferring);
    }
}
