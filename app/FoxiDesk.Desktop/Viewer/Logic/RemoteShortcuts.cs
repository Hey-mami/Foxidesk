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
/// tuşları yerelden alıp uzağa göndereceği. Windows'un uygulamaya iletmeden kendisinin işlediği kısayollar alınır
/// (Win, Alt+Tab, Ctrl+Esc, PrtSc…). Fiziksel klavye modunda Ctrl/Alt da kancadan gider (sıra korunsun, yerel Alt menüsü
/// açılmasın); metin modunda AltGr karakterleri bozulmasın diye Ctrl/Alt normal yoldan gider.
/// Bir tuşun basılışı alındıysa bırakılışı da alınır (karşı tarafta takılı tuş kalmaz). Yalnızca kancanın iş parçacığı.
/// </summary>
public sealed class SystemKeyFilter
{
    public const int VkTab = 0x09, VkControl = 0x11, VkMenu = 0x12, VkEscape = 0x1B, VkSpace = 0x20, VkSnapshot = 0x2C,
        VkLWin = 0x5B, VkRWin = 0x5C, VkF4 = 0x73, VkLControl = 0xA2, VkRControl = 0xA3, VkLMenu = 0xA4, VkRMenu = 0xA5;

    private readonly HashSet<int> _captured = [];
    private bool _ctrl, _alt, _win;

    /// <summary>Ctrl/Alt da alınsın mı (fiziksel klavye modu).</summary>
    public bool CaptureModifiers { get; set; } = true;

    /// <summary>Alınmış, henüz bırakılmamış tuş var mı.</summary>
    public bool HasCaptured => _captured.Count > 0;

    /// <summary>
    /// Bir tuş olayı. <paramref name="active"/>: yakalama şu an açık mı (anahtar açık, pencere önde, uzak yüzey odakta).
    /// true: tuş yerelden alınmalı ve uzağa gönderilmeli.
    /// </summary>
    public bool Process(int vk, bool up, bool active)
    {
        if (up)
        {
            SetModifier(vk, false);
            return _captured.Remove(vk);
        }
        SetModifier(vk, true);
        if (_captured.Contains(vk)) return true; // otomatik tekrar
        if (!active || !ShouldCapture(vk)) return false;
        _captured.Add(vk);
        return true;
    }

    /// <summary>Yakalama kapanınca: henüz bırakılmamış alınmış tuşlar (uzakta bırakılmalı).</summary>
    public IReadOnlyList<int> TakeCaptured()
    {
        var list = _captured.ToList();
        _captured.Clear();
        return list;
    }

    public bool ShouldCapture(int vk) => vk switch
    {
        VkLWin or VkRWin or VkSnapshot => true,
        VkControl or VkMenu or VkLControl or VkRControl or VkLMenu or VkRMenu => CaptureModifiers,
        VkTab => _alt,                // Alt+Tab
        VkEscape => _alt || _ctrl,    // Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc
        VkF4 => _alt,                 // Alt+F4 uzaktaki pencereyi kapatsın, viewer'ı değil
        VkSpace => _alt,              // Alt+Boşluk pencere menüsü
        _ => _win,                    // Win+<tuş> (Win+R, Win+E …) bütünüyle uzağa
    };

    private void SetModifier(int vk, bool down)
    {
        switch (vk)
        {
            case VkControl or VkLControl or VkRControl: _ctrl = down; break;
            case VkMenu or VkLMenu or VkRMenu: _alt = down; break;
            case VkLWin or VkRWin: _win = down; break;
        }
    }
}
