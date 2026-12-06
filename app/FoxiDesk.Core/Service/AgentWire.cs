using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Service;

// S4-2/S4-4: servis (oturum 0, SYSTEM) ↔ kullanıcının konsol oturumundaki iki yardımcı süreç arasındaki adlandırılmış
// kanal (named pipe) protokolü. Ağ protokolünden ayrıdır; yalnızca bu makinede konuşulur. İki rol vardır (S4-4, en az yetki):
//   • yakalama (capture): SYSTEM, arayüzsüz (FoxiDesk.Service.exe --session-capture): ekran yakalama + girdi.
//     Kanal ACL'i yalnızca SYSTEM.
//   • arayüz (ui): oturum açmış KULLANICI (FoxiDesk.exe --session-ui): onay paneli, bant, bildirim alanı, pano.
//     Kanal ACL'i SYSTEM + yalnızca o kullanıcının SID'i.
// Her rol yalnızca kendi mesajlarını gönderip alabilir; aykırı tür → kanal kapanır. İki taraf da gelen her mesajı
// doğrular (PLAN.md §5 kural 9).
//
// Çerçeve: [u32 BE uzunluk][u8 tip][u32 BE sıra][yük]; uzunluk = 5 + len(yük).
// İstek/yanıt: yanıt isteğin sıra numarasını taşır. Bildirimlerde sıra = 0.

/// <summary>S4-4: servise bağlanan yardımcı sürecin rolü.</summary>
public enum AgentRole
{
    /// <summary>SYSTEM, arayüzsüz: yakalama + girdi (giriş masaüstünü izler; oturum açma ekranı ve UAC dahil).</summary>
    Capture = 1,
    /// <summary>Oturum açmış kullanıcı: onay paneli, bant, bildirim alanı simgesi, pano.</summary>
    Ui = 2,
}

public static class AgentRoleExtensions
{
    /// <summary>HELLO'daki rol adı ("capture" | "ui"); loglarda da kullanılır.</summary>
    public static string WireName(this AgentRole role) => AgentCodec.RoleName(role);
}

internal enum AgentMessage : byte
{
    /// <summary>A→S (ilk mesaj): JSON {v, pid, session, role}.</summary>
    Hello = 0x01,
    /// <summary>S→A: JSON {v}.</summary>
    Welcome = 0x02,
    // ── Yakalama rolü ──
    /// <summary>S→A istek (boş) → <see cref="Monitors"/>.</summary>
    GetMonitors = 0x10,
    /// <summary>A→S yanıt: SCREEN_INFO JSON'u (monitörler + seçili).</summary>
    Monitors = 0x11,
    /// <summary>S→A istek: u32 indeks → Ok.</summary>
    SelectMonitor = 0x12,
    /// <summary>S→A istek (boş) → Ok: yakalayıcıyı (yeniden) oluştur; sonraki kare tam kare olur.</summary>
    CaptureOpen = 0x13,
    /// <summary>S→A bildirim: yakalayıcıyı kapat.</summary>
    CaptureClose = 0x14,
    /// <summary>S→A istek: u32 zaman aşımı (ms) → <see cref="Frame"/> veya <see cref="NoFrame"/>.</summary>
    CaptureNext = 0x15,
    Frame = 0x16,
    NoFrame = 0x17,
    /// <summary>S→A bildirim: INPUT_KEY yükü.</summary>
    Key = 0x20,
    /// <summary>S→A bildirim: INPUT_MOUSE yükü + monitör (u16 indeks, i32 x, i32 y, i32 w, i32 h).</summary>
    Mouse = 0x21,
    /// <summary>S→A bildirim: UTF-8 metin (≤ 4 KiB).</summary>
    Text = 0x22,
    ReleaseAll = 0x23,
    // ── Arayüz rolü ──
    /// <summary>S→A bildirim: UTF-8 (≤ 1 MiB).</summary>
    ClipboardSet = 0x30,
    /// <summary>A→S bildirim: yerel pano değişti, UTF-8 (≤ 1 MiB).</summary>
    ClipboardChanged = 0x31,
    /// <summary>S→A bildirim: u8 (1 = pano değişikliklerini bildir, 0 = bildirme).</summary>
    ClipboardWatch = 0x32,
    /// <summary>S→A istek: JSON onay isteği → <see cref="ConsentAnswer"/>.</summary>
    ConsentAsk = 0x40,
    ConsentAnswer = 0x41,
    /// <summary>S→A bildirim: u32 (iptal edilen ConsentAsk'in sırası).</summary>
    ConsentCancel = 0x42,
    /// <summary>S5-3 S→A istek: UTF-8 karşı taraf adı → <see cref="RestartAnswer"/> (u8: 1 = evet).</summary>
    RestartAsk = 0x43,
    RestartAnswer = 0x44,
    /// <summary>S5-3 S→A bildirim: u32 (iptal edilen RestartAsk'in sırası).</summary>
    RestartCancel = 0x45,
    /// <summary>S→A bildirim: JSON oturum bilgisi → ajan her zaman üstte bandı gösterir.</summary>
    SessionStarted = 0x50,
    /// <summary>S→A bildirim: JSON {reason} → bant kapanır.</summary>
    SessionEnded = 0x51,
    /// <summary>A→S bildirim (boş): kullanıcı banttaki "Bağlantıyı kes"e bastı.</summary>
    DisconnectRequest = 0x52,
    /// <summary>S5-3 S→A bildirim (boş): bilgisayarı kilitle (LockWorkStation kullanıcının oturumunda çağrılmalı).</summary>
    LockWorkstation = 0x53,
    Ok = 0x7E,
    /// <summary>Yanıt: JSON {code}.</summary>
    Error = 0x7F,
}

internal readonly record struct AgentFrame(AgentMessage Type, uint Seq, byte[] Payload);

internal static class AgentLimits
{
    /// <summary>2: HELLO'da rol (S4-4).</summary>
    public const int Version = 2;
    public const int HeaderBytes = 9;
    /// <summary>En büyük ekran kenarı (piksel) — 8K.</summary>
    public const int MaxScreenEdge = 8192;
    /// <summary>En büyük çerçeve: tam 8K BGRA kare + başlıklar.</summary>
    public const int MaxFrameLength = MaxScreenEdge * MaxScreenEdge * 4 + 1024 * 1024;
    /// <summary>Kare dışındaki mesajların üst sınırı.</summary>
    public const int MaxControlPayload = ProtocolLimits.MaxClipboardBytes + 1024;
    public const int MaxDirtyRects = 1024;
}

/// <summary>Kanal protokolü ihlali; bağlantı kapatılır.</summary>
internal sealed class AgentProtocolException(string message) : Exception(message);

/// <summary>
/// Çerçeveli, çift yönlü istek/yanıt kanalı. Tek okuyucu (<see cref="RunAsync"/>), yazmalar tek bir yazıcı
/// görevinde sıralanır (çağıran engellenmez; kuyruk doluysa bildirim düşürülür, istek hata alır).
/// </summary>
internal sealed class AgentChannel : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly Channel<AgentFrame> _out = Channel.CreateBounded<AgentFrame>(new BoundedChannelOptions(1024)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly Dictionary<uint, TaskCompletionSource<AgentFrame>> _pending = [];
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _writer;
    private uint _seq;
    private int _disposed;

    private readonly Func<AgentMessage, bool> _accept;
    private readonly bool _allowFrames;

    /// <param name="accept">Karşı taraftan kabul edilen mesaj türleri (rol kuralı, S4-4). Diğer her tür, yükü okunmadan
    ///   protokol ihlalidir.</param>
    /// <param name="allowFrames">Büyük kare yanıtları (<see cref="AgentMessage.Frame"/>, en fazla 8K BGRA) kabul edilsin mi.
    ///   Yalnızca servisin SYSTEM yakalama kanalında true; kullanıcı kanalında en fazla <see cref="AgentLimits.MaxControlPayload"/>.</param>
    public AgentChannel(Stream stream, Func<AgentMessage, bool> accept, bool allowFrames = false)
    {
        _stream = stream;
        _accept = accept;
        _allowFrames = allowFrames;
        _writer = Task.Run(WriteLoopAsync);
    }

    public CancellationToken Lifetime => _cts.Token;

    /// <summary>Gelen istek veya bildirim (yanıtlar burada görünmez). Okuma iş parçacığından çağrılır.</summary>
    public Func<AgentFrame, ValueTask>? OnMessage { get; set; }

    /// <summary>Okuma döngüsü; karşı taraf kapatınca veya hata olunca biter (bekleyen istekler hata alır).</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        var header = new byte[AgentLimits.HeaderBytes];
        try
        {
            while (true)
            {
                int got;
                try
                {
                    got = await _stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, linked.Token)
                        .ConfigureAwait(false);
                }
                catch (IOException) when (!linked.IsCancellationRequested)
                {
                    // Çerçeve sınırında karşı taraf gitti (Windows'ta kapanış çoğu zaman "connection reset" / "pipe is
                    // broken" olarak gelir): temiz kapanışla aynı anlam. Bekleyen istekler finally'de hata alır.
                    return;
                }
                if (got == 0)
                    return;
                if (got < header.Length)
                    throw new EndOfStreamException();
                uint len = BinaryPrimitives.ReadUInt32BigEndian(header);
                if (len < 5 || len > AgentLimits.MaxFrameLength)
                    throw new AgentProtocolException("Geçersiz kanal çerçeve uzunluğu.");
                var type = (AgentMessage)header[4];
                uint seq = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(5));
                if (!_accept(type))
                    throw new AgentProtocolException("Bu kanalda beklenmeyen mesaj türü.");
                if (!(_allowFrames && type == AgentMessage.Frame) && len - 5 > AgentLimits.MaxControlPayload)
                    throw new AgentProtocolException("Kanal mesajı çok büyük.");
                var payload = len == 5 ? [] : new byte[len - 5];
                if (payload.Length > 0)
                    await _stream.ReadExactlyAsync(payload, linked.Token).ConfigureAwait(false);
                var frame = new AgentFrame(type, seq, payload);

                if (IsResponse(type))
                {
                    TaskCompletionSource<AgentFrame>? tcs;
                    lock (_lock)
                    {
                        if (_pending.Remove(seq, out tcs) is false)
                            tcs = null;
                    }
                    // Beklenmeyen yanıt (zaman aşımına uğramış istek) yok sayılır.
                    tcs?.TrySetResult(frame);
                    continue;
                }
                if (OnMessage is { } handler)
                    await handler(frame).ConfigureAwait(false);
            }
        }
        finally
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            FailPending();
        }
    }

    private static bool IsResponse(AgentMessage t) =>
        t is AgentMessage.Monitors or AgentMessage.Frame or AgentMessage.NoFrame or AgentMessage.ConsentAnswer
            or AgentMessage.RestartAnswer or AgentMessage.Ok or AgentMessage.Error;

    /// <summary>Bildirim gönderir (sıra 0). Kanal kapalıysa veya kuyruk doluysa false (mesaj düşer).</summary>
    public bool Notify(AgentMessage type, byte[] payload) => Notify(type, 0, payload);

    public bool Notify(AgentMessage type, uint seq, byte[] payload)
    {
        if (_cts.IsCancellationRequested)
            return false;
        return _out.Writer.TryWrite(new AgentFrame(type, seq, payload));
    }

    /// <summary>Yanıt gönderir (isteğin sırasıyla).</summary>
    public bool Reply(AgentFrame request, AgentMessage type, byte[] payload) => Notify(type, request.Seq, payload);

    /// <summary>İstek gönderir ve yanıtı bekler. Kanal kapanırsa <see cref="IOException"/>, süre dolarsa <see cref="TimeoutException"/>.</summary>
    public async Task<AgentFrame> RequestAsync(AgentMessage type, byte[] payload, TimeSpan timeout, CancellationToken ct,
        Action<uint>? sent = null)
    {
        var tcs = new TaskCompletionSource<AgentFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint seq;
        lock (_lock)
        {
            if (_cts.IsCancellationRequested)
                throw new IOException("Ajan kanalı kapalı.");
            do { seq = ++_seq; } while (seq == 0 || _pending.ContainsKey(seq));
            _pending[seq] = tcs;
        }
        try
        {
            if (!_out.Writer.TryWrite(new AgentFrame(type, seq, payload)))
                throw new IOException("Ajan kanalı kapalı veya dolu.");
            sent?.Invoke(seq);
            var reply = await tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
            if (reply.Type == AgentMessage.Error)
                throw new AgentRemoteException(AgentCodec.DecodeError(reply.Payload));
            return reply;
        }
        finally
        {
            lock (_lock)
                _pending.Remove(seq);
        }
    }

    private void FailPending()
    {
        TaskCompletionSource<AgentFrame>[] all;
        lock (_lock)
        {
            all = [.. _pending.Values];
            _pending.Clear();
        }
        foreach (var t in all)
            t.TrySetException(new IOException("Ajan kanalı kapandı."));
    }

    private async Task WriteLoopAsync()
    {
        var header = new byte[AgentLimits.HeaderBytes];
        try
        {
            await foreach (var f in _out.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(5 + f.Payload.Length));
                header[4] = (byte)f.Type;
                BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(5), f.Seq);
                await _stream.WriteAsync(header, _cts.Token).ConfigureAwait(false);
                if (f.Payload.Length > 0)
                    await _stream.WriteAsync(f.Payload, _cts.Token).ConfigureAwait(false);
                if (_out.Reader.Count == 0)
                    await _stream.FlushAsync(_cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            FailPending();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _out.Writer.TryComplete();
        // Kuyruktaki son mesajların (ör. SessionEnded) yazılmasına kısa bir süre tanı.
        try { await _writer.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); }
        catch (TimeoutException) { }
        await _cts.CancelAsync().ConfigureAwait(false);
        try { await _writer.ConfigureAwait(false); }
        catch (Exception ex) { CoreLog.Warn("agent channel writer failed", ex); }
        FailPending();
        await _stream.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}

/// <summary>Karşı taraf isteği hata koduyla yanıtladı.</summary>
internal sealed class AgentRemoteException(string code) : Exception("Ajan hatası: " + code)
{
    public string Code { get; } = code;
}

internal sealed class AgentHelloDto
{
    public int? V { get; set; }
    public int? Pid { get; set; }
    public int? Session { get; set; }
    public string? Role { get; set; }
}

internal sealed class AgentErrorDto
{
    public string? Code { get; set; }
}

internal sealed class AgentConsentAskDto
{
    public string? PeerName { get; set; }
    public string? Fingerprint { get; set; }
    public string? SecurityCode { get; set; }
    public bool Verified { get; set; }
    public string? Organization { get; set; }
    public bool OfferAllowlist { get; set; }
    /// <summary>S6-2: ilke "Dosya gönderebilir"i yasaklıyor (eski ajanlarda alan yok = sunulur).</summary>
    public bool NoFileTransfer { get; set; }
}

internal sealed class AgentConsentAnswerDto
{
    public bool? Accepted { get; set; }
    public PermsDto? Perms { get; set; }
    public bool AllowUnattended { get; set; }
}

internal sealed class AgentSessionDto
{
    public string? PeerName { get; set; }
    public string? Fingerprint { get; set; }
    public string? SecurityCode { get; set; }
    public PermsDto? Perms { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public bool Unattended { get; set; }
    /// <summary>S6-3: doğrulanmış domain kullanıcısı (ALAN\ad); bant bunu gösterir.</summary>
    public string? DomainUser { get; set; }
    public string? Reason { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    MaxDepth = 8,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(AgentHelloDto))]
[JsonSerializable(typeof(AgentErrorDto))]
[JsonSerializable(typeof(AgentConsentAskDto))]
[JsonSerializable(typeof(AgentConsentAnswerDto))]
[JsonSerializable(typeof(AgentSessionDto))]
internal sealed partial class AgentJsonContext : JsonSerializerContext;

/// <summary>Kanal mesajlarının kodlaması; Decode* her hatada <see cref="AgentProtocolException"/> fırlatır.</summary>
internal static class AgentCodec
{
    private static T Parse<T>(ReadOnlySpan<byte> p, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : class
    {
        if (p.Length > ProtocolLimits.MaxJsonBytes)
            throw new AgentProtocolException("JSON çok büyük.");
        try
        {
            return JsonSerializer.Deserialize(p, info) ?? throw new AgentProtocolException("JSON null.");
        }
        catch (JsonException)
        {
            throw new AgentProtocolException("Geçersiz JSON.");
        }
    }

    public static byte[] EncodeHello(int pid, int session, AgentRole role) =>
        JsonSerializer.SerializeToUtf8Bytes(new AgentHelloDto { V = AgentLimits.Version, Pid = pid, Session = session, Role = RoleName(role) },
            AgentJsonContext.Default.AgentHelloDto);

    public static (int Pid, int Session, AgentRole Role) DecodeHello(ReadOnlySpan<byte> p)
    {
        var d = Parse(p, AgentJsonContext.Default.AgentHelloDto);
        if (d.V != AgentLimits.Version || d.Pid is not int pid || pid <= 0 || d.Session is not int s || s < 0)
            throw new AgentProtocolException("Geçersiz ajan HELLO.");
        AgentRole role = d.Role switch
        {
            "capture" => AgentRole.Capture,
            "ui" => AgentRole.Ui,
            _ => throw new AgentProtocolException("Geçersiz ajan rolü."),
        };
        return (pid, s, role);
    }

    public static string RoleName(AgentRole role) => role switch
    {
        AgentRole.Capture => "capture",
        AgentRole.Ui => "ui",
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };

    /// <summary>Servis → <paramref name="role"/> yönünde gönderilebilen istek/bildirimler (yanıtlar hariç).</summary>
    public static bool ServiceMaySend(AgentRole role, AgentMessage type) => role switch
    {
        AgentRole.Capture => type is AgentMessage.GetMonitors or AgentMessage.SelectMonitor or AgentMessage.CaptureOpen
            or AgentMessage.CaptureClose or AgentMessage.CaptureNext or AgentMessage.Key or AgentMessage.Mouse
            or AgentMessage.Text or AgentMessage.ReleaseAll,
        AgentRole.Ui => type is AgentMessage.ClipboardSet or AgentMessage.ClipboardWatch or AgentMessage.ConsentAsk
            or AgentMessage.ConsentCancel or AgentMessage.SessionStarted or AgentMessage.SessionEnded
            or AgentMessage.RestartAsk or AgentMessage.RestartCancel or AgentMessage.LockWorkstation,
        _ => false,
    };

    /// <summary><paramref name="role"/> → servis yönünde gönderilebilen bildirimler (HELLO ve yanıtlar hariç).</summary>
    public static bool AgentMaySend(AgentRole role, AgentMessage type) => role switch
    {
        AgentRole.Ui => type is AgentMessage.ClipboardChanged or AgentMessage.DisconnectRequest,
        _ => false,
    };

    /// <summary><paramref name="role"/>'ün servise gönderebileceği yanıt türleri.</summary>
    public static bool AgentMayReply(AgentRole role, AgentMessage type) => role switch
    {
        AgentRole.Capture => type is AgentMessage.Monitors or AgentMessage.Frame or AgentMessage.NoFrame
            or AgentMessage.Ok or AgentMessage.Error,
        AgentRole.Ui => type is AgentMessage.ConsentAnswer or AgentMessage.RestartAnswer or AgentMessage.Error,
        _ => false,
    };

    public static byte[] EncodeError(string code) =>
        JsonSerializer.SerializeToUtf8Bytes(new AgentErrorDto { Code = code }, AgentJsonContext.Default.AgentErrorDto);

    public static string DecodeError(ReadOnlySpan<byte> p)
    {
        try { return TextSanitizer.ReasonCode(Parse(p, AgentJsonContext.Default.AgentErrorDto).Code); }
        catch (AgentProtocolException) { return "unknown"; }
    }

    public static byte[] EncodeU32(uint v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        return b;
    }

    public static uint DecodeU32(ReadOnlySpan<byte> p) => p.Length == 4
        ? BinaryPrimitives.ReadUInt32BigEndian(p)
        : throw new AgentProtocolException("u32 bekleniyordu.");

    public static byte[] EncodeMouse(MouseInput m, MonitorInfo mon)
    {
        var b = new byte[8 + 18];
        Messages.EncodeMouse(m).CopyTo(b, 0);
        var s = b.AsSpan(8);
        BinaryPrimitives.WriteUInt16BigEndian(s, (ushort)Math.Clamp(mon.Index, 0, ushort.MaxValue));
        BinaryPrimitives.WriteInt32BigEndian(s[2..], mon.X);
        BinaryPrimitives.WriteInt32BigEndian(s[6..], mon.Y);
        BinaryPrimitives.WriteInt32BigEndian(s[10..], mon.Width);
        BinaryPrimitives.WriteInt32BigEndian(s[14..], mon.Height);
        return b;
    }

    public static (MouseInput Input, MonitorInfo Monitor) DecodeMouse(ReadOnlySpan<byte> p)
    {
        if (p.Length != 26)
            throw new AgentProtocolException("Mouse uzunluğu geçersiz.");
        MouseInput m;
        try { m = Messages.DecodeMouse(p[..8]); }
        catch (ProtocolException) { throw new AgentProtocolException("Mouse geçersiz."); }
        var s = p[8..];
        int index = BinaryPrimitives.ReadUInt16BigEndian(s);
        int x = BinaryPrimitives.ReadInt32BigEndian(s[2..]), y = BinaryPrimitives.ReadInt32BigEndian(s[6..]);
        int w = BinaryPrimitives.ReadInt32BigEndian(s[10..]), h = BinaryPrimitives.ReadInt32BigEndian(s[14..]);
        if (w is < 1 or > ushort.MaxValue || h is < 1 or > ushort.MaxValue)
            throw new AgentProtocolException("Monitör boyutu geçersiz.");
        return (m, new MonitorInfo(index, "", x, y, w, h, false));
    }

    public static byte[] EncodeConsentAsk(ConsentRequest r) => JsonSerializer.SerializeToUtf8Bytes(new AgentConsentAskDto
    {
        PeerName = r.PeerName,
        Fingerprint = r.PeerFingerprintHex,
        SecurityCode = r.SecurityCode,
        Verified = r.PeerVerified,
        Organization = r.PeerOrganization,
        OfferAllowlist = r.OfferUnattendedAllowlist,
        NoFileTransfer = !r.OfferFileTransfer,
    }, AgentJsonContext.Default.AgentConsentAskDto);

    public static ConsentRequest DecodeConsentAsk(ReadOnlySpan<byte> p)
    {
        var d = Parse(p, AgentJsonContext.Default.AgentConsentAskDto);
        if (!ServiceConfigJson.IsSpkiHex(d.Fingerprint) || d.SecurityCode is not { Length: <= 16 } code)
            throw new AgentProtocolException("Geçersiz onay isteği.");
        return new ConsentRequest(TextSanitizer.DisplayName(d.PeerName), d.Fingerprint!.ToLowerInvariant(), code, d.Verified,
            d.Organization is null ? null : TextSanitizer.DisplayName(d.Organization), d.OfferAllowlist,
            OfferFileTransfer: !d.NoFileTransfer);
    }

    public static byte[] EncodeConsentAnswer(ConsentResult r) => JsonSerializer.SerializeToUtf8Bytes(new AgentConsentAnswerDto
    {
        Accepted = r.Accepted,
        Perms = Perms(r.Permissions),
        AllowUnattended = r.Accepted && r.AllowUnattended,
    }, AgentJsonContext.Default.AgentConsentAnswerDto);

    public static ConsentResult DecodeConsentAnswer(ReadOnlySpan<byte> p)
    {
        var d = Parse(p, AgentJsonContext.Default.AgentConsentAnswerDto);
        if (d.Accepted is not bool accepted)
            throw new AgentProtocolException("Geçersiz onay yanıtı.");
        if (!accepted)
            return new ConsentResult(false, Permissions.None);
        var pd = d.Perms ?? new PermsDto();
        // Görüntüleme her kabulde açıktır (onay paneli kuralı).
        return new ConsentResult(true, new Permissions(true, pd.Control, pd.Clipboard, pd.File), d.AllowUnattended);
    }

    public static byte[] EncodeSessionStarted(Net.SessionInfo s) => JsonSerializer.SerializeToUtf8Bytes(new AgentSessionDto
    {
        PeerName = s.PeerName,
        Fingerprint = s.PeerFingerprintHex,
        SecurityCode = s.SecurityCode,
        Perms = Perms(s.Permissions),
        StartedAt = s.StartedAt,
        Unattended = s.Unattended,
        DomainUser = s.DomainUser,
    }, AgentJsonContext.Default.AgentSessionDto);

    public static Net.SessionInfo DecodeSessionStarted(ReadOnlySpan<byte> p)
    {
        var d = Parse(p, AgentJsonContext.Default.AgentSessionDto);
        if (!ServiceConfigJson.IsSpkiHex(d.Fingerprint) || d.SecurityCode is not { Length: <= 16 } code || d.StartedAt is not { } at)
            throw new AgentProtocolException("Geçersiz oturum bilgisi.");
        var pd = d.Perms ?? new PermsDto();
        return new Net.SessionInfo("service", TextSanitizer.DisplayName(d.PeerName), d.Fingerprint!.ToLowerInvariant(), code,
            new Permissions(pd.View, pd.Control, pd.Clipboard, pd.File), at)
        {
            Unattended = d.Unattended,
            DomainUser = d.DomainUser is { Length: > 0 } du ? TextSanitizer.DisplayName(du, 256) : null,
        };
    }

    public static byte[] EncodeSessionEnded(string reason) => JsonSerializer.SerializeToUtf8Bytes(new AgentSessionDto { Reason = reason },
        AgentJsonContext.Default.AgentSessionDto);

    public static string DecodeSessionEnded(ReadOnlySpan<byte> p) =>
        TextSanitizer.ReasonCode(Parse(p, AgentJsonContext.Default.AgentSessionDto).Reason);

    private static PermsDto Perms(Permissions p) =>
        new() { View = p.View, Control = p.Control, Clipboard = p.Clipboard, File = p.FileTransfer };

    public static string DecodeText(ReadOnlySpan<byte> p, int max)
    {
        try { return Messages.DecodeText(p, max); }
        catch (ProtocolException) { throw new AgentProtocolException("Metin geçersiz."); }
    }
}
