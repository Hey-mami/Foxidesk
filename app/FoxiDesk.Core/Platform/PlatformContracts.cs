namespace FoxiDesk.Core.Platform;

// ─────────────────────────────────────────────────────────────────────────────
// SÖZLEŞME: Bu dosyadaki tipler Core (platformdan bağımsız) ile FoxiDesk.Windows
// (Windows'a özel uygulamalar) arasındaki sınırdır. Değiştirmeden önce iki tarafı da güncelle.
// ─────────────────────────────────────────────────────────────────────────────

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public sealed record MonitorInfo(int Index, string Name, int X, int Y, int Width, int Height, bool Primary);

public sealed record CursorShape(int Width, int Height, int HotX, int HotY, byte[] Bgra);

/// <summary>İmleç durumu. Shape yalnızca şekil değiştiğinde dolu gelir.</summary>
public sealed record CursorState(int X, int Y, bool Visible, CursorShape? Shape);

/// <summary>
/// Yakalanmış bir ekran karesi. <see cref="Bgra"/> tamponu yakalayıcıya aittir ve
/// bir sonraki <see cref="IScreenCapturer.Capture"/> çağrısına kadar geçerlidir.
/// </summary>
public sealed class CapturedFrame
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Stride { get; init; }
    public required byte[] Bgra { get; init; }
    /// <summary>Değişen bölgeler. Boşsa ve <see cref="FullFrame"/> true ise tüm ekran değişmiş sayılır.</summary>
    public required IReadOnlyList<PixelRect> DirtyRects { get; init; }
    public bool FullFrame { get; init; }
    public CursorState? Cursor { get; init; }
}

public interface IScreenCapturer : IDisposable
{
    IReadOnlyList<MonitorInfo> GetMonitors();
    void SelectMonitor(int index);
    int SelectedMonitor { get; }
    /// <summary>En fazla <paramref name="timeout"/> kadar yeni kare bekler. Değişiklik yoksa null döner.</summary>
    CapturedFrame? Capture(TimeSpan timeout);
}

public interface IImageEncoder
{
    /// <summary>BGRA tamponundaki <paramref name="rect"/> bölgesini JPEG olarak kodlar.</summary>
    byte[] EncodeJpeg(ReadOnlySpan<byte> bgra, int stride, PixelRect rect, int quality);
}

public enum MouseKind : byte { Move = 0, Down = 1, Up = 2, Wheel = 3, HWheel = 4 }
public enum MouseButton : byte { Left = 0, Right = 1, Middle = 2, X1 = 3, X2 = 4 }

/// <summary>X,Y seçili monitöre göre 0..65535 normalize.</summary>
public readonly record struct MouseInput(MouseKind Kind, MouseButton Button, ushort X, ushort Y, short Delta);

public interface IInputInjector
{
    void Key(ushort scanCode, bool up, bool extended);
    void Text(string text);
    /// <summary><paramref name="monitor"/>: koordinatların ait olduğu monitör.</summary>
    void Mouse(MouseInput input, MonitorInfo monitor);
    void ReleaseAll();
}

public interface IClipboard
{
    /// <summary>Yerel pano metni değişince (kendi yazdığımız değişiklikler hariç) tetiklenir.</summary>
    event Action<string>? TextChanged;
    void SetText(string text);
}

public sealed record Permissions(bool View, bool Control, bool Clipboard)
{
    public static readonly Permissions None = new(false, false, false);
}

public sealed record ConsentRequest(
    string PeerName,
    string PeerFingerprintHex,
    string SecurityCode,
    bool PeerVerified,
    string? PeerOrganization);

public sealed record ConsentResult(bool Accepted, Permissions Permissions);

public interface IConsentPrompt
{
    /// <summary>Host kullanıcısına sorar. Zaman aşımında (30 sn) reddedilmiş sayılır.</summary>
    Task<ConsentResult> AskAsync(ConsentRequest request, CancellationToken ct);
}

/// <summary>Bir host oturumunun ihtiyaç duyduğu platform hizmetleri.</summary>
public interface IHostPlatform
{
    string LocalName { get; }
    IScreenCapturer CreateCapturer();
    IImageEncoder Encoder { get; }
    IInputInjector Input { get; }
    IClipboard Clipboard { get; }
    IConsentPrompt Consent { get; }
}
