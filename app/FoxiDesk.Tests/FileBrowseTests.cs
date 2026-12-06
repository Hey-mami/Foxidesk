using System.Collections.Concurrent;
using System.Text;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>
/// S5-2 iki yönlü dosya yöneticisi: host → viewer göz atma/indirme ("Dosya alabilir" izni), klasör gönderimi,
/// yol saldırıları, izin, iptal ve sınırlar — sahte relay üzerinden gerçek iç TLS oturumuyla.
/// </summary>
public sealed class FileBrowseTests : IDisposable
{
    private static readonly Permissions Read = new(true, false, false, FileTransfer: false, FileRead: true);
    private static readonly Permissions ReadWrite = new(true, false, false, FileTransfer: true, FileRead: true);
    private static readonly Permissions NoRead = new(true, true, true, FileTransfer: true, FileRead: false);

    private readonly string _base = Directory.CreateTempSubdirectory("foxibrowse").FullName;
    private readonly string _share;   // kök "R"
    private readonly string _outside; // kökün dışı (gizli bilgi)
    private readonly string _dest;    // viewer'ın indirme klasörü

    public FileBrowseTests()
    {
        _share = Directory.CreateDirectory(Path.Combine(_base, "share")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_base, "outside")).FullName;
        _dest = Directory.CreateDirectory(Path.Combine(_base, "dest")).FullName;
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "gizli");
        Directory.CreateDirectory(Path.Combine(_share, "Belgeler", "Alt"));
        File.WriteAllText(Path.Combine(_share, "Belgeler", "rapor.txt"), "rapor içeriği");
        File.WriteAllText(Path.Combine(_share, "Belgeler", "Alt", "not.txt"), "not");
        var hidden = Path.Combine(_share, ".gizli.txt");
        File.WriteAllText(hidden, "gizli dosya"); // Unix'te nokta ile gizli; Windows'ta öznitelikle
        if (OperatingSystem.IsWindows()) File.SetAttributes(hidden, FileAttributes.Hidden);
        Directory.CreateDirectory(Path.Combine(_share, "uygulama-verisi"));
        File.WriteAllText(Path.Combine(_share, "uygulama-verisi", "audit.log"), "denetim");
    }

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); }
        catch (IOException) { }
    }

    private IFileRoots Roots() => new FileRootList(
        [new FileRoot("R", "Paylaşım", _share), new FileRoot("bad:id", "Kötü", _share), new FileRoot("yok", "Yok", Path.Combine(_base, "missing"))],
        [Path.Combine(_share, "uygulama-verisi")]);

    private async Task<Harness> StartAsync(Permissions perms, bool roots = true)
    {
        var h = new Harness(FakeConsent.Accept(perms));
        if (roots)
            h.Platform.FileRoots = Roots();
        return await Harness.StartAsync(h);
    }

    // ── Mesajlar ve yol kuralları ────────────────────────────────────────────
    [Theory]
    [InlineData("")]
    [InlineData("C")]
    [InlineData("C/Users/ali/Masaüstü/rapor.pdf")]
    [InlineData("desktop/Fatura 2026 (son).xlsx")]
    public void Valid_remote_paths(string path) => Assert.True(RemotePathRules.IsValid(path), path);

    [Theory]
    [InlineData("C/..")]
    [InlineData("C/a/../../Windows")]
    [InlineData("../x")]
    [InlineData("/etc/passwd")]
    [InlineData("C/")]
    [InlineData("C//a")]
    [InlineData(@"C:\Windows")]
    [InlineData("C:")]
    [InlineData(@"C\..\x")]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\C:\x")]
    [InlineData("C/rapor.txt:Zone.Identifier")]
    [InlineData("C/x::$DATA")]
    [InlineData("C/CON")]
    [InlineData("C/nul.txt")]
    [InlineData("C/a\u202Etxt.exe")]
    [InlineData("C/./a")]
    [InlineData("C/a.")]
    public void Unsafe_remote_paths_are_rejected(string path) => Assert.False(RemotePathRules.IsValid(path), path);

    [Fact]
    public void Remote_path_length_and_depth_are_limited()
    {
        Assert.False(RemotePathRules.IsValid(string.Join('/', Enumerable.Repeat("a", ProtocolLimits.MaxRemotePathSegments + 1))));
        Assert.True(RemotePathRules.IsValid(string.Join('/', Enumerable.Repeat("a", ProtocolLimits.MaxRemotePathSegments))));
        Assert.Equal("C/Users", RemotePathRules.Combine("C", "Users"));
        Assert.Equal("C", RemotePathRules.Combine("", "C"));
        Assert.Equal("C", RemotePathRules.Parent("C/Users"));
        Assert.Equal("", RemotePathRules.Parent("C"));
        Assert.Throws<ArgumentException>(() => RemotePathRules.Combine("C", ".."));
    }

    [Fact]
    public void Fs_messages_round_trip_and_reject_malformed()
    {
        Assert.Equal((7u, "C/a"), FsMessages.DecodeListRequest(FsMessages.EncodeListRequest(7, "C/a")));
        var list = FsMessages.DecodeList(FsMessages.EncodeList(new FsListMessage(3, true, "C",
            [new FsEntry("a.txt", false, 12, 1_700_000_000, false, null), new FsEntry("dir", true, 0, null, true, null)], true, null)));
        Assert.Equal(2, list.Entries.Count);
        Assert.True(list.More);
        Assert.True(list.Entries[1].Link);
        Assert.Equal(12ul, list.Entries[0].Size);
        var fail = FsMessages.DecodeList(FsMessages.EncodeList(new FsListMessage(4, false, "C", [], false, "not_found")));
        Assert.Equal("not_found", fail.Reason);
        Assert.Equal("unknown", FsMessages.DecodeList("""{"req":1,"ok":false,"reason":"<b>"}"""u8).Reason);
        Assert.Equal(new FsFileMessage(9, "x.bin", 5), FsMessages.DecodeFile(FsMessages.EncodeFile(new FsFileMessage(9, "x.bin", 5))));
        string hash = new('A', 64);
        Assert.Equal(new FsEndMessage(9, true, new string('a', 64), null), FsMessages.DecodeEnd(FsMessages.EncodeEnd(new FsEndMessage(9, true, hash, null))));
        Assert.Equal(new FsEndMessage(9, false, null, "cancelled"), FsMessages.DecodeEnd(FsMessages.EncodeEnd(new FsEndMessage(9, false, null, "cancelled"))));
        Assert.True(FsMessages.DecodePerms(FsMessages.EncodePerms(true)));

        // Host'tan gelen güvensiz ad / eksik alan / büyük yük = protokol ihlali.
        Assert.Throws<ProtocolException>(() => FsMessages.DecodeList("""{"req":1,"ok":true,"path":"C","entries":[{"name":"../x"}]}"""u8));
        Assert.Throws<ProtocolException>(() => FsMessages.DecodeList("""{"req":1,"ok":true,"path":"C","entries":[{"name":"a:b"}]}"""u8));
        Assert.Throws<ProtocolException>(() => FsMessages.DecodeList("""{"req":1,"ok":true,"path":"C"}"""u8));
        Assert.Throws<ProtocolException>(() => FsMessages.DecodeEnd("""{"id":1,"ok":true,"sha256":"zz"}"""u8));
        Assert.Throws<ProtocolException>(() => FsMessages.DecodeGet("""{"id":1}"""u8));
        Assert.Throws<ProtocolException>(() => FsMessages.DecodePerms("{}"u8));
        Assert.Throws<ProtocolException>(() => FsMessages.DecodeListRequest(new byte[ProtocolLimits.MaxJsonBytes + 1]));
        var huge = new StringBuilder("""{"req":1,"ok":true,"path":"C","entries":[""");
        for (int i = 0; i <= ProtocolLimits.MaxFsListEntries; i++)
            huge.Append(i == 0 ? "" : ",").Append("{\"name\":\"f").Append(i).Append("\"}");
        huge.Append("]}");
        Assert.Throws<ProtocolException>(() => FsMessages.DecodeList(Encoding.UTF8.GetBytes(huge.ToString())));
    }

    [Fact]
    public void Consent_carries_file_read_permission_and_defaults_off()
    {
        var c = Messages.DecodeConsent(Messages.EncodeConsent(new ConsentMessage(true, Read, null)));
        Assert.True(c.Permissions.FileRead);
        Assert.Contains("\"fileRead\":true", Encoding.UTF8.GetString(Messages.EncodeConsent(new ConsentMessage(true, Read, null))), StringComparison.Ordinal);
        var old = Messages.DecodeConsent("""{"accepted":true,"perms":{"view":true,"control":true,"clipboard":true,"file":true}}"""u8);
        Assert.False(old.Permissions.FileRead);
        Assert.False(new Permissions(true, true, true, true).FileRead);
    }

    // ── Uçtan uca: göz atma ve indirme ───────────────────────────────────────
    [Fact]
    public async Task Viewer_browses_roots_and_folders_safely()
    {
        await using var h = await StartAsync(Read);
        await using var s = await ConnectAsync(h);
        Assert.True(s.Session.CanBrowseRemote);
        Assert.True(Assert.Single(h.Platform.ConsentRequests()).OfferFileRead);

        var roots = await s.Session.ListRemoteAsync("", CancellationToken.None);
        var root = Assert.Single(roots.Entries); // "bad:id" güvensiz, "yok" mevcut değil
        Assert.Equal("R", root.Name);
        Assert.Equal("Paylaşım", root.Label);
        Assert.True(root.IsDirectory);

        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(_share, "kacis"), _outside);
        var top = await s.Session.ListRemoteAsync("R", CancellationToken.None);
        var names = top.Entries.Select(e => e.Name).ToList();
        Assert.Contains("Belgeler", names);
        Assert.DoesNotContain(".gizli.txt", names);        // gizli öğe gösterilmez
        Assert.DoesNotContain("uygulama-verisi", names);   // hariç tutulan yol
        if (!OperatingSystem.IsWindows())
            Assert.True(top.Entries.Single(e => e.Name == "kacis").IsLink);

        var docs = await s.Session.ListRemoteAsync("R/Belgeler", CancellationToken.None);
        var rapor = docs.Entries.Single(e => e.Name == "rapor.txt");
        Assert.False(rapor.IsDirectory);
        Assert.Equal(Encoding.UTF8.GetByteCount("rapor içeriği"), rapor.Size);
        Assert.NotNull(rapor.Modified);
        Assert.True(docs.Entries.Single(e => e.Name == "Alt").IsDirectory);

        Assert.Equal(RemoteFileReasons.NotFound, (await ListFails(s, "R/yok")).Reason);
        Assert.Equal(RemoteFileReasons.WrongType, (await ListFails(s, "R/Belgeler/rapor.txt")).Reason);
        Assert.Equal(RemoteFileReasons.NotFound, (await ListFails(s, "R/uygulama-verisi")).Reason);
        Assert.Equal(RemoteFileReasons.NotFound, (await ListFails(s, "Z")).Reason);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(RemoteFileReasons.Link, (await ListFails(s, "R/kacis")).Reason);
        Assert.Single(h.Audit.Events, e => e.Event == "file_browse");
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task File_is_downloaded_verified_renamed_and_audited()
    {
        await using var h = await StartAsync(Read);
        await using var s = await ConnectAsync(h);
        var data = new byte[3 * 1024 * 1024 + 123];
        Random.Shared.NextBytes(data);
        await File.WriteAllBytesAsync(Path.Combine(_share, "Belgeler", "video.mp4"), data);
        var activity = new ConcurrentQueue<FileActivity>();
        h.Agent.FileActivity += activity.Enqueue;
        var progress = new SyncProgress();

        var r = await s.Session.DownloadFileAsync("R/Belgeler/video.mp4", _dest, progress, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(r.Ok, r.Reason);
        Assert.Equal(Path.Combine(_dest, "video.mp4"), r.SavedPath);
        Assert.Equal(data, await File.ReadAllBytesAsync(r.SavedPath!));
        Assert.Equal(data.Length, progress.Reports.Last().Sent);
        Assert.Empty(Directory.GetFiles(_dest, "*.part"));
        Assert.Contains(h.Audit.Events, e => e.Event == "file_sent" && e.Detail == $"size={data.Length};name=video.mp4");
        await Wait.UntilAsync(() => activity.Any(a => a.State == FileActivityState.Finished), "activity");
        Assert.Contains(activity, a => a is { Direction: FileDirection.ToViewer, State: FileActivityState.Started, Name: "video.mp4" });
        Assert.Contains(activity, a => a is { State: FileActivityState.Finished, Reason: null });

        // İkinci kez: üzerine yazılmaz.
        var r2 = await s.Session.DownloadFileAsync("R/Belgeler/video.mp4", _dest, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(r2.Ok, r2.Reason);
        Assert.Equal(Path.Combine(_dest, "video (1).mp4"), r2.SavedPath);

        // Boş dosya.
        await File.WriteAllBytesAsync(Path.Combine(_share, "bos.txt"), []);
        var r3 = await s.Session.DownloadFileAsync("R/bos.txt", _dest, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(r3.Ok, r3.Reason);
        Assert.Empty(await File.ReadAllBytesAsync(r3.SavedPath!));
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Theory]
    [InlineData("R/../outside/secret.txt", RemoteFileReasons.BadPath)]
    [InlineData("R/Belgeler/../../outside/secret.txt", RemoteFileReasons.BadPath)]
    [InlineData("/etc/passwd", RemoteFileReasons.BadPath)]
    [InlineData(@"R\..\outside\secret.txt", RemoteFileReasons.BadPath)]
    [InlineData("R/Belgeler/rapor.txt:Zone.Identifier", RemoteFileReasons.BadPath)]
    [InlineData("R/CON", RemoteFileReasons.BadPath)]
    [InlineData("C:", RemoteFileReasons.BadPath)]
    [InlineData("R", RemoteFileReasons.WrongType)]
    [InlineData("R/Belgeler", RemoteFileReasons.WrongType)]
    [InlineData("R/.gizli.txt", RemoteFileReasons.NotFound)]
    [InlineData("R/uygulama-verisi/audit.log", RemoteFileReasons.NotFound)]
    [InlineData("R/Belgeler/rapor.txt/x", RemoteFileReasons.NotFound)]
    [InlineData("R/kacis/secret.txt", RemoteFileReasons.Link)]
    public async Task Path_attacks_are_rejected_by_host(string path, string reason)
    {
        if (OperatingSystem.IsWindows() && path.Contains("kacis", StringComparison.Ordinal))
            return; // sembolik bağlantı yetkisi gerekir
        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(_share, "kacis"), _outside);
        await using var h = await StartAsync(Read);
        await using var s = await ConnectAsync(h);
        s.Session.EnforceLocalPathRules = false; // kötü niyetli viewer yerel denetimi atlar

        var r = await s.Session.DownloadFileAsync(path, _dest, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(r.Ok);
        Assert.Equal(reason, r.Reason);
        Assert.Empty(Directory.GetFiles(_dest)); // hiçbir şey yazılmadı (.part da silindi)
        Assert.DoesNotContain(h.Audit.Events, e => e.Event == "file_sent");
        var audit = Assert.Single(h.Audit.Events, e => e.Event == "file_send_failed");
        Assert.DoesNotContain("outside", audit.Detail!, StringComparison.Ordinal); // yol loga yazılmaz
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Without_file_read_permission_nothing_is_listed_or_sent()
    {
        await using var h = await StartAsync(NoRead);
        await using var s = await ConnectAsync(h);
        Assert.False(s.Session.CanBrowseRemote);

        // Yerel denetim: ağa bir şey gitmez.
        Assert.Equal(RemoteFileReasons.NoPermission, (await ListFails(s, "")).Reason);
        Assert.Equal(RemoteFileReasons.NoPermission, (await s.Session.DownloadFileAsync("R/Belgeler/rapor.txt", _dest, null, CancellationToken.None)).Reason);

        // Kötü niyetli viewer yerel denetimi atlasa da host reddeder.
        s.Session.EnforceLocalPermissions = false;
        Assert.Equal(RemoteFileReasons.NoPermission, (await ListFails(s, "R")).Reason);
        var r = await s.Session.DownloadFileAsync("R/Belgeler/rapor.txt", _dest, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(RemoteFileReasons.NoPermission, r.Reason);
        Assert.Empty(Directory.GetFiles(_dest));
        Assert.DoesNotContain(h.Audit.Events, e => e.Event is "file_sent" or "file_browse");
    }

    [Fact]
    public async Task Platform_without_roots_never_grants_file_read()
    {
        await using var h = await StartAsync(Read, roots: false);
        await using var s = await ConnectAsync(h);
        Assert.False(Assert.Single(h.Platform.ConsentRequests()).OfferFileRead);
        Assert.False(s.Session.Permissions!.FileRead); // onayda istense de etkin değil
        Assert.False(h.Agent.SetFileReadAllowed(true));
        s.Session.EnforceLocalPermissions = false;
        Assert.Equal(RemoteFileReasons.Unsupported, (await ListFails(s, "")).Reason);
    }

    [Fact]
    public async Task Unexpected_listing_error_answers_io_immediately()
    {
        // S6-0: kök sağlayıcısındaki beklenmeyen hata viewer'ı 30 sn bekletmez; hemen "io" yanıtı, bağlantı sürer.
        var h0 = new Harness(FakeConsent.Accept(Read));
        h0.Platform.FileRoots = new ThrowingRoots();
        await using var h = await Harness.StartAsync(h0);
        await using var s = await ConnectAsync(h);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(RemoteFileReasons.Io, (await ListFails(s, "")).Reason);
        Assert.Equal(RemoteFileReasons.Io, (await ListFails(s, "R/Belgeler")).Reason);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), sw.Elapsed.ToString());
        Assert.False(s.Closed.Task.IsCompleted);
    }

    private sealed class ThrowingRoots : IFileRoots
    {
        public IReadOnlyList<FileRoot> GetRoots() => throw new InvalidOperationException("kök sağlayıcı bozuk");
        public IReadOnlyList<string> ExcludedPaths => [];
    }

    [Fact]
    public async Task Host_toggles_file_read_during_session()
    {
        await using var h = await StartAsync(NoRead);
        await using var s = await ConnectAsync(h);
        var changed = new ConcurrentQueue<Permissions>();
        s.Session.PermissionsChanged += changed.Enqueue;
        var hostChanged = new ConcurrentQueue<Permissions>();
        h.Agent.SessionPermissionsChanged += hostChanged.Enqueue;

        Assert.True(h.Agent.SetFileReadAllowed(true));
        await Wait.UntilAsync(() => s.Session.CanBrowseRemote, "fileRead on");
        Assert.True(Assert.Single(changed).FileRead);
        Assert.True(Assert.Single(hostChanged).FileRead);
        Assert.Single((await s.Session.ListRemoteAsync("", CancellationToken.None)).Entries);

        // Büyük indirme sürerken izin kapatılır: indirme durur, kısmi dosya silinir.
        var data = new byte[16 * 1024 * 1024];
        await File.WriteAllBytesAsync(Path.Combine(_share, "buyuk.iso"), data);
        var progress = new SyncProgress(p => { if (p.Sent >= 1024 * 1024) h.Agent.SetFileReadAllowed(false); });
        var r = await s.Session.DownloadFileAsync("R/buyuk.iso", _dest, progress, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(RemoteFileReasons.NoPermission, r.Reason);
        await Wait.UntilAsync(() => !s.Session.CanBrowseRemote, "fileRead off");
        Assert.Empty(Directory.GetFiles(_dest));
        Assert.Contains(h.Audit.Events, e => e.Event == "permissions" && e.Detail == "file_read=off");
        Assert.Equal(RemoteFileReasons.NoPermission, (await ListFails(s, "R")).Reason);
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Viewer_and_host_can_cancel_download()
    {
        await using var h = await StartAsync(Read);
        await using var s = await ConnectAsync(h);
        await File.WriteAllBytesAsync(Path.Combine(_share, "buyuk.iso"), new byte[16 * 1024 * 1024]);

        using var cts = new CancellationTokenSource();
        var p1 = new SyncProgress(p => { if (p.Sent >= 1024 * 1024) cts.Cancel(); });
        var r1 = await s.Session.DownloadFileAsync("R/buyuk.iso", _dest, p1, cts.Token).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(RemoteFileReasons.Cancelled, r1.Reason);
        Assert.Empty(Directory.GetFiles(_dest));
        await Wait.UntilAsync(() => h.Audit.Events.Any(e => e.Event == "file_send_failed" && e.Detail!.StartsWith("reason=cancelled;", StringComparison.Ordinal)), "audit");

        var p2 = new SyncProgress(p => { if (p.Sent >= 1024 * 1024) h.Agent.CancelFileTransfers(); });
        var r2 = await s.Session.DownloadFileAsync("R/buyuk.iso", _dest, p2, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(RemoteFileReasons.Cancelled, r2.Reason);
        Assert.Empty(Directory.GetFiles(_dest));

        // Ardından yeni indirme çalışır.
        var ok = await s.Session.DownloadFileAsync("R/Belgeler/rapor.txt", _dest, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(ok.Ok, ok.Reason);
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Disconnect_midway_removes_partial_download()
    {
        await using var h = await StartAsync(Read);
        await using var s = await ConnectAsync(h);
        await File.WriteAllBytesAsync(Path.Combine(_share, "buyuk.iso"), new byte[16 * 1024 * 1024]);
        var progress = new SyncProgress(p => { if (p.Sent >= 1024 * 1024) h.Agent.DisconnectActiveSession(); });

        var r = await s.Session.DownloadFileAsync("R/buyuk.iso", _dest, progress, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(RemoteFileReasons.ConnectionLost, r.Reason);
        Assert.Empty(Directory.GetFiles(_dest));
        await s.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RemoteFileReasons.ConnectionLost, (await s.Session.DownloadFileAsync("R/bos.txt", _dest, null, CancellationToken.None)).Reason);
    }

    [Fact]
    public async Task Limits_busy_truncation_and_oversize()
    {
        // 5000+ dosya oturumdan ÖNCE oluşturulur: yavaş Windows koşucusunda oluşturma süresi oturumu boşta bırakıp
        // zaman aşımıyla kapatıyordu (connection_lost, kararsız test).
        var many = Directory.CreateDirectory(Path.Combine(_share, "cok")).FullName;
        for (int i = 0; i < ProtocolLimits.MaxFsListEntries + 3; i++)
            await File.WriteAllBytesAsync(Path.Combine(many, $"f{i}.txt"), []);
        await using var h = await StartAsync(Read);
        await using var s = await ConnectAsync(h);

        // Aynı anda tek indirme (yerelde "busy").
        await File.WriteAllBytesAsync(Path.Combine(_share, "buyuk.iso"), new byte[8 * 1024 * 1024]);
        using var hold = new CancellationTokenSource();
        var gate = new TaskCompletionSource();
        var first = s.Session.DownloadFileAsync("R/buyuk.iso", _dest, new SyncProgress(p => { if (p.Sent > 0) gate.TrySetResult(); }), hold.Token);
        await gate.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RemoteFileReasons.Busy, (await s.Session.DownloadFileAsync("R/Belgeler/rapor.txt", _dest, null, CancellationToken.None)).Reason);
        Assert.True((await first.WaitAsync(TimeSpan.FromSeconds(20))).Ok);

        // 5000 öğe sınırı.
        var list = await s.Session.ListRemoteAsync("R/cok", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(list.Truncated);
        Assert.Equal(ProtocolLimits.MaxFsListEntries, list.Entries.Count);

        // 4 GiB'tan büyük (seyrek dosya).
        using (var fs = File.Create(Path.Combine(_share, "dev.img")))
            fs.SetLength(ProtocolLimits.MaxFileSize + 1);
        var big = await s.Session.DownloadFileAsync("R/dev.img", _dest, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(RemoteFileReasons.TooLarge, big.Reason);

        // Yazılamayan yerel klasör: ağa bir şey gitmez.
        var io = await s.Session.DownloadFileAsync("R/Belgeler/rapor.txt", Path.Combine(_base, "olmayan", "klasor"), null, CancellationToken.None);
        Assert.Equal(RemoteFileReasons.Io, io.Reason);
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Repeated_get_id_is_a_protocol_violation()
    {
        await using var h = await StartAsync(Read);
        await using var s = await ConnectAsync(h);
        await s.Session.SendRawAsync(MessageType.FsGet, FsMessages.EncodeGet(1, "R/yok.txt"));
        // Host ihlali görüp bağlantıyı kapatmış olabilir (yarış): ikinci gönderim düşebilir, önemli olan kapanmasıdır.
        try { await s.Session.SendRawAsync(MessageType.FsGet, FsMessages.EncodeGet(1, "R/yok.txt")); }
        catch (Exception e) when (e is ObjectDisposedException or IOException) { }
        await s.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // ── Klasör gönderimi (viewer → host, alt klasörlerle) ────────────────────
    [Fact]
    public async Task Folder_upload_keeps_safe_relative_paths()
    {
        await using var h = await StartAsync(ReadWrite);
        await using var s = await ConnectAsync(h);
        string local = Path.Combine(_base, "x.txt");
        await File.WriteAllTextAsync(local, "merhaba");

        var ok = await s.Session.SendFileAsync(local, "Proje/alt", null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(ok.Ok, ok.Reason);
        Assert.Equal("merhaba"u8.ToArray(), h.Platform.FakeFiles.Committed["Proje/alt/x.txt"]);

        Assert.Equal(FileTransferReasons.BadName, (await s.Session.SendFileAsync(local, "../evil", null, CancellationToken.None)).Reason);
        s.Session.OfferHook = o => o with { Dir = "Proje/../../Windows" };
        var bad = await s.Session.SendFileAsync(local, "Proje", null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(FileTransferReasons.BadName, bad.Reason);
        s.Session.OfferHook = o => o with { Dir = @"C:\Windows" };
        Assert.Equal(FileTransferReasons.BadName, (await s.Session.SendFileAsync(local, "Proje", null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20))).Reason);
        Assert.Single(h.Platform.FakeFiles.Committed);
    }

    [Fact]
    public void Local_download_helpers_never_overwrite()
    {
        var f1 = LocalDownloads.CreateUniqueFolder(_dest, "Proje");
        var f2 = LocalDownloads.CreateUniqueFolder(_dest, "Proje");
        Assert.Equal(Path.Combine(_dest, "Proje"), f1);
        Assert.Equal(Path.Combine(_dest, "Proje (1)"), f2);
        Assert.Equal(Path.Combine(f1, "a", "b"), LocalDownloads.EnsureSubfolder(f1, ["a", "b"]));
        Assert.Throws<ArgumentException>(() => LocalDownloads.EnsureSubfolder(f1, [".."]));
        Assert.Throws<ArgumentException>(() => LocalDownloads.CreateUniqueFolder(_dest, "a:b"));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(f1, "link"), _outside);
            Assert.Throws<IOException>(() => LocalDownloads.EnsureSubfolder(f1, ["link", "x"]));
        }
        Assert.Equal("rapor (2).tar.gz".Replace(".tar", "", StringComparison.Ordinal), LocalDownloads.Numbered("rapor.gz", 2));
        Assert.Equal(".gitignore (1)", LocalDownloads.Numbered(".gitignore", 1));
    }

    // ── Yardımcılar ──────────────────────────────────────────────────────────
    private static async Task<RemoteFileException> ListFails(Connected s, string path) =>
        await Assert.ThrowsAsync<RemoteFileException>(() => s.Session.ListRemoteAsync(path, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)));

    private sealed record Connected(ViewerSession Session, TaskCompletionSource<string> Closed) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }

    private static async Task<Connected> ConnectAsync(Harness h)
    {
        var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        var c = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(c.Accepted);
        return new Connected(v, rec.Closed);
    }

    private sealed class SyncProgress(Action<FileTransferProgress>? onReport = null) : IProgress<FileTransferProgress>
    {
        public ConcurrentQueue<FileTransferProgress> Reports { get; } = new();
        public void Report(FileTransferProgress value)
        {
            Reports.Enqueue(value);
            onReport?.Invoke(value);
        }
    }
}
