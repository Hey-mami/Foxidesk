namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>S5-3: kısayol türü — tuş dizisi, Ctrl+Alt+Del (SAS_REQ) veya kilitleme (LOCK_REQ).</summary>
public enum ShortcutKind { Keys, SecureAttention, Lock }

/// <summary>Uzak bilgisayara gönderilecek bir kısayol. Tuşlar sırayla basılır, ters sırayla bırakılır.</summary>
public sealed record RemoteShortcut(string Id, string Label, ShortcutKind Kind, IReadOnlyList<(ushort Scan, bool Extended)> Keys)
{
    /// <summary>INPUT_KEY dizisi: (scancode, bırakma, extended).</summary>
    public IEnumerable<(ushort Scan, bool Up, bool Extended)> Sequence()
    {
        foreach (var k in Keys) yield return (k.Scan, false, k.Extended);
        for (int i = Keys.Count - 1; i >= 0; i--) yield return (Keys[i].Scan, true, Keys[i].Extended);
    }
}

/// <summary>
/// S5-3: viewer araç çubuğundaki "Kısayollar" menüsü. Yerelde yakalanan (Windows'un viewer'a hiç iletmediği) kısayollar
/// buradan uzak bilgisayara gönderilir. Win+L ve Ctrl+Alt+Del SendInput ile enjekte edilemez: kilit için LOCK_REQ,
/// Ctrl+Alt+Del için SAS_REQ (servis modu) kullanılır.
/// </summary>
public static class RemoteShortcuts
{
    public const ushort Ctrl = 0x1D, Alt = 0x38, Shift = 0x2A, Esc = 0x01, Tab = 0x0F, Win = 0x5B,
        KeyR = 0x13, KeyE = 0x12, KeyD = 0x20, PrintScreen = 0x37;

    private static readonly (ushort, bool) CtrlK = (Ctrl, false), AltK = (Alt, false), ShiftK = (Shift, false), WinK = (Win, true);

    public static IReadOnlyList<RemoteShortcut> All { get; } =
    [
        new("cad", "Ctrl+Alt+Del", ShortcutKind.SecureAttention, []),
        new("win", "Başlat menüsü (Win)", ShortcutKind.Keys, [WinK]),
        new("alttab", "Pencere değiştir (Alt+Tab)", ShortcutKind.Keys, [AltK, (Tab, false)]),
        new("ctrlesc", "Başlat menüsü (Ctrl+Esc)", ShortcutKind.Keys, [CtrlK, (Esc, false)]),
        new("taskmgr", "Görev Yöneticisi (Ctrl+Shift+Esc)", ShortcutKind.Keys, [CtrlK, ShiftK, (Esc, false)]),
        new("lock", "Bilgisayarı kilitle (Win+L)", ShortcutKind.Lock, []),
        new("run", "Çalıştır (Win+R)", ShortcutKind.Keys, [WinK, (KeyR, false)]),
        new("explorer", "Dosya Gezgini (Win+E)", ShortcutKind.Keys, [WinK, (KeyE, false)]),
        new("desktop", "Masaüstünü göster (Win+D)", ShortcutKind.Keys, [WinK, (KeyD, false)]),
        new("prtsc", "Ekran görüntüsü tuşu (PrtSc)", ShortcutKind.Keys, [(PrintScreen, true)]),
    ];

    public static RemoteShortcut? Find(string id) => All.FirstOrDefault(s => s.Id == id);
}

/// <summary>
/// S5-3: "Sistem kısayollarını uzak bilgisayara gönder" açıkken alt düzey klavye kancasının (WH_KEYBOARD_LL) hangi
/// tuşları yerelden alıp uzağa göndereceği. Yalnızca Windows'un uygulamaya iletmeden kendisinin işlediği kısayollar
/// alınır; diğer tuşlar normal yoldan (metin modu dahil) gider.
/// </summary>
public static class SystemKeyFilter
{
    public const int VkTab = 0x09, VkEscape = 0x1B, VkSnapshot = 0x2C, VkLWin = 0x5B, VkRWin = 0x5C, VkF4 = 0x73, VkSpace = 0x20;

    /// <param name="vk">Sanal tuş kodu.</param>
    /// <param name="altDown">Alt basılı (LLKHF_ALTDOWN).</param>
    /// <param name="ctrlDown">Ctrl basılı.</param>
    /// <param name="winDown">Win basılı (bu kanca tarafından alınmış).</param>
    public static bool ShouldCapture(int vk, bool altDown, bool ctrlDown, bool winDown) => vk switch
    {
        VkLWin or VkRWin or VkSnapshot => true,
        VkTab => altDown,                 // Alt+Tab
        VkEscape => altDown || ctrlDown,  // Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc
        VkF4 => altDown,                  // Alt+F4 uzaktaki pencereyi kapatsın, viewer'ı değil
        VkSpace => altDown,               // Alt+Boşluk pencere menüsü
        _ => winDown,                      // Win+<tuş> (Win+R, Win+E …) bütünüyle uzağa
    };
}
