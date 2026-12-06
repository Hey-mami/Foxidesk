using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Session;

/// <summary>
/// S6-0: ajan genelinde girdi kontrolü olan (Control izinli, başlamış) oturum sayısı. Bir oturum bittiğinde yalnızca SON
/// kontrol oturumu genel "hepsini bırak" yapar; diğerleri yalnızca kendi basılı tuş/düğmelerini bırakır (bir izleyicinin
/// ayrılması diğerinin basılı tuttuğu tuşları bırakmasın).
/// </summary>
internal sealed class ControlSessionCounter
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Enter() => Interlocked.Increment(ref _count);

    /// <returns>Bu çağrıyla son kontrol oturumu çıktı.</returns>
    public bool Leave() => Interlocked.Decrement(ref _count) == 0;
}

/// <summary>S6-0: oturum başına basılı tuş/fare düğmesi takibi ve oturum sonunda yalnızca kendi girdisini bırakma.</summary>
internal sealed partial class HostSession
{
    private readonly Lock _heldLock = new();
    private readonly HashSet<(ushort Scan, bool Extended)> _heldKeys = [];
    private readonly HashSet<MouseButton> _heldButtons = [];
    private ushort _lastMouseX, _lastMouseY;
    private bool _controlEntered;

    /// <summary>Ajanın paylaşılan kontrol oturumu sayacı. null: bu oturum tek başınadır (testler, servis modu).</summary>
    internal ControlSessionCounter? ControlSessions { get; init; }

    /// <summary>Oturum Control izniyle başladı (CONSENT sonrası).</summary>
    private void EnterControl()
    {
        if (_controlEntered)
            return;
        _controlEntered = true;
        ControlSessions?.Enter();
    }

    private void TrackKey(ushort scan, bool up, bool extended)
    {
        lock (_heldLock)
        {
            if (up)
                _heldKeys.Remove((scan, extended));
            else if (_heldKeys.Count < 256)
                _heldKeys.Add((scan, extended));
        }
    }

    private void TrackMouse(MouseInput m)
    {
        lock (_heldLock)
        {
            _lastMouseX = m.X;
            _lastMouseY = m.Y;
            if (m.Kind == MouseKind.Down)
                _heldButtons.Add(m.Button);
            else if (m.Kind == MouseKind.Up)
                _heldButtons.Remove(m.Button);
        }
    }

    /// <summary>Başka bir kontrol oturumu da etkin mi (o zaman genel "hepsini bırak" yapılmaz).</summary>
    private bool OtherControlSessions => ControlSessions is { } c && c.Count > (_controlEntered ? 1 : 0);

    /// <summary>
    /// Viewer'ın RELEASE_ALL isteği: tek kontrol oturumuysak genel bırakma (izlenmeyen takılı tuşlar dahil); başka kontrol
    /// oturumu varsa yalnızca bu oturumun basılı tuttukları.
    /// </summary>
    private void ReleaseRequested()
    {
        if (OtherControlSessions)
            ReleaseOwnHeld();
        else
        {
            ClearHeld();
            Inject(_platform.Input.ReleaseAll);
        }
    }

    /// <summary>Oturum sonu (yalnızca Control izni olduysa).</summary>
    private void ReleaseInputOnEnd()
    {
        bool last = _controlEntered ? ControlSessions?.Leave() ?? true : !OtherControlSessions;
        _controlEntered = false;
        if (last)
        {
            ClearHeld();
            try { _platform.Input.ReleaseAll(); }
            catch (Exception ex) { CoreLog.Warn("ReleaseAll failed", ex); }
        }
        else
        {
            ReleaseOwnHeld();
        }
    }

    private void ClearHeld()
    {
        lock (_heldLock)
        {
            _heldKeys.Clear();
            _heldButtons.Clear();
        }
    }

    private void ReleaseOwnHeld()
    {
        (ushort Scan, bool Extended)[] keys;
        MouseButton[] buttons;
        ushort x, y;
        lock (_heldLock)
        {
            keys = [.. _heldKeys];
            buttons = [.. _heldButtons];
            x = _lastMouseX;
            y = _lastMouseY;
            _heldKeys.Clear();
            _heldButtons.Clear();
        }
        foreach (var (scan, ext) in keys)
            Inject(() => _platform.Input.Key(scan, true, ext));
        if (buttons.Length > 0 && _monitor is { } mon)
        {
            foreach (var b in buttons)
                Inject(() => _platform.Input.Mouse(new MouseInput(MouseKind.Up, b, x, y, 0), mon));
        }
    }
}
