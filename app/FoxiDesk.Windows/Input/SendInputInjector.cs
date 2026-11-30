using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FoxiDesk.Windows.Input;

/// <summary>
/// SendInput ile klavye/fare girdisi. Basılı tuş ve düğmeleri izler; <see cref="ReleaseAll"/> hepsini bırakır.
/// Ağdan gelen değerler düşman kabul edilir: geçersiz tür/düğme yok sayılır.
/// Not: Normal yetkiyle çalışan süreç yönetici pencerelerine girdi gönderemez (UIPI); SendInput sessizce 0 döner.
/// NumLock / Pause: ikisi de scancode 0x45 ile gelir. Windows, WM_KEYDOWN lParam'ında NumLock'u "extended" (0x45 + bit 24),
/// Pause'u extended olmadan (donanımda E1 1D 45) bildirir. KEYEVENTF_SCANCODE ile aynen geri gönderilince klavye sürücüsü
/// tablosu tersini üretir: düz 0x45 → VK_NUMLOCK, E0 45 → (Pause değil). Bu yüzden bu iki tuş sanal tuş kodu (wVk) ile
/// gönderilir: (0x45, extended) → VK_NUMLOCK (+EXTENDEDKEY), (0x45, extended değil) → VK_PAUSE.
/// </summary>
public sealed class SendInputInjector : IInputInjector
{
    private const int MaxTextLength = 4096;
    private const ushort ScanEnter = 0x1C;
    private const ushort ScanTab = 0x0F;
    private const ushort ScanNumLockPause = 0x45;

    private readonly object _gate = new();
    private readonly HashSet<(ushort Scan, bool Extended)> _keysDown = [];
    private readonly HashSet<MouseButton> _buttonsDown = [];

    public void Key(ushort scanCode, bool up, bool extended)
    {
        if (scanCode == 0 || scanCode > 0xFF) return;
        lock (_gate)
        {
            if (up) _keysDown.Remove((scanCode, extended));
            else _keysDown.Add((scanCode, extended));
            SendKey(scanCode, up, extended);
        }
    }

    public void Text(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (text.Length > MaxTextLength) text = text[..MaxTextLength];

        var inputs = new List<INPUT>(text.Length * 2);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                AddScan(inputs, ScanEnter);
                continue;
            }
            if (c == '\n') { AddScan(inputs, ScanEnter); continue; }
            if (c == '\t') { AddScan(inputs, ScanTab); continue; }
            if (char.IsHighSurrogate(c))
            {
                // Vekil çifti bölünmeden, art arda gönderilir; tek başına vekil atılır.
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    AddUnicode(inputs, c);
                    AddUnicode(inputs, text[i + 1]);
                    i++;
                }
                continue;
            }
            if (char.IsLowSurrogate(c)) continue;
            if (char.IsControl(c)) continue;
            AddUnicode(inputs, c);
        }
        lock (_gate)
        {
            SendList(inputs);
        }
    }

    public void Mouse(MouseInput input, MonitorInfo monitor)
    {
        if (!Enum.IsDefined(input.Kind) || !Enum.IsDefined(input.Button)) return;
        if (monitor.Width <= 0 || monitor.Height <= 0) return;

        var (nx, ny) = ToVirtualDesk(input.X, input.Y, monitor,
            PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN),
            PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN),
            PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN),
            PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN));

        var flags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_VIRTUALDESK;
        uint data = 0;
        lock (_gate)
        {
            switch (input.Kind)
            {
                case MouseKind.Move:
                    break;
                case MouseKind.Down:
                    flags |= ButtonFlag(input.Button, down: true, out data);
                    _buttonsDown.Add(input.Button);
                    break;
                case MouseKind.Up:
                    flags |= ButtonFlag(input.Button, down: false, out data);
                    _buttonsDown.Remove(input.Button);
                    break;
                case MouseKind.Wheel:
                    flags |= MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL;
                    data = unchecked((uint)(int)input.Delta);
                    break;
                case MouseKind.HWheel:
                    flags |= MOUSE_EVENT_FLAGS.MOUSEEVENTF_HWHEEL;
                    data = unchecked((uint)(int)input.Delta);
                    break;
            }
            var mi = new INPUT { type = INPUT_TYPE.INPUT_MOUSE };
            mi.Anonymous.mi = new MOUSEINPUT { dx = nx, dy = ny, mouseData = data, dwFlags = flags };
            Send([mi]);
        }
    }

    public void ReleaseAll()
    {
        lock (_gate)
        {
            var inputs = new List<INPUT>();
            foreach (var (scan, ext) in _keysDown)
                inputs.Add(KeyInput(scan, up: true, ext));
            _keysDown.Clear();
            foreach (var b in _buttonsDown)
            {
                var mi = new INPUT { type = INPUT_TYPE.INPUT_MOUSE };
                mi.Anonymous.mi = new MOUSEINPUT { dwFlags = ButtonFlag(b, down: false, out var data), mouseData = data };
                inputs.Add(mi);
            }
            _buttonsDown.Clear();
            SendList(inputs);
        }
    }

    /// <summary>
    /// Monitöre göre 0..65535 → sanal masaüstü pikseli → sanal masaüstüne göre 0..65535 (MOUSEEVENTF_VIRTUALDESK).
    /// Saf hesap (testlerde doğrulanır); vx/vy/vw/vh = SM_X/YVIRTUALSCREEN, SM_CX/CYVIRTUALSCREEN.
    /// </summary>
    internal static (int X, int Y) ToVirtualDesk(ushort x, ushort y, MonitorInfo monitor, int vx, int vy, int vw, int vh)
    {
        vw = Math.Max(2, vw);
        vh = Math.Max(2, vh);
        var px = monitor.X + x * (monitor.Width - 1) / 65535.0;
        var py = monitor.Y + y * (monitor.Height - 1) / 65535.0;
        var nx = (int)Math.Round(Math.Clamp((px - vx) * 65535.0 / (vw - 1), 0, 65535));
        var ny = (int)Math.Round(Math.Clamp((py - vy) * 65535.0 / (vh - 1), 0, 65535));
        return (nx, ny);
    }

    private static MOUSE_EVENT_FLAGS ButtonFlag(MouseButton b, bool down, out uint data)
    {
        data = 0;
        switch (b)
        {
            case MouseButton.Left: return down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP;
            case MouseButton.Right: return down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP;
            case MouseButton.Middle: return down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP;
            case MouseButton.X1:
                data = 0x0001; // XBUTTON1
                return down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_XDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_XUP;
            default:
                data = 0x0002; // XBUTTON2
                return down ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_XDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_XUP;
        }
    }

    private static void SendKey(ushort scan, bool up, bool extended) => Send([KeyInput(scan, up, extended)]);

    private static INPUT KeyInput(ushort scan, bool up, bool extended)
    {
        if (scan == ScanNumLockPause)
        {
            // Sanal tuş ile gönder (yukarıdaki açıklama). wScan bilgi amaçlı doldurulur.
            var vkFlags = extended ? KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY : 0;
            if (up) vkFlags |= KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP;
            var vkInput = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
            vkInput.Anonymous.ki = new KEYBDINPUT
            {
                wVk = extended ? VIRTUAL_KEY.VK_NUMLOCK : VIRTUAL_KEY.VK_PAUSE,
                wScan = scan,
                dwFlags = vkFlags,
            };
            return vkInput;
        }

        var flags = KEYBD_EVENT_FLAGS.KEYEVENTF_SCANCODE;
        if (extended) flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY;
        if (up) flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP;
        var input = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
        input.Anonymous.ki = new KEYBDINPUT { wVk = 0, wScan = scan, dwFlags = flags };
        return input;
    }

    private static void AddScan(List<INPUT> list, ushort scan)
    {
        list.Add(KeyInput(scan, up: false, extended: false));
        list.Add(KeyInput(scan, up: true, extended: false));
    }

    private static void AddUnicode(List<INPUT> list, char c)
    {
        var down = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
        down.Anonymous.ki = new KEYBDINPUT { wVk = 0, wScan = c, dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE };
        var up = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
        up.Anonymous.ki = new KEYBDINPUT { wVk = 0, wScan = c, dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP };
        list.Add(down);
        list.Add(up);
    }

    private static void SendList(List<INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        Send(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(inputs));
    }

    private static unsafe void Send(ReadOnlySpan<INPUT> inputs)
    {
        if (inputs.Length == 0) return;
        // Dönüş değeri < inputs.Length: UIPI engeli veya güvenli masaüstü. Yapılacak bir şey yok.
        _ = PInvoke.SendInput(inputs, sizeof(INPUT));
    }
}
