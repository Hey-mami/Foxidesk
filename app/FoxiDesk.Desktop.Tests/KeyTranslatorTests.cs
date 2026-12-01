using FoxiDesk.Desktop.Viewer.Logic;
using static FoxiDesk.Desktop.Viewer.Logic.KeyTranslator;

namespace FoxiDesk.Desktop.Tests;

public class KeyTranslatorTests
{
    private const int VK_CONTROL = 0x11, VK_MENU = 0x12, VK_A = 0x41, VK_Q = 0x51, VK_SNAPSHOT = 0x2C, VK_NUMLOCK = 0x90, VK_PAUSE = 0x13;
    private const ushort ScanA = 0x1E, ScanQ = 0x10, ScanNumLockPause = 0x45, ScanCaret = 0x29;

    /// <summary>Sahte kuyruk: sıradaki tuş AltGr RAlt mi, sıradaki karakter ne?</summary>
    private sealed class FakeQueue : IKeyLookahead
    {
        public bool NextRightAlt;
        public PeekedChar Char = PeekedChar.None;
        public bool NextIsSameTimeRightAltDown() => NextRightAlt;
        public PeekedChar PeekChar() => Char;
    }

    private static (KeyTranslator T, List<(ushort Scan, bool Up, bool Ext)> Keys, List<string> Text) Create(ViewerKeyboardMode mode = ViewerKeyboardMode.Physical)
    {
        var t = new KeyTranslator { InputEnabled = true, Mode = mode };
        var keys = new List<(ushort, bool, bool)>();
        var text = new List<string>();
        t.Key += (s, u, e) => keys.Add((s, u, e));
        t.Text += text.Add;
        return (t, keys, text);
    }

    private static bool Down(KeyTranslator t, int vk, ushort scan, bool ext, IKeyLookahead q, bool sys = false) =>
        t.HandleKey(sys ? WM_SYSKEYDOWN : WM_KEYDOWN, vk, MakeLParam(scan, ext, up: false), q);

    private static bool Up(KeyTranslator t, int vk, ushort scan, bool ext, IKeyLookahead q, bool sys = false) =>
        t.HandleKey(sys ? WM_SYSKEYUP : WM_KEYUP, vk, MakeLParam(scan, ext, up: true), q);

    [Fact]
    public void Physical_SendsScancodeAndExtended()
    {
        var (t, keys, _) = Create();
        var q = new FakeQueue();
        Assert.True(Down(t, VK_A, ScanA, false, q));
        Assert.True(Up(t, VK_A, ScanA, false, q));
        Assert.Equal([(ScanA, false, false), (ScanA, true, false)], keys);
    }

    [Fact]
    public void AltGr_FakeLeftCtrlIsDropped_RightAltSent()
    {
        var (t, keys, _) = Create();
        // Windows: LCtrl(sahte) + RAlt(ext) aynı zaman damgasıyla.
        Assert.True(Down(t, VK_CONTROL, ScanCtrl, false, new FakeQueue { NextRightAlt = true }));
        Assert.True(Down(t, VK_MENU, ScanAlt, true, new FakeQueue(), sys: true));
        Assert.True(Down(t, VK_Q, ScanQ, false, new FakeQueue()));
        Assert.True(Up(t, VK_Q, ScanQ, false, new FakeQueue()));
        Assert.True(Up(t, VK_CONTROL, ScanCtrl, false, new FakeQueue())); // sahte LCtrl bırakması gönderilmez
        Assert.True(Up(t, VK_MENU, ScanAlt, true, new FakeQueue(), sys: true));
        Assert.Equal([(ScanAlt, false, true), (ScanQ, false, false), (ScanQ, true, false), (ScanAlt, true, true)], keys);
    }

    [Fact]
    public void RealLeftCtrl_IsSent()
    {
        var (t, keys, _) = Create();
        Assert.True(Down(t, VK_CONTROL, ScanCtrl, false, new FakeQueue { NextRightAlt = false }));
        Assert.True(Up(t, VK_CONTROL, ScanCtrl, false, new FakeQueue()));
        Assert.Equal([(ScanCtrl, false, false), (ScanCtrl, true, false)], keys);
    }

    [Fact]
    public void TextMode_AltGrCharacter_SentAsTextOnly()
    {
        var (t, keys, text) = Create(ViewerKeyboardMode.Text);
        Assert.True(Down(t, VK_CONTROL, ScanCtrl, false, new FakeQueue { NextRightAlt = true }));
        Assert.True(Down(t, VK_MENU, ScanAlt, true, new FakeQueue(), sys: true)); // metin modunda AltGr gönderilmez
        Assert.True(Down(t, VK_Q, ScanQ, false, new FakeQueue { Char = PeekedChar.Printable }));
        Assert.True(t.HandleChar(WM_CHAR, '@'));
        Assert.True(Up(t, VK_Q, ScanQ, false, new FakeQueue()));
        Assert.True(Up(t, VK_MENU, ScanAlt, true, new FakeQueue(), sys: true));
        Assert.Empty(keys);
        Assert.Equal(["@"], text);
    }

    [Fact]
    public void TextMode_CtrlShortcut_GoesAsScancode()
    {
        var (t, keys, text) = Create(ViewerKeyboardMode.Text);
        Down(t, VK_CONTROL, ScanCtrl, false, new FakeQueue());
        Down(t, VK_A, ScanA, false, new FakeQueue { Char = PeekedChar.Control });
        t.HandleChar(WM_CHAR, 0x01);
        Assert.Equal([(ScanCtrl, false, false), (ScanA, false, false)], keys);
        Assert.Empty(text);
    }

    [Fact]
    public void TextMode_DeadKeyThenLetter_AllCharsUntilNextKeyAccepted()
    {
        var (t, keys, text) = Create(ViewerKeyboardMode.Text);
        // "^" ölü tuş
        Down(t, 0xDC, ScanCaret, false, new FakeQueue { Char = PeekedChar.Dead });
        t.HandleChar(WM_DEADCHAR, '^');
        Up(t, 0xDC, ScanCaret, false, new FakeQueue());
        // "x": birleşmeyen ölü tuş → iki WM_CHAR ("^", "x"); ikisi de gönderilir
        Down(t, 0x58, 0x2D, false, new FakeQueue { Char = PeekedChar.Printable });
        t.HandleChar(WM_CHAR, '^');
        t.HandleChar(WM_CHAR, 'x');
        Up(t, 0x58, 0x2D, false, new FakeQueue());
        // Tuş mesajı geldikten sonra beklenmeyen WM_CHAR gönderilmez
        t.HandleChar(WM_CHAR, 'z');
        Assert.Empty(keys);
        Assert.Equal(["^", "x"], text);
    }

    [Fact]
    public void TextMode_SurrogatePair_Joined()
    {
        var (t, _, text) = Create(ViewerKeyboardMode.Text);
        Down(t, VK_A, ScanA, false, new FakeQueue { Char = PeekedChar.Printable });
        var emoji = "😀";
        t.HandleChar(WM_CHAR, emoji[0]);
        t.HandleChar(WM_CHAR, emoji[1]);
        Assert.Equal([emoji], text);
    }

    [Fact]
    public void PhysicalMode_CharsSwallowed()
    {
        var (t, _, text) = Create();
        Assert.True(t.HandleChar(WM_CHAR, 'a'));
        Assert.Empty(text);
    }

    [Fact]
    public void PrintScreen_KeyUpOnly_SendsDownAndUp()
    {
        var (t, keys, _) = Create();
        Assert.True(Up(t, VK_SNAPSHOT, ScanPrintScreen, true, new FakeQueue()));
        Assert.Equal([(ScanPrintScreen, false, true), (ScanPrintScreen, true, true)], keys);
    }

    [Fact]
    public void NumLockAndPause_PassScancodeAndExtendedAsIs()
    {
        var (t, keys, _) = Create();
        Down(t, VK_NUMLOCK, ScanNumLockPause, true, new FakeQueue());
        Up(t, VK_NUMLOCK, ScanNumLockPause, true, new FakeQueue());
        Down(t, VK_PAUSE, ScanNumLockPause, false, new FakeQueue());
        Up(t, VK_PAUSE, ScanNumLockPause, false, new FakeQueue());
        Assert.Equal([(ScanNumLockPause, false, true), (ScanNumLockPause, true, true),
                      (ScanNumLockPause, false, false), (ScanNumLockPause, true, false)], keys);
    }

    [Fact]
    public void F11_StaysLocal_EvenWhenViewOnly()
    {
        var (t, keys, _) = Create();
        t.InputEnabled = false;
        var toggles = 0;
        t.FullscreenToggle += () => toggles++;
        Assert.True(Down(t, VK_F11, 0x57, false, new FakeQueue()));
        Assert.True(Up(t, VK_F11, 0x57, false, new FakeQueue()));
        Assert.Equal(1, toggles);
        Assert.Empty(keys);
        // Kontrol izni yokken diğer tuşlar yerelde işlenir.
        Assert.False(Down(t, VK_A, ScanA, false, new FakeQueue()));
        Assert.False(t.HandleChar(WM_CHAR, 'a'));
    }

    [Fact]
    public void AltAndF10_AreHandled_SoMenuIsNotActivated()
    {
        var (t, keys, _) = Create();
        Assert.True(Down(t, VK_MENU, ScanAlt, false, new FakeQueue(), sys: true));
        Assert.True(Up(t, VK_MENU, ScanAlt, false, new FakeQueue(), sys: true));
        Assert.True(Down(t, 0x79, 0x44, false, new FakeQueue(), sys: true));
        Assert.True(t.HandleChar(WM_SYSCHAR, 'x'));
        Assert.Equal(3, keys.Count);
    }

    [Fact]
    public void ReleaseAll_ReleasesPressedKeysOnce()
    {
        var (t, keys, _) = Create();
        Down(t, VK_CONTROL, ScanCtrl, false, new FakeQueue());
        Down(t, VK_A, ScanA, false, new FakeQueue());
        Down(t, VK_A, ScanA, false, new FakeQueue()); // otomatik tekrar
        keys.Clear();
        t.ReleaseAll();
        Assert.Equal(2, keys.Count);
        Assert.All(keys, k => Assert.True(k.Up));
        Assert.Equal(0, t.PressedCount);
        keys.Clear();
        t.ReleaseAll();
        Assert.Empty(keys);
        // Bırakılmış tuşun gecikmiş KEYUP'ı ikinci kez gönderilmez.
        Up(t, VK_A, ScanA, false, new FakeQueue());
        Assert.Empty(keys);
    }

    [Fact]
    public void ZeroScancode_IsSwallowed()
    {
        var (t, keys, _) = Create();
        Assert.True(Down(t, 0xFF, 0, false, new FakeQueue()));
        Assert.Empty(keys);
    }
}
