using System.Collections.Concurrent;
using System.Text;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S5-1: sohbet metni kuralları, CHAT/ANNOTATE kodlaması, çizim tahtası ve hız sınırı (saf mantık).</summary>
public sealed class CollabProtocolTests
{
    // ── Sohbet metni ─────────────────────────────────────────────────────────
    [Theory]
    [InlineData("Merhaba", "Merhaba")]
    [InlineData("  çğıöşü ÇĞİÖŞÜ  ", "çğıöşü ÇĞİÖŞÜ")]
    [InlineData("a\r\nb\rc\nd", "a\nb\nc\nd")]
    [InlineData("a\n\n\n\n\nb", "a\n\nb")]
    [InlineData("a\tb", "a b")]
    [InlineData("tıkla \u202Eexe.txt", "tıkla exe.txt")]          // sağdan sola geçersiz kılma
    [InlineData("gi\u200Bzli\u2066x\u2069", "gizlix")]            // sıfır genişlik + bidi yalıtım
    [InlineData("zil\u0007\u0000 sesi", "zil sesi")]                // denetim karakterleri
    [InlineData("a\u2028b\u2029c", "a\nb\nc")]
    [InlineData("\u3164\u3164", "")]                                // görünmez dolgu
    [InlineData("<b>kalın</b> https://x.y", "<b>kalın</b> https://x.y")] // biçim/bağlantı yorumlanmaz, metin aynen
    public void Sanitize_cleans_hostile_text(string input, string expected) =>
        Assert.Equal(expected, ChatText.Sanitize(input));

    [Fact]
    public void Sanitize_limits_stacked_marks_but_keeps_emoji_sequences()
    {
        string zalgo = "a" + new string('\u0301', 20) + "b";
        Assert.Equal("a\u0301\u0301\u0301b", ChatText.Sanitize(zalgo));
        string family = "👨\u200D👩\u200D👧";
        Assert.Equal(family, ChatText.Sanitize(family));
        Assert.Equal("x", ChatText.Sanitize("\u200Dx")); // başta birleştirici atılır
        Assert.Equal("", ChatText.Sanitize(null));
    }

    [Fact]
    public void Check_reports_empty_and_too_long()
    {
        Assert.Equal(ChatSendStatus.Empty, ChatText.Check(" \n\u202E ", out _));
        Assert.Equal(ChatSendStatus.Sent, ChatText.Check(new string('x', ChatText.MaxChars), out var ok));
        Assert.Equal(ChatText.MaxChars, ok.Length);
        Assert.Equal(ChatSendStatus.TooLong, ChatText.Check(new string('x', ChatText.MaxChars + 1), out _));
    }

    // ── CHAT kodlaması ───────────────────────────────────────────────────────
    [Fact]
    public void Chat_round_trips_and_rejects_bad_payloads()
    {
        Assert.Equal(("Selam 👋 ş", (string?)null), CollabMessages.DecodeChat(CollabMessages.EncodeChat("Selam 👋 ş")));
        Assert.Equal(("hi", (string?)"Ayşe"), CollabMessages.DecodeChat(CollabMessages.EncodeChat("hi", "Ayşe")));
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat([0, 0xC3, 0x28])); // geçersiz UTF-8
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat([2, 0xC3, 0x28, 0x41])); // ad geçersiz UTF-8
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat([0])); // metin yok
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat([5, 0x41, 0x41])); // ad taşar
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat([200, .. new byte[201]])); // ad > 192 bayt
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat(new byte[ProtocolLimits.MaxChatBytes + 2]));
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat([0, .. Encoding.UTF8.GetBytes(new string('a', 4001))]));
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeChat([65, .. Encoding.UTF8.GetBytes(new string('n', 65)), 0x41]));
        Assert.Equal(4000, CollabMessages.DecodeChat([0, .. Encoding.UTF8.GetBytes(new string('ş', 4000))]).Text.Length); // 8000 bayt
        Assert.Throws<ArgumentOutOfRangeException>(() => CollabMessages.EncodeChat(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => CollabMessages.EncodeChat("a", new string('n', 65)));
        Assert.Null(ChatText.SenderName("  \u200B "));
        Assert.Equal("Teknisyen Ali", ChatText.SenderName(" Teknisyen\nAli\u202E "));
        Assert.Throws<ArgumentOutOfRangeException>(() => CollabMessages.EncodeChat(new string('a', 4001)));
    }

    [Fact]
    public void Annotate_state_round_trips_and_requires_enabled()
    {
        Assert.True(CollabMessages.DecodeAnnotateState(CollabMessages.EncodeAnnotateState(true)));
        Assert.False(CollabMessages.DecodeAnnotateState(CollabMessages.EncodeAnnotateState(false)));
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeAnnotateState("{}"u8));
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeAnnotateState("{\"enabled\":1}"u8));
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeAnnotateState("nope"u8));
    }

    // ── ANNOTATE kodlaması ───────────────────────────────────────────────────
    public static TheoryData<AnnotationCommand> Commands => new()
    {
        AnnotationCommand.Begin(7, AnnotationTool.Arrow, 3, 6, new AnnotationPoint(100, 65535)),
        AnnotationCommand.Begin(uint.MaxValue, AnnotationTool.Laser, 0, AnnotationLimits.MaxWidth, new AnnotationPoint(0, 0)),
        AnnotationCommand.AddPoints(7, [new(1, 2), new(3, 4), new(65535, 0)]),
        AnnotationCommand.End(7),
        AnnotationCommand.Clear,
        AnnotationCommand.Undo,
    };

    [Theory]
    [MemberData(nameof(Commands))]
    public void Annotation_round_trips(AnnotationCommand c)
    {
        var d = CollabMessages.DecodeAnnotation(CollabMessages.EncodeAnnotation(c));
        Assert.Equal(c.Op, d.Op);
        Assert.Equal(c.StrokeId, d.StrokeId);
        Assert.Equal(c.Tool, d.Tool);
        Assert.Equal(c.Color, d.Color);
        Assert.Equal(c.Width, d.Width);
        Assert.Equal(c.Points, d.Points);
    }

    [Theory]
    [InlineData("")]                                   // boş
    [InlineData("09")]                                 // bilinmeyen op
    [InlineData("00")]
    [InlineData("01 00000001 00 00 04 0000 00")]       // BEGIN kısa
    [InlineData("01 00000001 05 00 04 0000 0000")]     // araç 5
    [InlineData("01 00000001 00 08 04 0000 0000")]     // renk 8
    [InlineData("01 00000001 00 00 00 0000 0000")]     // kalınlık 0
    [InlineData("01 00000001 00 00 21 0000 0000")]     // kalınlık 33
    [InlineData("02 00000001 0000")]                   // POINTS n=0
    [InlineData("02 00000001 0002 0001 0002")]         // n=2 ama 1 nokta
    [InlineData("02 00000001 0001 0001 0002 00")]      // fazla bayt
    [InlineData("03 000001")]                          // END kısa
    [InlineData("04 00")]                              // CLEAR fazla
    [InlineData("05 00")]                              // UNDO fazla
    public void Malformed_annotation_is_a_protocol_error(string hex) =>
        Assert.Throws<ProtocolException>(() => CollabMessages.DecodeAnnotation(Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal))));

    [Fact]
    public void Annotation_width_is_capped_at_12_but_old_wide_strokes_are_clamped_not_rejected()
    {
        // S6-0: gönderirken en fazla 12; alırken 13..32 (eski sürümler) ihlal değil, 12'ye kırpılır; 33+ ihlal.
        Assert.Equal(12, AnnotationLimits.MaxWidth);
        Assert.Throws<ArgumentException>(() => CollabMessages.EncodeAnnotation(AnnotationCommand.Begin(1, AnnotationTool.Pen, 0, 13, default)));
        var wide = Convert.FromHexString("01" + "00000001" + "00" + "07" + "20" + "0000" + "0000"); // kalınlık 32
        Assert.Equal(AnnotationLimits.MaxWidth, CollabMessages.DecodeAnnotation(wide).Width);
        var b = new AnnotationBoard();
        b.Apply(AnnotationCommand.Begin(1, AnnotationTool.Pen, 7, 32, new(0, 0)), 0); // doğrudan oluşturulmuş komut da kırpılır
        Assert.Equal(AnnotationLimits.MaxWidth, b.Strokes[0].Width);
    }

    [Fact]
    public void Overlay_group_opacity_cap_never_lets_strokes_cover_the_screen()
    {
        // S6-0 (PLAN §5 kural 1): tüm çizimler tek katmanda tek saydamlıkla basılır; çizgi başına saydamlık (lazer solması)
        // 0..1 aralığındadır, yani 200 üst üste siyah çizgi de ekranın en fazla yarısını örtebilir.
        Assert.InRange(AnnotationLimits.MaxOverlayOpacity, 0.1, 0.5);
        var b = new AnnotationBoard();
        for (uint i = 1; i <= AnnotationLimits.MaxStrokes; i++)
            b.Apply(AnnotationCommand.Begin(i, i % 2 == 0 ? AnnotationTool.Laser : AnnotationTool.Pen, 7, 12, new(0, 0)), 0);
        Assert.All(b.Strokes, st => Assert.InRange(AnnotationBoard.Opacity(st, 0), 0, 1));
    }

    [Fact]
    public void Annotation_points_limit_and_invalid_commands_are_refused_when_encoding()
    {
        var many = Enumerable.Range(0, AnnotationLimits.MaxPointsPerMessage + 1).Select(i => new AnnotationPoint((ushort)i, 0)).ToArray();
        Assert.Throws<ArgumentException>(() => CollabMessages.EncodeAnnotation(AnnotationCommand.AddPoints(1, many)));
        Assert.Throws<ArgumentException>(() => CollabMessages.EncodeAnnotation(AnnotationCommand.AddPoints(1, [])));
        Assert.Throws<ArgumentException>(() => CollabMessages.EncodeAnnotation(AnnotationCommand.Begin(1, AnnotationTool.Pen, 9, 4, default)));
        Assert.Throws<ArgumentException>(() => CollabMessages.EncodeAnnotation(AnnotationCommand.Begin(1, (AnnotationTool)9, 0, 4, default)));
        var max = many[..AnnotationLimits.MaxPointsPerMessage];
        Assert.Equal(128, CollabMessages.DecodeAnnotation(CollabMessages.EncodeAnnotation(AnnotationCommand.AddPoints(1, max))).Points.Count);
    }

    // ── Çizim tahtası ────────────────────────────────────────────────────────
    [Fact]
    public void Board_draws_pen_and_shapes()
    {
        var b = new AnnotationBoard();
        Assert.True(b.Apply(AnnotationCommand.Begin(1, AnnotationTool.Pen, 0, 4, new(10, 10)), 0));
        Assert.True(b.Apply(AnnotationCommand.AddPoints(1, [new(11, 11), new(12, 12)]), 10));
        Assert.True(b.Apply(AnnotationCommand.End(1), 20));
        Assert.False(b.Apply(AnnotationCommand.AddPoints(1, [new(13, 13)]), 30)); // bitmiş çizgi
        Assert.Equal(3, b.Strokes[0].Points.Count);

        b.Apply(AnnotationCommand.Begin(2, AnnotationTool.Rectangle, 1, 4, new(0, 0)), 40);
        b.Apply(AnnotationCommand.AddPoints(2, [new(5, 5), new(6, 6)]), 41);
        b.Apply(AnnotationCommand.AddPoints(2, [new(9, 8)]), 42);
        Assert.Equal([new(0, 0), new(9, 8)], b.Strokes[1].Points);

        Assert.False(b.Apply(AnnotationCommand.AddPoints(99, [new(1, 1)]), 50)); // bilinmeyen
        Assert.False(b.Apply(AnnotationCommand.Begin(2, AnnotationTool.Pen, 0, 4, new(0, 0)), 50)); // aynı kimlik
    }

    [Fact]
    public void Board_new_stroke_ends_previous_and_undo_skips_laser()
    {
        var b = new AnnotationBoard();
        b.Apply(AnnotationCommand.Begin(1, AnnotationTool.Pen, 0, 4, new(1, 1)), 0);
        b.Apply(AnnotationCommand.Begin(2, AnnotationTool.Laser, 0, 4, new(1, 1)), 0);
        Assert.True(b.Strokes[0].Ended);
        Assert.True(b.Apply(AnnotationCommand.Undo, 0));
        Assert.Equal(AnnotationTool.Laser, Assert.Single(b.Strokes).Tool);
        Assert.False(b.Apply(AnnotationCommand.Undo, 0));
        Assert.True(b.Apply(AnnotationCommand.Clear, 0));
        Assert.True(b.IsEmpty);
        Assert.False(b.Apply(AnnotationCommand.Clear, 0));
    }

    [Fact]
    public void Board_enforces_stroke_and_point_limits()
    {
        var b = new AnnotationBoard();
        for (uint i = 1; i <= AnnotationLimits.MaxStrokes + 5; i++)
            b.Apply(AnnotationCommand.Begin(i, AnnotationTool.Pen, 0, 2, new(0, 0)), 0);
        Assert.Equal(AnnotationLimits.MaxStrokes, b.Strokes.Count);
        Assert.Equal(6u, b.Strokes[0].Id); // en eskiler silindi

        var pts = Enumerable.Range(0, 128).Select(i => new AnnotationPoint((ushort)i, 0)).ToArray();
        b.Apply(AnnotationCommand.Begin(1000, AnnotationTool.Pen, 0, 2, new(0, 0)), 0);
        for (int i = 0; i < 40; i++)
            b.Apply(AnnotationCommand.AddPoints(1000, pts), 0);
        Assert.Equal(AnnotationLimits.MaxPointsPerStroke, b.Strokes[^1].Points.Count);

        b.Apply(AnnotationCommand.Begin(1001, AnnotationTool.Laser, 0, 2, new(0, 0)), 0);
        b.Apply(AnnotationCommand.AddPoints(1001, pts), 0);
        Assert.Equal(AnnotationLimits.LaserTrailPoints, b.Strokes[^1].Points.Count);
    }

    [Fact]
    public void Laser_fades_and_expires()
    {
        var b = new AnnotationBoard();
        b.Apply(AnnotationCommand.Begin(1, AnnotationTool.Laser, 0, 4, new(1, 1)), 1000);
        b.Apply(AnnotationCommand.Begin(2, AnnotationTool.Pen, 0, 4, new(1, 1)), 1000);
        var laser = b.Strokes[0];
        Assert.Equal(1, AnnotationBoard.Opacity(laser, 1100));
        var mid = AnnotationBoard.Opacity(laser, 1000 + 1000);
        Assert.InRange(mid, 0.01, 0.99);
        Assert.Equal(0, AnnotationBoard.Opacity(laser, 1000 + AnnotationLimits.LaserFadeMs));
        Assert.Equal(1, AnnotationBoard.Opacity(b.Strokes[1], 999_999));
        Assert.True(b.HasLaser);
        Assert.False(b.RemoveExpired(1000 + AnnotationLimits.LaserFadeMs - 1));
        Assert.True(b.RemoveExpired(1000 + AnnotationLimits.LaserFadeMs));
        Assert.False(b.HasLaser);
        Assert.Single(b.Strokes);
    }

    // ── Hız sınırı ve HELLO ──────────────────────────────────────────────────
    [Fact]
    public void Rate_gate_allows_burst_then_refills()
    {
        long now = 0;
        var g = RateGate.Chat(() => now);
        for (int i = 0; i < 10; i++)
            Assert.True(g.TryTake());
        Assert.False(g.TryTake());
        now += 499;
        Assert.False(g.TryTake());
        now += 2;
        Assert.True(g.TryTake());
        now += 60_000;
        for (int i = 0; i < 10; i++)
            Assert.True(g.TryTake());
        Assert.False(g.TryTake()); // kapasiteyi aşmaz
    }

    [Fact]
    public void Hello_collab_caps_round_trip_and_stay_absent_when_false()
    {
        var plain = Encoding.UTF8.GetString(Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleHost)));
        Assert.DoesNotContain("chat", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("annotate", plain, StringComparison.Ordinal);
        var h = Messages.DecodeHello(Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleHost) with { Chat = true, Annotate = true }));
        Assert.True(h.Chat);
        Assert.True(h.Annotate);
        Assert.Throws<ProtocolException>(() => Messages.DecodeHello("{\"v\":1,\"role\":\"host\",\"caps\":{\"chat\":\"yes\"}}"u8));
    }
}

/// <summary>S5-1: sohbet ve çizim uçtan uca (sahte relay üzerinden gerçek iç TLS + host oturumu).</summary>
public sealed class CollabEndToEndTests
{
    private static readonly Permissions ViewOnly = new(true, false, false);
    /// <summary>S6-0: çizim kontrol izni ister.</summary>
    private static readonly Permissions WithControl = new(true, true, false);

    private static async Task<(Harness H, ViewerSession V, ViewerRecorder Rec)> StartAsync(bool collab = true, IConsentPrompt? consent = null)
    {
        var h = await Harness.StartAsync(new Harness(consent ?? FakeConsent.Accept(WithControl), collab: collab));
        var v = await h.ConnectAsync("Ali");
        var rec = new ViewerRecorder(v).Start();
        return (h, v, rec);
    }

    [Fact]
    public async Task Chat_flows_both_ways_sanitized()
    {
        var (h, v, rec) = await StartAsync();
        await using var _ = h;
        await using var __ = v;
        var hostChat = new ConcurrentQueue<(SessionInfo, ChatMessage)>();
        h.Agent.ChatReceived += (i, m) => hostChat.Enqueue((i, m));
        var viewerChat = new ConcurrentQueue<ChatMessage>();
        v.ChatReceived += m => viewerChat.Enqueue(m);

        Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.True(v.PeerSupportsChat);
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");

        Assert.Equal(ChatSendStatus.Sent, await v.SendChatAsync("Merhaba \u202Eyardım\r\nlütfen"));
        await Wait.UntilAsync(() => !hostChat.IsEmpty, "host chat");
        Assert.True(hostChat.TryDequeue(out var got));
        Assert.Equal("Merhaba yardım\nlütfen", got.Item2.Text);
        Assert.Equal("Ali", got.Item1.PeerName);
        Assert.Equal("Ali", got.Item2.Sender); // gönderen her zaman onaylı oturumun adı

        // Belirli oturuma, gönderen adıyla (çoklu viewer hazırlığı).
        Assert.Equal(ChatSendStatus.Unavailable, await h.Agent.SendChatAsync("yok-boyle-oturum", "x", null));
        Assert.Equal(ChatSendStatus.Sent, await h.Agent.SendChatAsync(got.Item1.SessionId, "Bir dakika", "Ayşe\u202E"));
        await Wait.UntilAsync(() => !viewerChat.IsEmpty, "viewer chat (named)");
        Assert.True(viewerChat.TryDequeue(out var named));
        Assert.Equal("Bir dakika", named.Text);
        Assert.Equal("Ayşe", named.Sender);

        Assert.Equal(ChatSendStatus.Sent, await h.Agent.SendChatAsync("  Tamam, bakıyorum  "));
        await Wait.UntilAsync(() => !viewerChat.IsEmpty, "viewer chat");
        Assert.True(viewerChat.TryDequeue(out var back));
        Assert.Equal("Tamam, bakıyorum", back.Text);
        Assert.Null(back.Sender);

        Assert.Equal(ChatSendStatus.Empty, await v.SendChatAsync(" \u200B "));
        Assert.Equal(ChatSendStatus.TooLong, await v.SendChatAsync(new string('x', 4001)));
        Assert.Equal(ChatSendStatus.Empty, await h.Agent.SendChatAsync("\n"));
        // İçerik denetim kaydına yazılmaz.
        Assert.DoesNotContain(h.Audit.Events, e => (e.Detail ?? "").Contains("Merhaba", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Chat_is_rate_limited_on_send_and_receive()
    {
        var (h, v, rec) = await StartAsync();
        await using var _ = h;
        await using var __ = v;
        int received = 0;
        h.Agent.ChatReceived += (_, _) => Interlocked.Increment(ref received);
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");

        var results = new List<ChatSendStatus>();
        for (int i = 0; i < 15; i++)
            results.Add(await v.SendChatAsync("m" + i));
        Assert.Equal(10, results.Count(r => r == ChatSendStatus.Sent));
        Assert.Equal(5, results.Count(r => r == ChatSendStatus.RateLimited));
        await Wait.UntilAsync(() => Volatile.Read(ref received) == 10, "10 received");

        // Yerel sınırı aşan (kötü niyetli) viewer: host yine en fazla kova kadar iletir, bağlantıyı kesmez.
        v.EnforceLocalPermissions = false;
        var burst = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 30; i++)
            Assert.Equal(ChatSendStatus.Sent, await v.SendChatAsync("x" + i));
        await Task.Delay(300);
        // Kova (10) + geçen sürede dolan (saniyede 2): yavaş CI makinesinde süre uzayabilir, üst sınır ona göre.
        int refill = 2 + (int)Math.Ceiling(burst.Elapsed.TotalSeconds * 2) + 2;
        Assert.InRange(Volatile.Read(ref received), 10, Math.Min(40, 10 + refill));
        Assert.True(Volatile.Read(ref received) < 40, "host hız sınırı uygulamadı");
        Assert.False(rec.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Chat_unavailable_when_host_does_not_offer_it()
    {
        var (h, v, rec) = await StartAsync(collab: false);
        await using var _ = h;
        await using var __ = v;
        int received = 0;
        h.Agent.ChatReceived += (_, _) => Interlocked.Increment(ref received);
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");
        Assert.False(v.PeerSupportsChat);
        Assert.False(v.PeerSupportsAnnotation);
        Assert.Equal(ChatSendStatus.Unavailable, await v.SendChatAsync("selam"));
        Assert.Equal(ChatSendStatus.Unavailable, await h.Agent.SendChatAsync("selam"));

        v.EnforceLocalPermissions = false; // host sohbeti ilan etmediyse gelen CHAT yok sayılır
        Assert.Equal(ChatSendStatus.Sent, await v.SendChatAsync("selam"));
        await Task.Delay(300);
        Assert.Equal(0, Volatile.Read(ref received));
        Assert.False(rec.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Chat_before_consent_is_ignored_and_viewer_cannot_send()
    {
        var (h, v, rec) = await StartAsync(consent: FakeConsent.Never());
        await using var _ = h;
        await using var __ = v;
        int received = 0;
        h.Agent.ChatReceived += (_, _) => Interlocked.Increment(ref received);
        Assert.Equal(ChatSendStatus.Unavailable, await v.SendChatAsync("erken"));
        Assert.Equal(ChatSendStatus.Unavailable, await h.Agent.SendChatAsync("erken"));
        v.EnforceLocalPermissions = false;
        Assert.Equal(ChatSendStatus.Sent, await v.SendChatAsync("erken"));
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Clear));
        var consent = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(consent.Accepted);
        Assert.Equal(0, Volatile.Read(ref received));
    }

    [Fact]
    public async Task Annotation_reaches_host_with_monitor_and_follows_host_permission()
    {
        var (h, v, rec) = await StartAsync();
        await using var _ = h;
        await using var __ = v;
        var events = new ConcurrentQueue<AnnotationEvent>();
        h.Agent.AnnotationReceived += (_, e) => events.Enqueue(e);
        var changes = new ConcurrentQueue<bool>();
        v.AnnotationAllowedChanged += changes.Enqueue;

        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(v.PeerSupportsAnnotation);
        await Wait.UntilAsync(() => v.AnnotationAllowed, "annotation allowed");
        await Wait.UntilAsync(() => !rec.ScreenInfos.IsEmpty, "screen info"); // monitör seçildi

        uint id = v.NextStrokeId();
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Begin(id, AnnotationTool.Pen, 0, 4, new(100, 200))));
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.AddPoints(id, [new(110, 210), new(120, 220)])));
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.End(id)));
        await Wait.UntilAsync(() => events.Count == 3, "3 annotation events");
        var first = events.First();
        Assert.Equal(AnnotationOp.Begin, first.Command.Op);
        Assert.NotNull(first.Monitor);
        Assert.Equal(new AnnotationPoint(100, 200), first.Command.Points[0]);

        // Host kullanıcısı çizimi kapatır: viewer'a bildirilir, yeni komut gönderilmez; zorla gönderilense host yok sayar.
        var sid = h.Started.First().SessionId;
        Assert.True(h.Agent.IsAnnotationAvailable(sid)); // hata avı 2: oturuma özgü
        Assert.True(h.Agent.IsChatAvailable(sid));
        Assert.False(h.Agent.IsChatAvailable("baska-oturum"));
        Assert.True(h.Agent.IsAnnotationAllowed(sid));
        Assert.False(h.Agent.SetAnnotationAllowed("baska-oturum", false));
        Assert.True(h.Agent.SetAnnotationAllowed(sid, false));
        Assert.False(h.Agent.IsAnnotationAllowed(sid));
        await Wait.UntilAsync(() => !v.AnnotationAllowed, "annotation disabled");
        Assert.Contains(false, changes);
        Assert.False(await v.SendAnnotationAsync(AnnotationCommand.Clear));
        v.EnforceLocalPermissions = false;
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Clear));
        await Task.Delay(300);
        Assert.Equal(3, events.Count);

        Assert.True(h.Agent.SetAnnotationAllowed(sid, true));
        await Wait.UntilAsync(() => v.AnnotationAllowed, "annotation re-enabled");
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Undo));
        await Wait.UntilAsync(() => events.Count == 4, "undo event");
        Assert.False(rec.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task View_only_session_cannot_annotate_and_host_ignores_forced_commands()
    {
        // S6-0: yalnızca izleme oturumu host ekranına çizemez (ANNOTATE_STATE enabled=false; zorla gönderilen yok sayılır).
        var (h, v, rec) = await StartAsync(consent: FakeConsent.Accept(ViewOnly));
        await using var _ = h;
        await using var __ = v;
        int count = 0;
        h.Agent.AnnotationReceived += (_, _) => Interlocked.Increment(ref count);
        Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10))).Accepted);
        Assert.True(v.PeerSupportsAnnotation);
        await Wait.UntilAsync(() => !rec.ScreenInfos.IsEmpty, "screen info");
        await Task.Delay(200);
        Assert.False(v.AnnotationAllowed);
        Assert.False(await v.SendAnnotationAsync(AnnotationCommand.Clear));

        v.EnforceLocalPermissions = false;
        uint id = v.NextStrokeId();
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Begin(id, AnnotationTool.Pen, 7, 12, new(1, 1))));
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.AddPoints(id, [new(60000, 60000)])));
        // Host kullanıcısı izni açsa bile kontrol izni yoksa çizim etkinleşmez.
        Assert.True(h.Agent.SetAnnotationAllowed(h.Started.First().SessionId, true));
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Undo));
        await Task.Delay(300);
        Assert.Equal(0, Volatile.Read(ref count));
        Assert.False(v.AnnotationAllowed);
        Assert.False(rec.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Non_increasing_stroke_id_closes_session_as_protocol_violation()
    {
        var (h, v, rec) = await StartAsync();
        await using var _ = h;
        await using var __ = v;
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => v.AnnotationAllowed, "annotation allowed");
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Begin(5, AnnotationTool.Arrow, 1, 4, new(1, 1))));
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Begin(5, AnnotationTool.Arrow, 1, 4, new(1, 1))));
        await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => !h.Ended.IsEmpty, "host ended");
        Assert.True(h.Ended.TryPeek(out var ended));
        Assert.Equal("protocol", ended.Reason);
    }

    [Theory]
    [InlineData("chat_utf8")]
    [InlineData("chat_long")]
    [InlineData("annotate_short")]
    [InlineData("annotate_state_from_viewer")]
    public async Task Malformed_collab_message_from_viewer_ends_session(string kind)
    {
        var (h, v, rec) = await StartAsync();
        await using var _ = h;
        await using var __ = v;
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "started");
        switch (kind)
        {
            case "chat_utf8":
                await v.SendRawAsync(MessageType.Chat, [0, 0xFF, 0xFE]);
                break;
            case "chat_long":
                await v.SendRawAsync(MessageType.Chat, [0, .. Encoding.UTF8.GetBytes(new string('a', 4001))]);
                break;
            case "annotate_short":
                await v.SendRawAsync(MessageType.Annotate, [0x01, 0x00]);
                break;
            case "annotate_state_from_viewer":
                await v.SendRawAsync(MessageType.AnnotateState, CollabMessages.EncodeAnnotateState(true));
                break;
        }
        await Wait.UntilAsync(() => !h.Ended.IsEmpty, "session ended");
        Assert.True(h.Ended.TryPeek(out var ended));
        Assert.Equal("protocol", ended.Reason);
    }

    [Fact]
    public async Task Annotation_not_offered_when_host_has_no_overlay()
    {
        var (h, v, rec) = await StartAsync(collab: false);
        await using var _ = h;
        await using var __ = v;
        int count = 0;
        h.Agent.AnnotationReceived += (_, _) => Interlocked.Increment(ref count);
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(200);
        Assert.False(v.AnnotationAllowed);
        Assert.False(await v.SendAnnotationAsync(AnnotationCommand.Clear));
        v.EnforceLocalPermissions = false;
        Assert.True(await v.SendAnnotationAsync(AnnotationCommand.Begin(v.NextStrokeId(), AnnotationTool.Pen, 0, 4, new(1, 1))));
        await Task.Delay(300);
        Assert.Equal(0, Volatile.Read(ref count));
        Assert.False(rec.Closed.Task.IsCompleted);
    }
}
