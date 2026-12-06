using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Protocol;

internal sealed record HelloMessage(string Name, string Role, IReadOnlyList<string> Codecs, IReadOnlyList<string> Keyboard)
{
    public static HelloMessage Create(string name, string role) =>
        new(name, role, [ProtocolLimits.CodecJpegTiles], ["scancode", "unicode"]);

    /// <summary>Faz 7: kodek listesiyle (tercih sırası; "jpeg-tiles" her zaman sonda).</summary>
    public static HelloMessage Create(string name, string role, IEnumerable<string>? codecs) =>
        new(name, role, VideoMessages.AdvertisedCodecs(codecs), ["scancode", "unicode"]);

    /// <summary>S4-2 (host → viewer): uzaktan Ctrl+Alt+Del destekleniyor (<c>caps.sas</c>).</summary>
    public bool Sas { get; init; }

    /// <summary>S4-2 (viewer → host): HELLO'dan sonra UNATTENDED_AUTH gelecek (<c>caps.unattended</c>).</summary>
    public bool Unattended { get; init; }

    /// <summary>S5-1: CHAT destekleniyor (<c>caps.chat</c>).</summary>
    public bool Chat { get; init; }

    /// <summary>
    /// S6-3 (viewer → host): katılımsız erişim domain kimliğiyle (<c>caps.domainAuth</c>; <c>caps.unattended</c> ile
    /// birlikte). UNATTENDED_AUTH gönderilmez; host DOMAIN_AUTH_INFO ile başlar (§4.1.2).
    /// </summary>
    public bool DomainAuth { get; init; }

    /// <summary>
    /// Hata avı 2 (viewer → host): viewer'ın ilkesi NTLM'e düşmeye izin veriyor (<c>caps.domainNtlm</c>). Yoksa host,
    /// kendi ilkesi izin verse de <c>Negotiate</c> değil <c>Kerberos</c> ister (viewer Kerberos'u kaybetmesin).
    /// </summary>
    public bool DomainNtlm { get; init; }

    /// <summary>S5-1: çizim destekleniyor (<c>caps.annotate</c>; host: kaplama var, viewer: çizebilir).</summary>
    public bool Annotate { get; init; }

    /// <summary>S7 (viewer → host): VIDEO_STATS ölçümleri gösterilebilir (<c>caps.stats</c>).</summary>
    public bool Stats { get; init; }
}

internal sealed record ConsentMessage(bool Accepted, Permissions Permissions, string? Reason);

internal sealed record ScreenInfoMessage(IReadOnlyList<MonitorInfo> Monitors, int Active);

internal readonly record struct KeyMessage(ushort ScanCode, bool Up, bool Extended);

/// <summary>
/// §4 mesajlarının ikili/JSON kodlaması. Decode* yöntemleri ağdan gelen yükü düşman kabul eder:
/// her sınır ve biçim hatası <see cref="ProtocolException"/> fırlatır.
/// </summary>
internal static class Messages
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // ── HELLO ────────────────────────────────────────────────────────────────
    public static byte[] EncodeHello(HelloMessage m) => JsonSerializer.SerializeToUtf8Bytes(new HelloDto
    {
        V = ProtocolLimits.Version,
        Name = m.Name,
        Role = m.Role,
        Caps = new CapsDto
        {
            Codecs = [.. m.Codecs], Keyboard = [.. m.Keyboard],
            // Yalnızca true iken yazılır: eski sürümlerle bayt düzeyinde aynı HELLO.
            Sas = m.Sas ? true : null,
            Unattended = m.Unattended ? true : null,
            Chat = m.Chat ? true : null,
            Annotate = m.Annotate ? true : null,
            DomainAuth = m.DomainAuth ? true : null,
            Stats = m.Stats ? true : null,
            DomainNtlm = m.DomainNtlm ? true : null,
        },
    }, CoreJsonContext.Default.HelloDto);

    public static HelloMessage DecodeHello(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.HelloDto);
        if (d.V != ProtocolLimits.Version)
            throw new ProtocolException("Desteklenmeyen protokol sürümü.");
        if (d.Role is not (ProtocolLimits.RoleHost or ProtocolLimits.RoleViewer))
            throw new ProtocolException("Geçersiz rol.");
        var codecs = d.Caps?.Codecs ?? [];
        var keyboard = d.Caps?.Keyboard ?? [];
        if (codecs.Count > ProtocolLimits.MaxCapsEntries || keyboard.Count > ProtocolLimits.MaxCapsEntries)
            throw new ProtocolException("Çok fazla yetenek.");
        if (codecs.Any(c => c is null) || keyboard.Any(c => c is null))
            throw new ProtocolException("Geçersiz yetenek.");
        return new HelloMessage(TextSanitizer.DisplayName(d.Name), d.Role, codecs, keyboard)
        {
            Sas = d.Caps?.Sas == true,
            Unattended = d.Caps?.Unattended == true,
            Chat = d.Caps?.Chat == true,
            Annotate = d.Caps?.Annotate == true,
            DomainAuth = d.Caps?.DomainAuth == true,
            Stats = d.Caps?.Stats == true,
            DomainNtlm = d.Caps?.DomainNtlm == true,
        };
    }

    // ── CONSENT ──────────────────────────────────────────────────────────────
    public static byte[] EncodeConsent(ConsentMessage m) => JsonSerializer.SerializeToUtf8Bytes(new ConsentDto
    {
        Accepted = m.Accepted,
        Perms = new PermsDto
        {
            View = m.Permissions.View, Control = m.Permissions.Control, Clipboard = m.Permissions.Clipboard,
            File = m.Permissions.FileTransfer, FileRead = m.Permissions.FileRead,
        },
        Reason = m.Reason,
    }, CoreJsonContext.Default.ConsentDto);

    public static ConsentMessage DecodeConsent(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.ConsentDto);
        if (d.Accepted is not bool accepted)
            throw new ProtocolException("CONSENT.accepted eksik.");
        var perms = accepted && d.Perms is { } pd
            ? new Permissions(pd.View, pd.Control, pd.Clipboard, pd.File, pd.FileRead)
            : Permissions.None;
        return new ConsentMessage(accepted, perms, d.Reason is null ? null : TextSanitizer.ReasonCode(d.Reason));
    }

    // ── SCREEN_INFO ──────────────────────────────────────────────────────────
    public static byte[] EncodeScreenInfo(ScreenInfoMessage m) => JsonSerializer.SerializeToUtf8Bytes(new ScreenInfoDto
    {
        Monitors = [.. m.Monitors.Select(x => new MonitorDto
        {
            Index = x.Index, Name = x.Name, X = x.X, Y = x.Y, W = x.Width, H = x.Height, Primary = x.Primary,
        })],
        Active = m.Active,
    }, CoreJsonContext.Default.ScreenInfoDto);

    public static ScreenInfoMessage DecodeScreenInfo(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.ScreenInfoDto);
        if (d.Monitors is not { Count: > 0 and <= ProtocolLimits.MaxMonitors } list || d.Active is not int active)
            throw new ProtocolException("Geçersiz SCREEN_INFO.");
        var result = new List<MonitorInfo>(list.Count);
        var seen = new HashSet<int>();
        foreach (var m in list)
        {
            if (m is null || m.Index is not int idx || idx < 0 || !seen.Add(idx)
                || m.X is not int x || m.Y is not int y
                || m.W is not (int w and >= 1 and <= ushort.MaxValue)
                || m.H is not (int h and >= 1 and <= ushort.MaxValue))
                throw new ProtocolException("Geçersiz monitör.");
            result.Add(new MonitorInfo(idx, TextSanitizer.DisplayName(m.Name), x, y, w, h, m.Primary));
        }
        if (!seen.Contains(active))
            throw new ProtocolException("Etkin monitör listede yok.");
        return new ScreenInfoMessage(result, active);
    }

    // ── TILES ────────────────────────────────────────────────────────────────
    public static byte[] EncodeTiles(uint frameNo, int screenW, int screenH, IReadOnlyList<(PixelRect Rect, byte[] Data)> tiles)
    {
        if (screenW is < 1 or > ushort.MaxValue || screenH is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(screenW), "Ekran boyutu u16 sınırında olmalı.");
        if (tiles.Count > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(tiles));
        long size = ProtocolLimits.TilesHeaderBytes;
        foreach (var t in tiles)
            size += ProtocolLimits.TileHeaderBytes + t.Data.Length;
        if (size > ProtocolLimits.MaxPayload)
            throw new ArgumentOutOfRangeException(nameof(tiles), "TILES 8 MiB sınırını aşıyor.");

        var buf = new byte[size];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(s, frameNo);
        BinaryPrimitives.WriteUInt16BigEndian(s[4..], (ushort)screenW);
        BinaryPrimitives.WriteUInt16BigEndian(s[6..], (ushort)screenH);
        BinaryPrimitives.WriteUInt16BigEndian(s[8..], (ushort)tiles.Count);
        int o = ProtocolLimits.TilesHeaderBytes;
        foreach (var (r, data) in tiles)
        {
            if (r.IsEmpty || r.X < 0 || r.Y < 0 || r.Right > screenW || r.Bottom > screenH)
                throw new ArgumentOutOfRangeException(nameof(tiles), "Karo ekran dışında.");
            BinaryPrimitives.WriteUInt16BigEndian(s[o..], (ushort)r.X);
            BinaryPrimitives.WriteUInt16BigEndian(s[(o + 2)..], (ushort)r.Y);
            BinaryPrimitives.WriteUInt16BigEndian(s[(o + 4)..], (ushort)r.Width);
            BinaryPrimitives.WriteUInt16BigEndian(s[(o + 6)..], (ushort)r.Height);
            BinaryPrimitives.WriteUInt32BigEndian(s[(o + 8)..], (uint)data.Length);
            o += ProtocolLimits.TileHeaderBytes;
            data.CopyTo(s[o..]);
            o += data.Length;
        }
        return buf;
    }

    public static TileUpdate DecodeTiles(ReadOnlySpan<byte> p)
    {
        if (p.Length < ProtocolLimits.TilesHeaderBytes)
            throw new ProtocolException("TILES kısa.");
        uint frameNo = BinaryPrimitives.ReadUInt32BigEndian(p);
        int w = BinaryPrimitives.ReadUInt16BigEndian(p[4..]);
        int h = BinaryPrimitives.ReadUInt16BigEndian(p[6..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(p[8..]);
        if (w == 0 || h == 0)
            throw new ProtocolException("TILES ekran boyutu sıfır.");
        if ((long)count * ProtocolLimits.TileHeaderBytes > p.Length - ProtocolLimits.TilesHeaderBytes)
            throw new ProtocolException("TILES karo sayısı yükle uyuşmuyor.");

        var tiles = new (PixelRect, byte[])[count];
        int o = ProtocolLimits.TilesHeaderBytes;
        for (int i = 0; i < count; i++)
        {
            if (p.Length - o < ProtocolLimits.TileHeaderBytes)
                throw new ProtocolException("TILES karo başlığı kısa.");
            int x = BinaryPrimitives.ReadUInt16BigEndian(p[o..]);
            int y = BinaryPrimitives.ReadUInt16BigEndian(p[(o + 2)..]);
            int tw = BinaryPrimitives.ReadUInt16BigEndian(p[(o + 4)..]);
            int th = BinaryPrimitives.ReadUInt16BigEndian(p[(o + 6)..]);
            uint len = BinaryPrimitives.ReadUInt32BigEndian(p[(o + 8)..]);
            o += ProtocolLimits.TileHeaderBytes;
            if (tw == 0 || th == 0 || x + tw > w || y + th > h)
                throw new ProtocolException("TILES karo ekran dışında.");
            if (len == 0 || len > (uint)(p.Length - o))
                throw new ProtocolException("TILES karo uzunluğu geçersiz.");
            tiles[i] = (new PixelRect(x, y, tw, th), p.Slice(o, (int)len).ToArray());
            o += (int)len;
        }
        if (o != p.Length)
            throw new ProtocolException("TILES sonunda fazla bayt.");
        return new TileUpdate(frameNo, w, h, tiles);
    }

    /// <summary>
    /// "jpeg-tiles" kodeği için: her karo desteklenen bir JPEG olmalı ve başlığındaki boyut karo dikdörtgeniyle
    /// birebir aynı olmalı. Aksi hâlde <see cref="ProtocolException"/> (viewer bağlantıyı kapatır).
    /// </summary>
    public static void ValidateJpegTiles(TileUpdate u)
    {
        foreach (var (rect, jpeg) in u.Tiles)
        {
            if (!JpegHeader.TryReadFrameSize(jpeg, out int w, out int h))
                throw new ProtocolException("TILES karosu geçerli bir JPEG değil.");
            if (w != rect.Width || h != rect.Height)
                throw new ProtocolException("TILES karosunun JPEG boyutu dikdörtgenle uyuşmuyor.");
        }
    }

    // ── CURSOR ───────────────────────────────────────────────────────────────
    public static byte[] EncodeCursor(CursorState c)
    {
        var shape = c.Shape;
        if (shape is not null)
        {
            if (shape.Width is < 1 or > ProtocolLimits.MaxCursorSize || shape.Height is < 1 or > ProtocolLimits.MaxCursorSize
                || shape.HotX < 0 || shape.HotX >= shape.Width || shape.HotY < 0 || shape.HotY >= shape.Height
                || shape.Bgra.Length != shape.Width * shape.Height * 4)
                throw new ArgumentOutOfRangeException(nameof(c), "Geçersiz imleç şekli.");
        }
        var buf = new byte[10 + (shape is null ? 0 : 12 + shape.Bgra.Length)];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteInt32BigEndian(s, c.X);
        BinaryPrimitives.WriteInt32BigEndian(s[4..], c.Y);
        s[8] = c.Visible ? (byte)1 : (byte)0;
        s[9] = shape is null ? (byte)0 : (byte)1;
        if (shape is not null)
        {
            BinaryPrimitives.WriteUInt16BigEndian(s[10..], (ushort)shape.Width);
            BinaryPrimitives.WriteUInt16BigEndian(s[12..], (ushort)shape.Height);
            BinaryPrimitives.WriteUInt16BigEndian(s[14..], (ushort)shape.HotX);
            BinaryPrimitives.WriteUInt16BigEndian(s[16..], (ushort)shape.HotY);
            BinaryPrimitives.WriteUInt32BigEndian(s[18..], (uint)shape.Bgra.Length);
            shape.Bgra.CopyTo(s[22..]);
        }
        return buf;
    }

    public static CursorState DecodeCursor(ReadOnlySpan<byte> p)
    {
        if (p.Length < 10)
            throw new ProtocolException("CURSOR kısa.");
        int x = BinaryPrimitives.ReadInt32BigEndian(p);
        int y = BinaryPrimitives.ReadInt32BigEndian(p[4..]);
        byte visible = p[8], hasShape = p[9];
        if (visible > 1 || hasShape > 1)
            throw new ProtocolException("CURSOR bayrakları geçersiz.");
        if (hasShape == 0)
        {
            if (p.Length != 10)
                throw new ProtocolException("CURSOR sonunda fazla bayt.");
            return new CursorState(x, y, visible == 1, null);
        }
        if (p.Length < 22)
            throw new ProtocolException("CURSOR şekil başlığı kısa.");
        int w = BinaryPrimitives.ReadUInt16BigEndian(p[10..]);
        int h = BinaryPrimitives.ReadUInt16BigEndian(p[12..]);
        int hx = BinaryPrimitives.ReadUInt16BigEndian(p[14..]);
        int hy = BinaryPrimitives.ReadUInt16BigEndian(p[16..]);
        uint len = BinaryPrimitives.ReadUInt32BigEndian(p[18..]);
        if (w is < 1 or > ProtocolLimits.MaxCursorSize || h is < 1 or > ProtocolLimits.MaxCursorSize
            || hx >= w || hy >= h || len != (uint)(w * h * 4) || p.Length - 22 != len)
            throw new ProtocolException("CURSOR şekli geçersiz.");
        return new CursorState(x, y, visible == 1, new CursorShape(w, h, hx, hy, p[22..].ToArray()));
    }

    // ── Küçük ikili mesajlar ─────────────────────────────────────────────────
    public static byte[] EncodeU32(uint v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        return b;
    }

    public static uint DecodeU32(ReadOnlySpan<byte> p) => p.Length == 4
        ? BinaryPrimitives.ReadUInt32BigEndian(p)
        : throw new ProtocolException("u32 yük bekleniyordu.");

    public static byte[] EncodeU64(ulong v)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(b, v);
        return b;
    }

    public static ulong DecodeU64(ReadOnlySpan<byte> p) => p.Length == 8
        ? BinaryPrimitives.ReadUInt64BigEndian(p)
        : throw new ProtocolException("u64 yük bekleniyordu.");

    public static void DecodeEmpty(ReadOnlySpan<byte> p)
    {
        if (!p.IsEmpty)
            throw new ProtocolException("Boş yük bekleniyordu.");
    }

    public static byte[] EncodeKey(KeyMessage k)
    {
        var b = new byte[3];
        BinaryPrimitives.WriteUInt16BigEndian(b, k.ScanCode);
        b[2] = (byte)((k.Up ? 1 : 0) | (k.Extended ? 2 : 0));
        return b;
    }

    public static KeyMessage DecodeKey(ReadOnlySpan<byte> p)
    {
        if (p.Length != 3)
            throw new ProtocolException("INPUT_KEY uzunluğu geçersiz.");
        byte flags = p[2];
        if ((flags & ~0x03) != 0)
            throw new ProtocolException("INPUT_KEY bayrakları geçersiz.");
        return new KeyMessage(BinaryPrimitives.ReadUInt16BigEndian(p), (flags & 1) != 0, (flags & 2) != 0);
    }

    public static byte[] EncodeMouse(MouseInput m)
    {
        var b = new byte[8];
        b[0] = (byte)m.Kind;
        b[1] = (byte)m.Button;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), m.X);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), m.Y);
        BinaryPrimitives.WriteInt16BigEndian(b.AsSpan(6), m.Delta);
        return b;
    }

    public static MouseInput DecodeMouse(ReadOnlySpan<byte> p)
    {
        if (p.Length != 8)
            throw new ProtocolException("INPUT_MOUSE uzunluğu geçersiz.");
        if (p[0] > (byte)MouseKind.HWheel || p[1] > (byte)MouseButton.X2)
            throw new ProtocolException("INPUT_MOUSE türü/düğmesi geçersiz.");
        return new MouseInput((MouseKind)p[0], (MouseButton)p[1],
            BinaryPrimitives.ReadUInt16BigEndian(p[2..]),
            BinaryPrimitives.ReadUInt16BigEndian(p[4..]),
            BinaryPrimitives.ReadInt16BigEndian(p[6..]));
    }

    /// <summary>UTF-8 metin (INPUT_TEXT, CLIPBOARD). Boş metne izin verilir.</summary>
    public static byte[] EncodeText(string text, int maxBytes)
    {
        var b = StrictUtf8.GetBytes(text);
        if (b.Length > maxBytes)
            throw new ArgumentOutOfRangeException(nameof(text), "Metin sınırı aşıyor.");
        return b;
    }

    public static string DecodeText(ReadOnlySpan<byte> p, int maxBytes)
    {
        if (p.Length > maxBytes)
            throw new ProtocolException("Metin sınırı aşıyor.");
        try { return StrictUtf8.GetString(p); }
        catch (DecoderFallbackException) { throw new ProtocolException("Geçersiz UTF-8."); }
    }

    public static byte[] EncodeSelectMonitor(int index) =>
        JsonSerializer.SerializeToUtf8Bytes(new SelectMonitorDto { Index = index }, CoreJsonContext.Default.SelectMonitorDto);

    public static int DecodeSelectMonitor(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.SelectMonitorDto);
        return d.Index is int i and >= 0 ? i : throw new ProtocolException("Geçersiz monitör indeksi.");
    }

    // ── UNATTENDED_AUTH (S4-2) ───────────────────────────────────────────────
    public static byte[] EncodeUnattendedAuth(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length > ProtocolLimits.MaxUnattendedPasswordChars)
            throw new ArgumentOutOfRangeException(nameof(password), "Şifre uzunluğu geçersiz.");
        return JsonSerializer.SerializeToUtf8Bytes(new UnattendedAuthDto { Password = password }, CoreJsonContext.Default.UnattendedAuthDto);
    }

    public static string DecodeUnattendedAuth(ReadOnlySpan<byte> p)
    {
        if (p.Length > 4 * 1024)
            throw new ProtocolException("UNATTENDED_AUTH çok büyük.");
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.UnattendedAuthDto);
        return d.Password is { Length: > 0 and <= ProtocolLimits.MaxUnattendedPasswordChars } pw
            ? pw
            : throw new ProtocolException("UNATTENDED_AUTH şifresi geçersiz.");
    }

    public static byte[] EncodeClose(string reason) =>
        JsonSerializer.SerializeToUtf8Bytes(new CloseDto { Reason = reason }, CoreJsonContext.Default.CloseDto);

    public static string DecodeClose(ReadOnlySpan<byte> p) =>
        TextSanitizer.ReasonCode(CoreJsonContext.Parse(p, CoreJsonContext.Default.CloseDto).Reason);
}
