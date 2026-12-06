using System.Collections.Concurrent;
using System.Security.Cryptography;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S3-2 dosya aktarımı: ad kuralları, mesaj kodlaması ve sahte relay üzerinden uçtan uca senaryolar.</summary>
public sealed class FileTransferTests : IDisposable
{
    private static readonly Permissions Files = new(true, false, false, FileTransfer: true);
    private static readonly Permissions NoFiles = new(true, true, true, FileTransfer: false);
    private readonly string _dir = Directory.CreateTempSubdirectory("foxifile").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    // ── Ad kuralları ─────────────────────────────────────────────────────────
    [Theory]
    [InlineData("rapor.pdf")]
    [InlineData("Fatura 2026 (son).xlsx")]
    [InlineData("ğüşıöç İĞÜŞÖÇ.txt")]
    [InlineData(".gitignore")]
    [InlineData("a")]
    [InlineData("CONSOLE.txt")]   // ayrılmış ad değil (CON ile başlıyor ama kök farklı)
    [InlineData("COM10")]
    [InlineData("LPT.txt")]
    [InlineData("😀 emoji.png")]
    [InlineData("setup.exe")]
    public void Safe_names_are_accepted(string name) => Assert.True(FileNameRules.IsSafe(name), name);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(@"..\..\Windows\evil.dll")]
    [InlineData("../../etc/passwd")]
    [InlineData(@"C:\Windows\evil.dll")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\\server\share\x")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("a:b")]                       // NTFS alternatif veri akışı
    [InlineData("rapor.txt:Zone.Identifier")]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("CON.txt")]
    [InlineData("Con.tar.gz")]
    [InlineData("CON .txt")]
    [InlineData("PRN.doc")]
    [InlineData("AUX")]
    [InlineData("NUL.exe")]
    [InlineData("COM1")]
    [InlineData("com9.log")]
    [InlineData("LPT1")]
    [InlineData("lpt9.txt")]
    [InlineData("COM\u00B9.txt")]             // üst simge rakam da ayrılmış
    [InlineData("CONIN$")]
    [InlineData("x\u202Egpj.exe")]            // sağdan sola geçersiz kılma: "xexe.jpg" görünür
    [InlineData("a\u2066b.txt")]               // bidi yalıtım
    [InlineData("a\u200Bb.txt")]               // sıfır genişlikli boşluk
    [InlineData("a\u0000b")]
    [InlineData("a\nb")]
    [InlineData("a\tb")]
    [InlineData("a\u0085b")]                   // C1
    [InlineData("a\u2028b")]                   // satır ayırıcı
    [InlineData("rapor.")]                     // sondaki nokta
    [InlineData("rapor ")]                     // sondaki boşluk
    [InlineData("rapor.txt...")]
    [InlineData("rapor\u3000")]                // sondaki ideografik boşluk
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a\"b")]
    [InlineData("a|b")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    public void Unsafe_names_are_rejected(string? name) => Assert.False(FileNameRules.IsSafe(name), name);

    [Fact]
    public void Lone_surrogates_are_rejected()
    {
        // InlineData yerine: xUnit eşi olmayan vekil karakteri U+FFFD'ye çevirir.
        Assert.False(FileNameRules.IsSafe("a" + '\uD800' + "b"));
        Assert.False(FileNameRules.IsSafe("a" + '\uDC00'));
        Assert.False(FileNameRules.IsSafe('\uDC00' + "\uD800"));
    }

    [Fact]
    public void Name_length_limit_is_200_chars()
    {
        Assert.True(FileNameRules.IsSafe(new string('a', 196) + ".txt"));
        Assert.False(FileNameRules.IsSafe(new string('a', 197) + ".txt"));
    }

    // ── Mesaj kodlaması ──────────────────────────────────────────────────────
    [Fact]
    public void File_messages_round_trip_and_reject_malformed()
    {
        string hash = new('a', 64);
        var o = FileMessages.DecodeOffer(FileMessages.EncodeOffer(new FileOfferMessage(7, "x.txt", 5_000_000_000, hash.ToUpperInvariant())));
        Assert.Equal(new FileOfferMessage(7, "x.txt", 5_000_000_000, hash), o);

        Assert.Equal(new FileOffsetMessage(7, 1234), FileMessages.DecodeOffset(FileMessages.EncodeOffset(new FileOffsetMessage(7, 1234))));
        Assert.Equal(new FileResultMessage(7, true, null), FileMessages.DecodeResult(FileMessages.EncodeResult(new FileResultMessage(7, true, "x"))));
        Assert.Equal(new FileResultMessage(7, false, "hash_mismatch"),
            FileMessages.DecodeResult(FileMessages.EncodeResult(new FileResultMessage(7, false, "hash_mismatch"))));
        Assert.Equal("unknown", FileMessages.DecodeResult("""{"id":1,"ok":false,"reason":"<script>"}"""u8).Reason);

        var chunk = FileMessages.DecodeChunk(FileMessages.EncodeChunk(9, 65536, [1, 2, 3]));
        Assert.Equal(9u, chunk.Id);
        Assert.Equal(65536ul, chunk.Offset);
        Assert.Equal([1, 2, 3], chunk.Data.ToArray());

        Assert.Throws<ProtocolException>(() => FileMessages.DecodeOffer("""{"id":1,"name":"a","size":1}"""u8));
        Assert.Throws<ProtocolException>(() => FileMessages.DecodeOffer("""{"id":1,"name":"a","size":1,"sha256":"zz"}"""u8));
        Assert.Throws<ProtocolException>(() => FileMessages.DecodeOffer("""{"id":-1,"name":"a","size":1,"sha256":"00"}"""u8));
        Assert.Throws<ProtocolException>(() => FileMessages.DecodeOffer("""{"id":1,"name":"a","size":-5,"sha256":"00"}"""u8));
        Assert.Throws<ProtocolException>(() => FileMessages.DecodeOffset("""{"id":1}"""u8));
        Assert.Throws<ProtocolException>(() => FileMessages.DecodeResult("""{"id":1}"""u8));
        Assert.Throws<ProtocolException>(() => FileMessages.DecodeChunk(new byte[12]));                 // boş veri
        Assert.Throws<ProtocolException>(() => FileMessages.DecodeChunk(new byte[12 + 65537]));         // > 64 KiB
        Assert.Throws<ArgumentOutOfRangeException>(() => FileMessages.EncodeChunk(1, 0, new byte[65537]));
    }

    [Fact]
    public void Consent_carries_file_permission()
    {
        var c = Messages.DecodeConsent(Messages.EncodeConsent(new ConsentMessage(true, Files, null)));
        Assert.Equal(Files, c.Permissions);
        Assert.Contains("\"file\":true", System.Text.Encoding.UTF8.GetString(Messages.EncodeConsent(new ConsentMessage(true, Files, null))), StringComparison.Ordinal);
        // Eski host "file" alanını göndermez → izin yok.
        var old = Messages.DecodeConsent("""{"accepted":true,"perms":{"view":true,"control":true,"clipboard":true}}"""u8);
        Assert.False(old.Permissions.FileTransfer);
    }

    // ── Uçtan uca ────────────────────────────────────────────────────────────
    [Fact]
    public async Task File_is_received_verified_and_audited()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var (path, data) = MakeFile("rapor.pdf", 300_000);
        var progress = new SyncProgress();
        var finished = new TaskCompletionSource<FileTransferResult>();
        s.Session.FileTransferFinished += r => finished.TrySetResult(r);

        var r = await s.Session.SendFileAsync(path, progress, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(r.Ok, r.Reason);
        Assert.Equal(new FileTransferResult("rapor.pdf", data.Length, true, null), r);
        Assert.Equal(r, await finished.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(data, h.Platform.FakeFiles.Committed["rapor.pdf"]);
        var begun = Assert.Single(h.Platform.FakeFiles.Begun);
        Assert.Equal(("rapor.pdf", (long)data.Length, Hex.Lower(SHA256.HashData(data))), begun);
        Assert.Equal(0, h.Platform.FakeFiles.Open);
        Assert.Empty(h.Platform.FakeFiles.Aborted);
        Assert.Equal(data.Length, progress.Reports.Last().Sent);
        Assert.False(s.Session.IsSendingFile);
        var audit = Assert.Single(h.Audit.Events, e => e.Event == "file_received");
        Assert.Equal($"size={data.Length};name=rapor.pdf", audit.Detail);

        // Aynı ad ikinci kez: üzerine yazılmaz (alıcı yeni ad verir), oturum açık kalır.
        var r2 = await s.Session.SendFileAsync(path, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(r2.Ok);
        Assert.Equal(data, h.Platform.FakeFiles.Committed["rapor (1).pdf"]);
    }

    [Fact]
    public async Task Empty_file_is_transferred()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var (path, _) = MakeFile("bos.txt", 0);
        var r = await s.Session.SendFileAsync(path, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(r.Ok, r.Reason);
        Assert.Empty(h.Platform.FakeFiles.Committed["bos.txt"]);
    }

    [Fact]
    public async Task Hash_mismatch_removes_partial_and_reports()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        s.Session.OfferHook = o => o with { Sha256Hex = new string('0', 64) };
        var (path, _) = MakeFile("x.bin", 200_000);

        var r = await s.Session.SendFileAsync(path, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(r.Ok);
        Assert.Equal(FileTransferReasons.HashMismatch, r.Reason);
        Assert.Empty(h.Platform.FakeFiles.Committed);
        Assert.Equal("x.bin", Assert.Single(h.Platform.FakeFiles.Aborted));
        Assert.Equal(0, h.Platform.FakeFiles.Open);
        Assert.Contains(h.Audit.Events, e => e.Event == "file_rejected" && e.Detail == "reason=hash_mismatch;size=200000;name=x.bin");
        Assert.False(s.Closed.Task.IsCompleted); // oturum açık kalır
    }

    [Fact]
    public async Task Cancel_midway_removes_partial()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var (path, _) = MakeFile("buyuk.iso", 8 * 1024 * 1024);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.Sent >= 1024 * 1024) cts.Cancel(); });

        var r = await s.Session.SendFileAsync(path, progress, cts.Token).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(r.Ok);
        Assert.Equal(FileTransferReasons.Cancelled, r.Reason);
        await Wait.UntilAsync(() => !h.Platform.FakeFiles.Aborted.IsEmpty, "partial aborted");
        Assert.Empty(h.Platform.FakeFiles.Committed);
        Assert.Equal(0, h.Platform.FakeFiles.Open);
        Assert.Contains(h.Audit.Events, e => e.Event == "file_rejected" && e.Detail!.StartsWith("reason=cancelled;", StringComparison.Ordinal));
        Assert.False(s.Closed.Task.IsCompleted);

        // CancelFile ile de iptal edilebilir; ardından yeni gönderim çalışır.
        var progress2 = new SyncProgress(p => { if (p.Sent >= 512 * 1024) s.Session.CancelFile(); });
        var r2 = await s.Session.SendFileAsync(path, progress2, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(FileTransferReasons.Cancelled, r2.Reason);
        var (small, data) = MakeFile("kucuk.txt", 1000);
        Assert.True((await s.Session.SendFileAsync(small, null, CancellationToken.None)).Ok);
        Assert.Equal(data, h.Platform.FakeFiles.Committed["kucuk.txt"]);
    }

    [Fact]
    public async Task Disconnect_midway_removes_partial()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var (path, _) = MakeFile("buyuk.iso", 8 * 1024 * 1024);
        var progress = new SyncProgress(p => { if (p.Sent >= 1024 * 1024) h.Agent.DisconnectActiveSession(); });

        var r = await s.Session.SendFileAsync(path, progress, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(r.Ok);
        Assert.Equal(FileTransferReasons.ConnectionLost, r.Reason);
        // S3-10: host'un kapanış temizliği (kısmi dosyayı silme) eskiden SslStream.ShutdownAsync hatasıyla atlanabiliyordu.
        await Wait.UntilAsync(() => !h.Platform.FakeFiles.Aborted.IsEmpty, "partial aborted");
        Assert.Empty(h.Platform.FakeFiles.Committed);
        Assert.Equal(0, h.Platform.FakeFiles.Open);
        await Wait.UntilAsync(() => h.Audit.Events.Any(e => e.Event == "file_rejected"), "audit");
        await s.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Kapanmış oturumda yeni gönderim ağa çıkmaz.
        var r2 = await s.Session.SendFileAsync(path, null, CancellationToken.None);
        Assert.False(r2.Ok);
    }

    [Fact]
    public async Task Resume_continues_from_receiver_offset()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var (path, data) = MakeFile("yarim.zip", 1_000_000);
        const int have = 300_000;
        h.Platform.FakeFiles.Partials[Hex.Lower(SHA256.HashData(data))] = data[..have];
        var progress = new SyncProgress();

        var r = await s.Session.SendFileAsync(path, progress, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(r.Ok, r.Reason);
        Assert.Equal(data, h.Platform.FakeFiles.Committed["yarim.zip"]);
        // İlk parça devam ofsetinden başladı (yalnızca kalan gönderildi).
        var firstChunk = progress.Reports.First(p => p.Sent > 0);
        Assert.Equal(have + 65536, firstChunk.Sent);
    }

    [Fact]
    public async Task Without_permission_nothing_is_written()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(NoFiles));
        await using var s = await ConnectAsync(h);
        var (path, _) = MakeFile("x.txt", 1000);

        // Yerel denetim: ağa hiçbir şey gitmez.
        var local = await s.Session.SendFileAsync(path, null, CancellationToken.None);
        Assert.Equal(FileTransferReasons.NoPermission, local.Reason);

        // Kötü niyetli viewer yerel denetimi atlasa da host reddeder.
        s.Session.EnforceLocalPermissions = false;
        var r = await s.Session.SendFileAsync(path, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(FileTransferReasons.NoPermission, r.Reason);
        Assert.Empty(h.Platform.FakeFiles.Begun);
        Assert.Contains(h.Audit.Events, e => e.Event == "file_rejected" && e.Detail == "reason=no_permission;size=1000;name=x.txt");
    }

    [Fact]
    public async Task Oversize_and_bad_name_offers_are_rejected_by_host()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var (path, _) = MakeFile("x.txt", 1000);

        s.Session.OfferHook = o => o with { Size = (ulong)ProtocolLimits.MaxFileSize + 1 };
        var big = await s.Session.SendFileAsync(path, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(FileTransferReasons.TooLarge, big.Reason);

        s.Session.OfferHook = o => o with { Name = @"..\..\Windows\evil.dll" };
        var bad = await s.Session.SendFileAsync(path, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(FileTransferReasons.BadName, bad.Reason);

        Assert.Empty(h.Platform.FakeFiles.Begun);
        var audit = h.Audit.Events.Where(e => e.Event == "file_rejected").Select(e => e.Detail!).ToList();
        Assert.Contains(audit, d => d.StartsWith("reason=too_large;size=4294967297;", StringComparison.Ordinal));
        // Güvenli olmayan ad loga yazılmaz, yalnızca özeti.
        var badAudit = Assert.Single(audit, d => d.StartsWith("reason=bad_name;", StringComparison.Ordinal));
        Assert.DoesNotContain("evil", badAudit, StringComparison.Ordinal);
        Assert.Matches("name=#[0-9a-f]{16}$", badAudit);
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Oversize_and_unsafe_local_files_are_not_offered()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        string sparse = Path.Combine(_dir, "dev.img");
        using (var fs = File.Create(sparse))
            fs.SetLength(ProtocolLimits.MaxFileSize + 1);
        Assert.Equal(FileTransferReasons.TooLarge, (await s.Session.SendFileAsync(sparse, null, CancellationToken.None)).Reason);

        string reserved = Path.Combine(_dir, "CON.txt");
        if (!OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(reserved, "x");
            Assert.Equal(FileTransferReasons.BadName, (await s.Session.SendFileAsync(reserved, null, CancellationToken.None)).Reason);
        }
        Assert.Equal(FileTransferReasons.Io, (await s.Session.SendFileAsync(Path.Combine(_dir, "yok.txt"), null, CancellationToken.None)).Reason);
        Assert.Empty(h.Platform.FakeFiles.Begun);
    }

    [Fact]
    public async Task Second_transfer_is_busy_and_platform_without_receiver_rejects()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var results = new ConcurrentQueue<(MessageType, byte[])>();
        s.Session.FileMessageObserver = (t, p) => results.Enqueue((t, p));

        // Host tarafı "busy": ham teklifler (aynı anda iki etkin aktarım).
        string hash = new('0', 64);
        await s.Session.SendRawAsync(MessageType.FileOffer, FileMessages.EncodeOffer(new FileOfferMessage(100, "a.txt", 10, hash)));
        await s.Session.SendRawAsync(MessageType.FileOffer, FileMessages.EncodeOffer(new FileOfferMessage(101, "b.txt", 10, hash)));
        await Wait.UntilAsync(() => results.Count >= 2, "two replies");
        var arr = results.ToArray();
        Assert.Equal(MessageType.FileAccept, arr[0].Item1);
        Assert.Equal(new FileResultMessage(101, false, "busy"), FileMessages.DecodeResult(arr[1].Item2));

        // Viewer tarafı "busy": süren gönderim varken ikincisi ağa çıkmaz.
        await s.Session.SendRawAsync(MessageType.FileCancel, Messages.EncodeU32(100));
        var (path, _) = MakeFile("c.bin", 4 * 1024 * 1024);
        h.Platform.FakeFiles.WriteGate = new ManualResetEventSlim(false);
        var first = s.Session.SendFileAsync(path, null, CancellationToken.None);
        await Wait.UntilAsync(() => s.Session.IsSendingFile, "sending");
        var second = await s.Session.SendFileAsync(path, null, CancellationToken.None);
        Assert.Equal(FileTransferReasons.Busy, second.Reason);
        h.Platform.FakeFiles.WriteGate.Set();
        Assert.True((await first.WaitAsync(TimeSpan.FromSeconds(20))).Ok);
    }

    [Fact]
    public async Task Platform_without_receiver_neither_offers_nor_grants_file_send()
    {
        // Hata avı 2: servis modu (ProxyHostPlatform.Files = null) — "Dosya gönderebilir" sunulmaz, verilse de etkin izinde false.
        var consent = FakeConsent.Accept(Files);
        await using var h = await Harness.StartAsync(consent);
        h.Platform.FilesSupported = false;
        await using var s = await ConnectAsync(h);
        Assert.False(Assert.Single(consent.Requests).OfferFileTransfer);
        Assert.False(s.Session.Permissions!.FileTransfer);
        var (path, _) = MakeFile("d.txt", 10);
        Assert.Equal(FileTransferReasons.NoPermission, (await s.Session.SendFileAsync(path, null, CancellationToken.None)).Reason);
    }

    [Fact]
    public async Task Host_disk_error_fails_transfer_with_io()
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        h.Platform.FakeFiles.FailWriteAfter = 500_000;
        var (path, _) = MakeFile("x.bin", 2 * 1024 * 1024);
        var r = await s.Session.SendFileAsync(path, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(FileTransferReasons.Io, r.Reason);
        Assert.Single(h.Platform.FakeFiles.Aborted);
        Assert.Equal(0, h.Platform.FakeFiles.Open);
        Assert.False(s.Closed.Task.IsCompleted);
    }

    [Theory]
    [InlineData("gap")]
    [InlineData("unknown")]
    [InlineData("overflow")]
    [InlineData("dup_offer")]
    [InlineData("early_done")]
    [InlineData("reuse")]
    public async Task Malicious_chunks_close_session_with_protocol_error(string attack)
    {
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        var accepted = new TaskCompletionSource();
        s.Session.FileMessageObserver = (t, _) => { if (t == MessageType.FileAccept) accepted.TrySetResult(); };
        string hash = new('0', 64);
        ulong size = attack == "overflow" ? 10ul : 4 * 1024 * 1024;
        await s.Session.SendRawAsync(MessageType.FileOffer, FileMessages.EncodeOffer(new FileOfferMessage(5, "a.bin", size, hash)));
        await accepted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var block = new byte[65536];
        switch (attack)
        {
            case "gap":
                await s.Session.SendRawAsync(MessageType.FileChunk, FileMessages.EncodeChunk(5, 65536, block));
                break;
            case "unknown":
                await s.Session.SendRawAsync(MessageType.FileChunk, FileMessages.EncodeChunk(6, 0, block));
                break;
            case "overflow": // teklif edilen boyuttan fazla veri
                await s.Session.SendRawAsync(MessageType.FileChunk, FileMessages.EncodeChunk(5, 0, block));
                break;
            case "dup_offer":
                await s.Session.SendRawAsync(MessageType.FileOffer, FileMessages.EncodeOffer(new FileOfferMessage(5, "a.bin", 1, hash)));
                break;
            case "early_done":
                await s.Session.SendRawAsync(MessageType.FileDone, Messages.EncodeU32(5));
                break;
            case "reuse":
                await s.Session.SendRawAsync(MessageType.FileCancel, Messages.EncodeU32(5));
                await s.Session.SendRawAsync(MessageType.FileOffer, FileMessages.EncodeOffer(new FileOfferMessage(5, "a.bin", 1, hash)));
                break;
        }
        await Wait.UntilAsync(() => !h.Ended.IsEmpty, "session ended");
        Assert.True(h.Ended.TryPeek(out var ended));
        Assert.Equal("protocol", ended.Reason);
        await Wait.UntilAsync(() => h.Platform.FakeFiles.Open == 0, "partial removed");
        Assert.Empty(h.Platform.FakeFiles.Committed);
    }

    /// <summary>
    /// Aktarım sırasında ekran karoları akmaya devam etmeli (dosya verisi TILES'ı aç bırakmamalı).
    /// Ölçüt duvar saati değil, aktarılan bayt: viewer'ın TILES ACK'i en fazla bir pencere
    /// (<see cref="ProtocolLimits.FileWindowBytes"/>, 1 MiB) onaylanmamış dosya verisinin arkasında bekler
    /// (düşük öncelikli FILE_CHUNK + akış denetimi). Bu yüzden ardışık iki karo arasında gönderilen dosya
    /// verisi birkaç pencereyi geçmemeli. CPU yükü aktarımı ve karoları birlikte yavaşlatır, bu oranı değiştirmez.
    /// (S3-10: eski ölçüt "her 200 ms'de bir karo" yük altında aktarım yavaşlayınca kararsızdı.)
    /// </summary>
    [Fact]
    public async Task Screen_tiles_keep_flowing_during_20_MiB_transfer()
    {
        const int size = 20 * 1024 * 1024;
        // Kuram ~2 pencere (ACK'in önündeki + karo dönüşü sırasında gönderilen); boşta ölçülen en büyük boşluk
        // 1.3–2.3 MiB. Kalanı yakalama iş parçacığının zamanlama payı (4 çekirdeği dolduran CPU yükünde 7 MiB
        // görüldü). Aç kalma (pencere/öncelik bozulursa) dosyanın tamamı kadar (20 MiB) boşluk üretir: sınır yarısı.
        const long maxGap = 10L * ProtocolLimits.FileWindowBytes;
        await using var h = await Harness.StartAsync(FakeConsent.Accept(Files));
        await using var s = await ConnectAsync(h);
        await Wait.UntilAsync(() => s.Tiles.Count >= 3, "tiles before");
        var (path, data) = MakeFile("video.mp4", size);

        long sent = 0;
        int transferring = 0;
        var arrivals = new ConcurrentQueue<long>(); // her karo geldiğinde o ana kadar gönderilmiş dosya baytı
        s.Session.TilesReceived += _ =>
        {
            if (Volatile.Read(ref transferring) == 1)
                arrivals.Enqueue(Interlocked.Read(ref sent));
        };
        var progress = new SyncProgress(p => Interlocked.Exchange(ref sent, p.Sent));
        Volatile.Write(ref transferring, 1);
        var r = await s.Session.SendFileAsync(path, progress, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
        Volatile.Write(ref transferring, 0);

        Assert.True(r.Ok, r.Reason);
        Assert.Equal(data, h.Platform.FakeFiles.Committed["video.mp4"]);
        long[] points = [0, .. arrivals.Where(x => x < size), size];
        long gap = points.Zip(points.Skip(1), (a, b) => b - a).Max();
        Assert.True(gap <= maxGap,
            $"iki TILES karesi arasında {gap / 1024} KiB dosya verisi gönderildi (sınır {maxGap / 1024} KiB); " +
            $"aktarım sırasında {points.Length - 2} kare");
        int after = s.Tiles.Count;
        await Wait.UntilAsync(() => s.Tiles.Count > after + 2, "tiles after");
    }

    // ── Yardımcılar ──────────────────────────────────────────────────────────
    private sealed record Connected(ViewerSession Session, ConcurrentQueue<TileUpdate> Tiles, TaskCompletionSource<string> Closed) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }

    private static async Task<Connected> ConnectAsync(Harness h)
    {
        var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        var c = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(c.Accepted);
        return new Connected(v, rec.Tiles, rec.Closed);
    }

    private (string Path, byte[] Data) MakeFile(string name, int size)
    {
        var data = new byte[size];
        Random.Shared.NextBytes(data);
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data);
        return (path, data);
    }

    /// <summary>Raporu çağıran iş parçacığında hemen işler (Progress&lt;T&gt; gibi ertelemez).</summary>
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
