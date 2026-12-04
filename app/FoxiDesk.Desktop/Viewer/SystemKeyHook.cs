using System.Runtime.InteropServices;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>
/// S5-3: "Sistem kısayollarını uzak bilgisayara gönder". Alt düzey klavye kancası (WH_KEYBOARD_LL) yalnızca anahtar
/// açıkken kurulur ve yalnızca viewer penceresi öndeyken ve uzak yüzey odaktayken (<c>isActive</c>) tuş alır; diğer
/// zamanlarda her tuş olduğu gibi Windows'a gider. Tuş içeriği kaydedilmez; alınan tuşlar yalnızca uzağa gönderilir.
/// Ctrl+Alt+Del işletim sistemince ayrılmıştır ve kancaya hiç gelmez (menüdeki ayrı komut kullanılır).
/// </summary>
internal sealed partial class SystemKeyHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int HcAction = 0;
    private const uint LlkhfExtended = 0x01;
    private const uint LlkhfInjected = 0x10;
    private const uint LlkhfUp = 0x80;

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    private readonly HookProc _proc; // GC'den korunur (yerel kod işaretçiyi tutar)
    private readonly Func<bool> _isActive;
    private readonly Action<ushort, bool, bool> _send;
    private readonly SystemKeyFilter _filter = new();
    private readonly Dictionary<int, (ushort Scan, bool Extended)> _scans = [];
    private nint _hook;

    /// <param name="isActive">UI iş parçacığında çağrılır: şu an tuş alınsın mı.</param>
    /// <param name="send">(scancode, bırakma, extended) → uzağa.</param>
    public SystemKeyHook(Func<bool> isActive, Action<ushort, bool, bool> send)
    {
        _isActive = isActive;
        _send = send;
        _proc = Callback;
    }

    public bool IsInstalled => _hook != 0;

    /// <summary>Fiziksel klavye modunda Ctrl/Alt da alınır (bkz. <see cref="SystemKeyFilter"/>).</summary>
    public bool CaptureModifiers
    {
        get => _filter.CaptureModifiers;
        set => _filter.CaptureModifiers = value;
    }

    /// <summary>Kancayı kurar (UI iş parçacığında; ileti döngüsü olan iş parçacığı). false: kurulamadı.</summary>
    public bool Install()
    {
        if (_hook != 0) return true;
        _hook = SetWindowsHookEx(WhKeyboardLl, Marshal.GetFunctionPointerForDelegate(_proc), GetModuleHandle(null), 0);
        if (_hook == 0) ViewerLog.Info($"Klavye kancası kurulamadı (hata {Marshal.GetLastPInvokeError()}).");
        return _hook != 0;
    }

    /// <summary>Kancayı kaldırır; alınmış ama bırakılmamış tuşlar uzakta bırakılır.</summary>
    public void Uninstall()
    {
        if (_hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
        ReleaseCaptured();
    }

    /// <summary>Pencere arka plana geçince: uzakta basılı kalan alınmış tuşları bırakır.</summary>
    public void ReleaseCaptured()
    {
        foreach (var vk in _filter.TakeCaptured())
        {
            if (_scans.Remove(vk, out var k)) _send(k.Scan, true, k.Extended);
        }
    }

    private nint Callback(int code, nint wParam, nint lParam)
    {
        if (code == HcAction)
        {
            try
            {
                var k = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                // Başka uygulamaların (ve bizim) enjekte ettiği tuşlara dokunma.
                if ((k.Flags & LlkhfInjected) == 0 && k.ScanCode is > 0 and <= 0xFF)
                {
                    var up = (k.Flags & LlkhfUp) != 0;
                    var vk = (int)k.VkCode;
                    var active = !up && _isActive();
                    if (_filter.Process(vk, up, active))
                    {
                        var key = ((ushort)k.ScanCode, (k.Flags & LlkhfExtended) != 0);
                        if (!up) _scans[vk] = key;
                        else _scans.Remove(vk);
                        _send(key.Item1, up, key.Item2);
                        return 1; // yerelde işlenmesin
                    }
                }
            }
            catch (Exception ex)
            {
                // Kanca içinde istisna yerel klavyeyi kilitlemesin.
                ViewerLog.Error("Klavye kancası", ex);
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose() => Uninstall();

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial nint SetWindowsHookEx(int idHook, nint lpfn, nint hMod, uint dwThreadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hhk);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? lpModuleName);
}
