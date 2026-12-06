using System.Collections.Concurrent;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Tests.TestSupport;

/// <summary>Sentetik BGRA kareler üreten yakalayıcı. Her karede farklı bir karoda 16×16'lık blok değişir.</summary>
internal sealed class FakeCapturer : IScreenCapturer
{
    private readonly FakePlatform _owner;
    private byte[] _buf = [];
    private int _w, _h, _counter;
    private bool _first = true;
    private int _displayVersion;

    public FakeCapturer(FakePlatform owner)
    {
        _owner = owner;
        SelectMonitor(0);
    }

    public int SelectedMonitor { get; private set; }

    public IReadOnlyList<MonitorInfo> GetMonitors() => _owner.Monitors;

    public void SelectMonitor(int index)
    {
        var m = _owner.Monitors.First(x => x.Index == index);
        SelectedMonitor = index;
        _w = m.Width;
        _h = m.Height;
        _buf = new byte[_w * _h * 4];
        for (int i = 0; i < _buf.Length; i++)
            _buf[i] = (byte)(i * 7 + index);
        _first = true;
    }

    public CapturedFrame? Capture(TimeSpan timeout)
    {
        // Gerçek yakalayıcılar gibi: ekran ayarları değişince monitörleri yeniden okur (seçili yoksa birincil).
        if (_displayVersion != _owner.DisplayVersion)
        {
            _displayVersion = _owner.DisplayVersion;
            var mons = _owner.Monitors;
            SelectMonitor(mons.Any(m => m.Index == SelectedMonitor) ? SelectedMonitor : mons.First(m => m.Primary).Index);
        }
        if (!_first && !_owner.AutoChange)
        {
            Thread.Sleep(timeout);
            return null;
        }
        Thread.Sleep(_owner.FrameInterval);
        _counter++;
        IReadOnlyList<PixelRect> dirty;
        bool full = _first;
        if (_first)
        {
            _first = false;
            dirty = [];
        }
        else
        {
            int tilesX = (_w + 63) / 64, tilesY = (_h + 63) / 64;
            int t = _counter % (tilesX * tilesY);
            int x = (t % tilesX) * 64 + 8, y = (t / tilesX) * 64 + 8;
            int bw = Math.Min(16, _w - x), bh = Math.Min(16, _h - y);
            for (int yy = y; yy < y + bh; yy++)
                for (int xx = x; xx < x + bw; xx++)
                    for (int c = 0; c < 4; c++)
                        _buf[(yy * _w + xx) * 4 + c] = (byte)(_counter + c);
            dirty = [new PixelRect(x, y, bw, bh)];
        }
        _owner.FramesCaptured++;
        return new CapturedFrame
        {
            Width = _w,
            Height = _h,
            Stride = _w * 4,
            Bgra = _buf,
            DirtyRects = dirty,
            FullFrame = full,
            Cursor = new CursorState(_counter, _counter, true,
                _counter == 1 ? new CursorShape(2, 2, 0, 0, new byte[16]) : null),
        };
    }

    /// <summary>Şu anki tamponun kopyası.</summary>
    public byte[] Snapshot() => (byte[])_buf.Clone();

    public void Dispose()
    {
        _owner.CapturerDisposed = true;
        Interlocked.Increment(ref _owner.CapturersDisposed);
    }
}

/// <summary>
/// JPEG yerine: en küçük geçerli JPEG başlığı (SOI + SOF0, karo boyutuyla) ve ardından dikdörtgenin ham BGRA
/// baytları. Viewer başlık boyutunu denetlediği için başlık gerçek olmalı; gövde doğrulaması kolay kalır.
/// </summary>
internal sealed class RawEncoder : IImageEncoder
{
    public const int HeaderBytes = 15;

    public static byte[] Header(int width, int height) =>
    [
        0xFF, 0xD8,                         // SOI
        0xFF, 0xC0, 0x00, 0x0B, 0x08,       // SOF0, uzunluk 11, 8 bit
        (byte)(height >> 8), (byte)height,
        (byte)(width >> 8), (byte)width,
        0x01, 0x01, 0x11, 0x00,             // 1 bileşen
    ];

    public byte[] EncodeJpeg(ReadOnlySpan<byte> bgra, int stride, PixelRect rect, int quality)
    {
        var result = new byte[HeaderBytes + rect.Width * rect.Height * 4];
        Header(rect.Width, rect.Height).CopyTo(result, 0);
        for (int y = 0; y < rect.Height; y++)
            bgra.Slice((rect.Y + y) * stride + rect.X * 4, rect.Width * 4).CopyTo(result.AsSpan(HeaderBytes + y * rect.Width * 4));
        return result;
    }
}

internal sealed class RecordingInput : IInputInjector
{
    public ConcurrentQueue<string> Events { get; } = new();
    /// <summary>Her fare olayında kullanılan monitör (eşleme doğrulaması için).</summary>
    public ConcurrentQueue<MonitorInfo> MouseMonitors { get; } = new();
    public void Key(ushort scanCode, bool up, bool extended) => Events.Enqueue($"key:{scanCode}:{up}:{extended}");
    public void Text(string text) => Events.Enqueue("text:" + text);
    public void Mouse(MouseInput input, MonitorInfo monitor)
    {
        MouseMonitors.Enqueue(monitor);
        Events.Enqueue($"mouse:{input.Kind}:{input.Button}:{input.X}:{input.Y}:{input.Delta}:m{monitor.Index}");
    }
    public void ReleaseAll() => Events.Enqueue("releaseAll");
}

internal sealed class FakeClipboard : IClipboard
{
    public event Action<string>? TextChanged;
    public ConcurrentQueue<string> Set { get; } = new();
    public void SetText(string text) => Set.Enqueue(text);
    public void RaiseLocalChange(string text) => TextChanged?.Invoke(text);
    public bool HasSubscribers => TextChanged is not null;
}

internal sealed class FakeConsent(Func<ConsentRequest, CancellationToken, Task<ConsentResult>> answer) : IConsentPrompt
{
    public ConcurrentQueue<ConsentRequest> Requests { get; } = new();
    public Func<ConsentRequest, CancellationToken, Task<ConsentResult>> Answer { get; set; } = answer;

    public Task<ConsentResult> AskAsync(ConsentRequest request, CancellationToken ct)
    {
        Requests.Enqueue(request);
        return Answer(request, ct);
    }

    public static FakeConsent Accept(Permissions p) => new((_, _) => Task.FromResult(new ConsentResult(true, p)));
    public static FakeConsent Reject() => new((_, _) => Task.FromResult(new ConsentResult(false, Permissions.None)));
    public static FakeConsent Never() => new(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
}

internal sealed class FakePlatform : IHostPlatform
{
    public FakePlatform(IConsentPrompt consent) => Consent = consent;

    public string LocalName { get; set; } = "HostPC";
    public IReadOnlyList<MonitorInfo> Monitors { get; set; } =
    [
        new MonitorInfo(0, "FAKE0", 0, 0, 256, 192, true),
        new MonitorInfo(1, "FAKE1", 256, 0, 128, 64, false),
    ];
    public volatile bool AutoChange = true;
    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromMilliseconds(5);
    public volatile int FramesCaptured;
    /// <summary>Artınca yakalayıcı <see cref="Monitors"/>'ü yeniden okur (çözünürlük/monitör değişimi benzetimi).</summary>
    public volatile int DisplayVersion;

    public void ChangeDisplay(IReadOnlyList<MonitorInfo> monitors)
    {
        Monitors = monitors;
        DisplayVersion++;
    }
    public volatile bool CapturerDisposed;
    public int CapturersCreated, CapturersDisposed;
    public FakeCapturer? LastCapturer { get; private set; }

    public IScreenCapturer CreateCapturer()
    {
        Interlocked.Increment(ref CapturersCreated);
        return LastCapturer = new FakeCapturer(this);
    }
    public IImageEncoder Encoder { get; } = new RawEncoder();
    public RecordingInput RecordingInput { get; } = new();
    public IInputInjector Input => RecordingInput;
    public FakeClipboard FakeClipboard { get; } = new();
    public IClipboard Clipboard => FakeClipboard;
    public IConsentPrompt Consent { get; }
    public FakeFileReceiver FakeFiles { get; } = new();
    /// <summary>false ise platform dosya almıyor (Files = null).</summary>
    public bool FilesSupported { get; set; } = true;
    /// <summary>Gerçek alıcıyla deneme (Windows testleri); oturum başlamadan önce atanmalı.</summary>
    public IFileReceiver? FilesOverride { get; set; }
    public IFileReceiver? Files => FilesSupported ? FilesOverride ?? FakeFiles : null;
    /// <summary>Faz 7: video kodlayıcı fabrikası (null = yalnızca JPEG karolar).</summary>
    public IVideoEncoderFactory? Video { get; set; }
    /// <summary>S5-2: göz atılabilen kökler (null = indirme yok).</summary>
    public IFileRoots? FileRoots { get; set; }
    /// <summary>S5-2: onay penceresine gelen istekler (FakeConsent ise).</summary>
    public ConsentRequest[] ConsentRequests() => Consent is FakeConsent f ? [.. f.Requests] : [];
}

/// <summary>Bellekte dosya alıcı (S3-2 testleri). Kalıcı dosyalar <see cref="Committed"/>'te, silinenler <see cref="Aborted"/>'ta.</summary>
internal sealed class FakeFileReceiver : IFileReceiver
{
    public ConcurrentQueue<(string Name, long Size, string Sha256)> Begun { get; } = new();
    public ConcurrentDictionary<string, byte[]> Committed { get; } = new();
    public ConcurrentQueue<string> Aborted { get; } = new();
    /// <summary>Devam testi: SHA-256 → önceki denemeden kalan kısmi veri.</summary>
    public ConcurrentDictionary<string, byte[]> Partials { get; } = new();
    /// <summary>Şu anda açık (Commit/Abort edilmemiş) kısmi dosya sayısı.</summary>
    public int Open => Volatile.Read(ref _open);
    /// <summary>Bu kadar bayt yazıldıktan sonra yazma IOException fırlatır (-1: hiç).</summary>
    public long FailWriteAfter { get; set; } = -1;
    /// <summary>Her yazmadan önce beklenecek kapı (yavaş disk benzetimi); null ise beklenmez.</summary>
    public ManualResetEventSlim? WriteGate { get; set; }
    private int _open;

    public IFileSink Begin(string safeName, long size, string sha256Hex)
    {
        Begun.Enqueue((safeName, size, sha256Hex));
        var ms = new GatedStream(this);
        if (Partials.TryRemove(sha256Hex, out var partial))
        {
            ms.Write(partial);
            ms.Position = 0;
        }
        Interlocked.Increment(ref _open);
        return new Sink(this, safeName, ms);
    }

    /// <summary>S5-2: klasör gönderimi — anahtar "a/b/ad".</summary>
    public IFileSink Begin(string safeName, IReadOnlyList<string> safeFolder, long size, string sha256Hex) =>
        Begin(string.Join('/', safeFolder.Append(safeName)), size, sha256Hex);

    private sealed class GatedStream(FakeFileReceiver owner) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            owner.WriteGate?.Wait(TimeSpan.FromSeconds(30));
            if (owner.FailWriteAfter >= 0 && Position + buffer.Length > owner.FailWriteAfter)
                throw new IOException("disk dolu (test)");
            base.Write(buffer);
        }
    }

    private sealed class Sink(FakeFileReceiver owner, string name, MemoryStream data) : IFileSink
    {
        private bool _done;
        public Stream Data => data;

        public string Commit()
        {
            _done = true;
            Interlocked.Decrement(ref owner._open);
            string final = name;
            for (int i = 1; owner.Committed.ContainsKey(final); i++)
                final = Path.GetFileNameWithoutExtension(name) + $" ({i})" + Path.GetExtension(name);
            owner.Committed[final] = data.ToArray();
            return final;
        }

        public void Abort()
        {
            if (_done) return;
            _done = true;
            Interlocked.Decrement(ref owner._open);
            owner.Aborted.Enqueue(name);
        }

        public void Dispose()
        {
            Abort();
            data.Dispose();
        }
    }
}

internal sealed class MemoryAuditLog : IAuditLog
{
    public ConcurrentQueue<AuditEvent> Events { get; } = new();
    public void Write(AuditEvent e) => Events.Enqueue(e);
    public IEnumerable<string> Names => Events.Select(e => e.Event);
}

internal sealed class MemoryKnownHosts : IKnownHosts, IDomainSpnPins
{
    public ConcurrentDictionary<string, byte[]> Hosts { get; } = new();
    public ConcurrentDictionary<string, string> Spns { get; } = new();

    public string? GetDomainSpn(string targetKey) => Spns.TryGetValue(targetKey, out var s) ? s : null;

    public void PinDomainSpn(string targetKey, string spn) => Spns[targetKey] = spn;

    public KnownHostResult Check(string targetId, byte[] spkiSha256, out byte[]? expected)
    {
        if (!Hosts.TryGetValue(targetId, out expected))
            return KnownHostResult.Unknown;
        return expected.AsSpan().SequenceEqual(spkiSha256) ? KnownHostResult.Match : KnownHostResult.Mismatch;
    }

    public void Trust(string targetId, byte[] spkiSha256) => Hosts[targetId] = spkiSha256;
}
