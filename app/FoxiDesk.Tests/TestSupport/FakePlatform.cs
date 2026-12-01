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
}

internal sealed class MemoryAuditLog : IAuditLog
{
    public ConcurrentQueue<AuditEvent> Events { get; } = new();
    public void Write(AuditEvent e) => Events.Enqueue(e);
    public IEnumerable<string> Names => Events.Select(e => e.Event);
}

internal sealed class MemoryKnownHosts : IKnownHosts
{
    public ConcurrentDictionary<string, byte[]> Hosts { get; } = new();

    public KnownHostResult Check(string targetId, byte[] spkiSha256, out byte[]? expected)
    {
        if (!Hosts.TryGetValue(targetId, out expected))
            return KnownHostResult.Unknown;
        return expected.AsSpan().SequenceEqual(spkiSha256) ? KnownHostResult.Match : KnownHostResult.Mismatch;
    }

    public void Trust(string targetId, byte[] spkiSha256) => Hosts[targetId] = spkiSha256;
}
