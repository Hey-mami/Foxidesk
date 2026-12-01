using System.Buffers.Binary;
using System.Text;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Tests;

public sealed class ProtocolTests
{
    // ── Çerçeveleme ──────────────────────────────────────────────────────────
    [Fact]
    public async Task FrameStream_round_trips_frames()
    {
        var ms = new MemoryStream();
        await using (var w = new FrameStream(new NonDisposingStream(ms)))
        {
            await w.WriteAsync(MessageType.Ping, Messages.EncodeU64(42), default);
            await w.WriteAsync(MessageType.Refresh, ReadOnlyMemory<byte>.Empty, default);
            await w.WriteAsync((MessageType)0x55, new byte[] { 9 }, default);
        }
        byte[] bytes = ms.ToArray();
        Assert.Equal([0, 0, 0, 9, 0x7E], bytes[..5]);

        await using var r = new FrameStream(new MemoryStream(bytes));
        var f1 = await r.ReadAsync(default);
        Assert.Equal(MessageType.Ping, f1!.Value.Type);
        Assert.Equal(42ul, Messages.DecodeU64(f1.Value.Payload));
        var f2 = await r.ReadAsync(default);
        Assert.Equal(MessageType.Refresh, f2!.Value.Type);
        Assert.Empty(f2.Value.Payload);
        var f3 = await r.ReadAsync(default);
        Assert.Equal((MessageType)0x55, f3!.Value.Type);
        Assert.Null(await r.ReadAsync(default)); // temiz EOF
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(8u * 1024 * 1024 + 1)]
    [InlineData(uint.MaxValue)]
    public async Task FrameStream_rejects_invalid_lengths(uint len)
    {
        var header = new byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(header, len);
        header[4] = 0x11;
        await using var r = new FrameStream(new MemoryStream(header));
        await Assert.ThrowsAsync<ProtocolException>(async () => await r.ReadAsync(default));
    }

    [Fact]
    public async Task FrameStream_accepts_max_length_and_detects_truncation()
    {
        var header = new byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(header, 8u * 1024 * 1024);
        await using var r = new FrameStream(new MemoryStream([.. header, 1, 2, 3]));
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await r.ReadAsync(default));

        await using var r2 = new FrameStream(new MemoryStream([0, 0]));
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await r2.ReadAsync(default));
    }

    [Fact]
    public async Task FrameStream_refuses_oversized_writes()
    {
        await using var w = new FrameStream(new MemoryStream());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await w.WriteAsync(MessageType.Tiles, new byte[8 * 1024 * 1024], default));
    }

    [Fact]
    public async Task FrameStream_serializes_concurrent_writers()
    {
        var ms = new MemoryStream();
        await using (var w = new FrameStream(new NonDisposingStream(ms)))
        {
            await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
                Task.Run(async () => await w.WriteAsync(MessageType.Clipboard, Encoding.UTF8.GetBytes(new string((char)('a' + i % 26), 1000 + i)), default))));
        }
        await using var r = new FrameStream(new MemoryStream(ms.ToArray()));
        int count = 0;
        while (await r.ReadAsync(default) is { } f)
        {
            string s = Messages.DecodeText(f.Payload, ProtocolLimits.MaxClipboardBytes);
            Assert.True(s.All(c => c == s[0]));
            count++;
        }
        Assert.Equal(50, count);
    }

    // ── Mesajlar ─────────────────────────────────────────────────────────────
    [Fact]
    public void Hello_round_trips_and_sanitizes_name()
    {
        var bytes = Messages.EncodeHello(HelloMessage.Create("Ali", "viewer"));
        string json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"v\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"codecs\":[\"jpeg-tiles\"]", json, StringComparison.Ordinal);
        var h = Messages.DecodeHello(bytes);
        Assert.Equal("Ali", h.Name);
        Assert.Equal("viewer", h.Role);
        Assert.Contains("jpeg-tiles", h.Codecs);

        var evil = Messages.DecodeHello("""{"v":1,"name":"Ali‮txt.exe\u0007\n","role":"host"}"""u8);
        Assert.Equal("Alitxt.exe", evil.Name);
        var longName = Messages.DecodeHello(Encoding.UTF8.GetBytes($$"""{"v":1,"name":"{{new string('x', 500)}}","role":"host"}"""));
        Assert.Equal(64, longName.Name.Length);
    }

    [Theory]
    [InlineData("""{"v":2,"name":"a","role":"host"}""")]
    [InlineData("""{"v":1,"name":"a","role":"admin"}""")]
    [InlineData("""{"v":"1","name":"a","role":"host"}""")]
    [InlineData("""null""")]
    [InlineData("""[1,2]""")]
    [InlineData("""{"v":1,"role":"host","caps":{"codecs":[null]}}""")]
    [InlineData("""not json""")]
    public void Hello_rejects_malformed(string json) =>
        Assert.Throws<ProtocolException>(() => Messages.DecodeHello(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Consent_round_trips()
    {
        var c = Messages.DecodeConsent(Messages.EncodeConsent(new ConsentMessage(true, new Permissions(true, false, true), null)));
        Assert.True(c.Accepted);
        Assert.Equal(new Permissions(true, false, true), c.Permissions);
        Assert.Null(c.Reason);

        var r = Messages.DecodeConsent(Messages.EncodeConsent(new ConsentMessage(false, Permissions.None, "busy")));
        Assert.False(r.Accepted);
        Assert.Equal("busy", r.Reason);

        // Reddedilen onay izin taşıyamaz; neden temizlenir.
        var weird = Messages.DecodeConsent("""{"accepted":false,"perms":{"view":true,"control":true},"reason":"<script>"}"""u8);
        Assert.Equal(Permissions.None, weird.Permissions);
        Assert.Equal("unknown", weird.Reason);

        Assert.Throws<ProtocolException>(() => Messages.DecodeConsent("""{"perms":{}}"""u8));
    }

    [Fact]
    public void ScreenInfo_round_trips_and_validates()
    {
        var m = new ScreenInfoMessage([new MonitorInfo(0, "DISPLAY1", 0, 0, 1920, 1080, true), new MonitorInfo(1, "D2", -1280, 0, 1280, 1024, false)], 1);
        var d = Messages.DecodeScreenInfo(Messages.EncodeScreenInfo(m));
        Assert.Equal(m.Monitors, d.Monitors);
        Assert.Equal(1, d.Active);
        Assert.Contains("\"w\":1920", Encoding.UTF8.GetString(Messages.EncodeScreenInfo(m)), StringComparison.Ordinal);

        Assert.Throws<ProtocolException>(() => Messages.DecodeScreenInfo("""{"monitors":[],"active":0}"""u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeScreenInfo("""{"monitors":[{"index":0,"x":0,"y":0,"w":10,"h":10}],"active":3}"""u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeScreenInfo("""{"monitors":[{"index":0,"x":0,"y":0,"w":0,"h":10}],"active":0}"""u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeScreenInfo("""{"monitors":[{"index":0,"x":0,"y":0,"w":10,"h":10},{"index":0,"x":0,"y":0,"w":10,"h":10}],"active":0}"""u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeScreenInfo("""{"monitors":[{"index":0,"x":0,"y":0,"w":10,"h":99999}],"active":0}"""u8));
    }

    [Fact]
    public void Tiles_round_trip_with_exact_layout()
    {
        var tiles = new List<(PixelRect, byte[])> { (new PixelRect(0, 0, 64, 64), [1, 2, 3]), (new PixelRect(64, 0, 36, 10), [4]) };
        var bytes = Messages.EncodeTiles(7, 100, 80, tiles);
        Assert.Equal(10 + 12 + 3 + 12 + 1, bytes.Length);
        Assert.Equal([0, 0, 0, 7, 0, 100, 0, 80, 0, 2], bytes[..10]);
        Assert.Equal([0, 0, 0, 0, 0, 64, 0, 64, 0, 0, 0, 3, 1, 2, 3], bytes[10..25]);

        var u = Messages.DecodeTiles(bytes);
        Assert.Equal(7u, u.FrameNo);
        Assert.Equal(100, u.ScreenWidth);
        Assert.Equal(80, u.ScreenHeight);
        Assert.Equal(2, u.Tiles.Count);
        Assert.Equal(new PixelRect(64, 0, 36, 10), u.Tiles[1].Rect);
        Assert.Equal([4], u.Tiles[1].Jpeg);
    }

    [Fact]
    public void Tiles_rejects_malformed()
    {
        var good = Messages.EncodeTiles(1, 100, 80, [(new PixelRect(0, 0, 10, 10), [1, 2])]);
        // Fazla bayt
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles([.. good, 0]));
        // Eksik bayt
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles(good[..^1]));
        // Sayı uyuşmazlığı
        var badCount = (byte[])good.Clone();
        badCount[9] = 200;
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles(badCount));
        // Ekran dışı karo (x = 95, w = 10 > 100)
        var outside = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(outside.AsSpan(10), 95);
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles(outside));
        // Sıfır genişlik
        var zero = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(zero.AsSpan(14), 0);
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles(zero));
        // Dev uzunluk
        var huge = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(18), uint.MaxValue);
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles(huge));
        // Sıfır ekran
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles([0, 0, 0, 1, 0, 0, 0, 10, 0, 0]));
        Assert.Throws<ProtocolException>(() => Messages.DecodeTiles([0, 0, 0]));
        // Kodlayıcı da ekran dışını reddeder
        Assert.Throws<ArgumentOutOfRangeException>(() => Messages.EncodeTiles(1, 10, 10, [(new PixelRect(5, 5, 10, 10), [1])]));
    }

    [Fact]
    public void Cursor_round_trips_and_validates()
    {
        var plain = Messages.DecodeCursor(Messages.EncodeCursor(new CursorState(-5, 7, false, null)));
        Assert.Equal(new CursorState(-5, 7, false, null), plain);

        var shape = new CursorShape(2, 3, 1, 2, Enumerable.Range(0, 24).Select(i => (byte)i).ToArray());
        var bytes = Messages.EncodeCursor(new CursorState(1, 2, true, shape));
        Assert.Equal(10 + 12 + 24, bytes.Length);
        var d = Messages.DecodeCursor(bytes);
        Assert.True(d.Visible);
        Assert.Equal(shape.Bgra, d.Shape!.Bgra);
        Assert.Equal((2, 3, 1, 2), (d.Shape.Width, d.Shape.Height, d.Shape.HotX, d.Shape.HotY));

        Assert.Throws<ProtocolException>(() => Messages.DecodeCursor(bytes[..^1]));
        var badLen = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(badLen.AsSpan(18), 23);
        Assert.Throws<ProtocolException>(() => Messages.DecodeCursor(badLen));
        var badHot = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(badHot.AsSpan(14), 2);
        Assert.Throws<ProtocolException>(() => Messages.DecodeCursor(badHot));
        var badFlag = (byte[])bytes.Clone();
        badFlag[8] = 2;
        Assert.Throws<ProtocolException>(() => Messages.DecodeCursor(badFlag));
        Assert.Throws<ProtocolException>(() => Messages.DecodeCursor([.. Messages.EncodeCursor(new CursorState(0, 0, true, null)), 1]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Messages.EncodeCursor(new CursorState(0, 0, true, new CursorShape(300, 1, 0, 0, new byte[1200]))));
    }

    [Fact]
    public void Small_binary_messages_round_trip()
    {
        Assert.Equal(0xDEADBEEFu, Messages.DecodeU32(Messages.EncodeU32(0xDEADBEEF)));
        Assert.Equal(ulong.MaxValue - 1, Messages.DecodeU64(Messages.EncodeU64(ulong.MaxValue - 1)));
        Assert.Throws<ProtocolException>(() => Messages.DecodeU32([1, 2, 3]));
        Assert.Throws<ProtocolException>(() => Messages.DecodeU64([1, 2, 3, 4]));
        Messages.DecodeEmpty([]);
        Assert.Throws<ProtocolException>(() => Messages.DecodeEmpty([0]));

        var k = new KeyMessage(0xE01D, true, true);
        Assert.Equal([0xE0, 0x1D, 3], Messages.EncodeKey(k));
        Assert.Equal(k, Messages.DecodeKey(Messages.EncodeKey(k)));
        Assert.Throws<ProtocolException>(() => Messages.DecodeKey([0, 1, 4]));
        Assert.Throws<ProtocolException>(() => Messages.DecodeKey([0, 1]));

        var m = new MouseInput(MouseKind.HWheel, MouseButton.X2, 65535, 1, -120);
        var mb = Messages.EncodeMouse(m);
        Assert.Equal([4, 4, 0xFF, 0xFF, 0, 1, 0xFF, 0x88], mb);
        Assert.Equal(m, Messages.DecodeMouse(mb));
        Assert.Throws<ProtocolException>(() => Messages.DecodeMouse([5, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Throws<ProtocolException>(() => Messages.DecodeMouse([0, 5, 0, 0, 0, 0, 0, 0]));
        Assert.Throws<ProtocolException>(() => Messages.DecodeMouse([0, 0, 0]));

        Assert.Equal(3, Messages.DecodeSelectMonitor(Messages.EncodeSelectMonitor(3)));
        Assert.Throws<ProtocolException>(() => Messages.DecodeSelectMonitor("""{"index":-1}"""u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeSelectMonitor("""{"index":1.5}"""u8));

        Assert.Equal("user", Messages.DecodeClose(Messages.EncodeClose("user")));
        Assert.Equal("unknown", Messages.DecodeClose("""{"reason":"Haha\nfake"}"""u8));
        Assert.Equal("unknown", Messages.DecodeClose("""{}"""u8));
    }

    [Fact]
    public void Text_is_strict_utf8_and_bounded()
    {
        Assert.Equal("ğüşİ€", Messages.DecodeText(Messages.EncodeText("ğüşİ€", 4096), 4096));
        Assert.Throws<ProtocolException>(() => Messages.DecodeText([0xC3, 0x28], 4096));
        Assert.Throws<ProtocolException>(() => Messages.DecodeText(new byte[4097], 4096));
        Assert.Throws<ArgumentOutOfRangeException>(() => Messages.EncodeText(new string('a', 4097), 4096));
        Assert.Throws<EncoderFallbackException>(() => Messages.EncodeText("\uD800", 4096));
    }

    [Fact]
    public void Oversized_json_is_rejected()
    {
        var big = Encoding.UTF8.GetBytes("{\"reason\":\"" + new string('a', 70_000) + "\"}");
        Assert.Throws<ProtocolException>(() => Messages.DecodeClose(big));
    }

    [Fact]
    public void Viewer_text_is_split_on_rune_boundaries()
    {
        string text = string.Concat(Enumerable.Repeat("aé€😀", 1000));
        var chunks = ViewerSession.SplitUtf8(text, 4096).ToList();
        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 4096));
        Assert.Equal(text, string.Concat(chunks.Select(c => Messages.DecodeText(c, 4096))));
    }

    [Fact]
    public void Sanitizer_rules()
    {
        Assert.Equal("?", TextSanitizer.DisplayName(null));
        Assert.Equal("?", TextSanitizer.DisplayName("‮\u0000"));
        Assert.Equal("Ayşe 😀", TextSanitizer.DisplayName("  Ayşe 😀  "));
        Assert.Equal("busy", TextSanitizer.ReasonCode("busy"));
        Assert.Equal("unknown", TextSanitizer.ReasonCode("Busy"));
        Assert.Equal("unknown", TextSanitizer.ReasonCode(new string('a', 33)));
    }

    // ── Kapanış yarışı (S1-8 / flaky DisconnectActiveSession) ────────────────
    // Eski davranış: oturum iptal belirteci süren bir TILES/PING yazmasını yarıda kesiyor, akış "bozuk"
    // işaretleniyor, ardından CLOSE gönderilemiyordu → karşı taraf "user"/"stopped" yerine "connection_lost" görüyordu.
    [Fact]
    public async Task FrameStream_start_cancel_does_not_abort_in_flight_write()
    {
        var gated = new GatedStream();
        await using var w = new FrameStream(gated);
        using var session = new CancellationTokenSource();
        var big = new byte[1000];
        var write = w.WriteAsync(MessageType.Tiles, big, session.Token, CancellationToken.None).AsTask();
        await gated.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await session.CancelAsync(); // oturum kapanıyor; yazma zaten başladı
        gated.Release();
        await write.WaitAsync(TimeSpan.FromSeconds(5)); // yarıda kesilmedi

        // Akış sağlam: CLOSE gönderilebilir.
        await w.WriteAsync(MessageType.Close, Messages.EncodeClose("user"), CancellationToken.None);
        await using var r = new FrameStream(new MemoryStream(gated.Written.ToArray()));
        Assert.Equal(MessageType.Tiles, (await r.ReadAsync(default))!.Value.Type);
        var close = (await r.ReadAsync(default))!.Value;
        Assert.Equal(MessageType.Close, close.Type);
        Assert.Equal("user", Messages.DecodeClose(close.Payload));
    }

    [Fact]
    public async Task FrameStream_start_cancel_before_write_skips_frame_and_keeps_stream()
    {
        var gated = new GatedStream();
        await using var w = new FrameStream(gated);
        var first = w.WriteAsync(MessageType.Ping, Messages.EncodeU64(1), CancellationToken.None).AsTask();
        await gated.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var session = new CancellationTokenSource();
        var queued = w.WriteAsync(MessageType.Tiles, new byte[10], session.Token, CancellationToken.None).AsTask();
        await session.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        gated.Release();
        await first;

        await w.WriteAsync(MessageType.Close, Messages.EncodeClose("stopped"), CancellationToken.None);
        await using var r = new FrameStream(new MemoryStream(gated.Written.ToArray()));
        Assert.Equal(MessageType.Ping, (await r.ReadAsync(default))!.Value.Type);
        Assert.Equal(MessageType.Close, (await r.ReadAsync(default))!.Value.Type);
        Assert.Null(await r.ReadAsync(default));
    }

    [Fact]
    public async Task FrameStream_io_cancel_mid_write_breaks_stream()
    {
        var gated = new GatedStream();
        await using var w = new FrameStream(gated);
        using var io = new CancellationTokenSource();
        var write = w.WriteAsync(MessageType.Tiles, new byte[10], CancellationToken.None, io.Token).AsTask();
        await gated.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await io.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
        await Assert.ThrowsAsync<IOException>(async () =>
            await w.WriteAsync(MessageType.Close, Messages.EncodeClose("user"), CancellationToken.None));
    }

    [Theory]
    [InlineData("connection_lost", "user", "user")]
    [InlineData("timeout", "stopped", "stopped")]
    [InlineData("connection_lost", null, "connection_lost")]
    [InlineData("user", "stopped", "user")]
    [InlineData("protocol", "user", "protocol")]
    public void Peer_close_reason_wins_over_transport_error(string local, string? peer, string expected) =>
        Assert.Equal(expected, FoxiDesk.Core.Session.CloseReasons.PreferPeer(local, peer));

    /// <summary>Yazmayı <see cref="Release"/> çağrılana kadar bekleten akış (belirteç iptaline uyar).</summary>
    private sealed class GatedStream : Stream
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public MemoryStream Written { get; } = new();
        public void Release() => _gate.TrySetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            WriteStarted.TrySetResult();
            await _gate.Task.WaitAsync(ct);
            lock (Written)
                Written.Write(buffer.Span);
        }

        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NonDisposingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (inner)
                inner.Write(buffer, offset, count);
        }
    }
}
