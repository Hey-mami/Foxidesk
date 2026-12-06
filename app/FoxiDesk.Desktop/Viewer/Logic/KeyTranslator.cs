namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>Klavye modu: Fiziksel = tuş konumu (scancode), Metin = karakter (farklı klavye düzenleri).</summary>
public enum ViewerKeyboardMode
{
    Physical,
    Text,
}

/// <summary>Kuyruktaki bir sonraki karakter mesajının türü (PeekMessage ile, kaldırmadan).</summary>
internal enum PeekedChar
{
    /// <summary>Kuyrukta WM_CHAR/WM_DEADCHAR yok.</summary>
    None,
    /// <summary>WM_DEADCHAR (ölü tuş: ^, ¨ …).</summary>
    Dead,
    /// <summary>Yazdırılabilir WM_CHAR (≥ 0x20, DEL değil).</summary>
    Printable,
    /// <summary>Denetim karakteri (Enter, Backspace, Ctrl+harf …).</summary>
    Control,
}

/// <summary>Mesaj kuyruğuna ileriye bakış (Win32'de PeekMessage PM_NOREMOVE). Testlerde sahtesi kullanılır.</summary>
internal interface IKeyLookahead
{
    /// <summary>Kuyruktaki bir sonraki tuş mesajı, şimdiki mesajla AYNI zaman damgalı RAlt(extended) basışı mı?</summary>
    bool NextIsSameTimeRightAltDown();

    /// <summary>TranslateMessage'ın kuyruğa koyduğu bir sonraki karakter mesajı.</summary>
    PeekedChar PeekChar();
}

/// <summary>
/// WinForms <c>RemoteView.HandleKey/HandleChar</c>'ın platformdan bağımsız birebir aktarımı.
/// - Fiziksel mod: WM_KEY*/WM_SYSKEY* → scancode + extended. AltGr'nin ürettiği sahte LCtrl ayıklanır (aynı zaman
///   damgalı extended RAlt'a bakılarak).
/// - Metin modu: karakter üreten tuşlar WM_CHAR ile metin olarak, diğerleri (kısayollar, oklar…) scancode olarak gider.
///   Bir tuşun ardından gelen TÜM WM_CHAR'lar bir sonraki tuş mesajına kadar kabul edilir (birleşmeyen ölü tuş + harf).
/// - PrintScreen: Windows yalnızca WM_KEYUP gönderir → bas + bırak.
/// - NumLock/Pause (ikisi de 0x45): scancode + extended olduğu gibi gider; ayrımı host'taki SendInputInjector yapar.
/// - F11 yerelde kalır (tam ekran).
/// - Basılı tuşlar izlenir; <see cref="ReleaseAll"/> hepsini bırakır (takılı tuş olmaz).
/// </summary>
internal sealed class KeyTranslator
{
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_CHAR = 0x0102;
    public const int WM_DEADCHAR = 0x0103;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;
    public const int WM_SYSCHAR = 0x0106;
    public const int WM_SYSDEADCHAR = 0x0107;

    public const int VK_F11 = 0x7A;
    public const ushort ScanCtrl = 0x1D;
    public const ushort ScanAlt = 0x38;
    public const ushort ScanPrintScreen = 0x37; // extended (E0 37)

    private readonly HashSet<(ushort Scan, bool Ext)> _pressed = [];
    private readonly HashSet<(ushort Scan, bool Ext)> _textKeys = [];
    private bool _altGrActive;
    private bool _expectChar;
    private char _highSurrogate;

    public ViewerKeyboardMode Mode { get; set; } = ViewerKeyboardMode.Physical;

    /// <summary>Kontrol izni varsa true. False iken tuşlar yerelde işlenir (F11 hariç).</summary>
    public bool InputEnabled { get; set; }

    /// <summary>scancode, up, extended.</summary>
    public event Action<ushort, bool, bool>? Key;
    public event Action<string>? Text;
    public event Action? FullscreenToggle;
    /// <summary>S7: Ctrl+Shift+D — ölçüm paneli (yerelde kalır, uzağa gitmez).</summary>
    public event Action? StatsToggle;

    public const int VK_D = 0x44;
    public const ushort ScanLShift = 0x2A, ScanRShift = 0x36;
    private bool _swallowD;

    public static bool IsKeyMessage(int msg) => msg is WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP;
    public static bool IsCharMessage(int msg) => msg is WM_CHAR or WM_SYSCHAR or WM_DEADCHAR or WM_SYSDEADCHAR;

    /// <summary>Şu an basılı (uzağa basış olarak gönderilmiş) tuş sayısı.</summary>
    public int PressedCount => _pressed.Count;

    /// <summary>Tuş mesajı. true = işlendi (DefWindowProc'a / WPF'e gitmez: Alt/F10 menüyü açmaz, Alt+F4 yerelde çalışmaz).</summary>
    public bool HandleKey(int msg, long wParam, long lParam, IKeyLookahead lookahead)
    {
        var up = msg is WM_KEYUP or WM_SYSKEYUP;
        var scan = (ushort)((lParam >> 16) & 0xFF);
        var ext = ((lParam >> 24) & 1) != 0;
        var vk = (int)(wParam & 0xFFFF);

        if (vk == VK_F11)
        {
            if (!up) FullscreenToggle?.Invoke(); // F11 yerelde kalır (tam ekran)
            return true;
        }
        if (!InputEnabled) return false;
        if (vk == VK_D)
        {
            // Ctrl+Shift+D: ölçüm paneli. Basış ve bırakması uzağa gönderilmez (Ctrl/Shift normal şekilde bırakılır).
            if (!up && IsDown(ScanCtrl) && (IsDown(ScanLShift) || IsDown(ScanRShift)))
            {
                _swallowD = true;
                StatsToggle?.Invoke();
                return true;
            }
            if (up && _swallowD)
            {
                _swallowD = false;
                return true;
            }
        }
        // Önceki tuşun WM_CHAR'ları bitti (TranslateMessage hepsini bir sonraki tuş mesajından önce kuyruğa koyar).
        _expectChar = false;
        if (scan == 0) return true;
        var key = (scan, ext);

        if (!up)
        {
            // AltGr = Windows'un ürettiği sahte LCtrl + RAlt(extended), aynı zaman damgalı. Sahte LCtrl gönderilmez.
            if (scan == ScanCtrl && !ext && lookahead.NextIsSameTimeRightAltDown())
            {
                _altGrActive = true;
                return true;
            }
            // Metin modunda AltGr uzak makineye gönderilmez (karakter zaten metin olarak gidecek).
            if (Mode == ViewerKeyboardMode.Text && scan == ScanAlt && ext && _altGrActive) return true;
            if (Mode == ViewerKeyboardMode.Text && CharFollows(lookahead))
            {
                _textKeys.Add(key);
                _expectChar = true;
                return true;
            }
            _pressed.Add(key); // otomatik tekrar: aynı tuş tekrar "basıldı" olarak gider
            Key?.Invoke(scan, false, ext);
        }
        else
        {
            if (scan == ScanAlt && ext) _altGrActive = false;
            if (_textKeys.Remove(key)) return true;
            // Yalnızca gönderdiğimiz basışların bırakması gider (sahte LCtrl'nin bırakması dahil olmaz).
            if (_pressed.Remove(key))
            {
                Key?.Invoke(scan, true, ext);
            }
            else if (scan == ScanPrintScreen && ext)
            {
                // PrintScreen: Windows yalnızca WM_KEYUP gönderir (basış sistem kısayolunca yutulur). Bas + bırak gönder.
                Key?.Invoke(scan, false, ext);
                Key?.Invoke(scan, true, ext);
            }
        }
        return true;
    }

    private bool IsDown(ushort scan) => _pressed.Contains((scan, false)) || _pressed.Contains((scan, true));

    /// <summary>Metin modu: bu tuş basışı yazdırılabilir bir karakter (veya ölü tuş) üretecek mi?</summary>
    private bool CharFollows(IKeyLookahead lookahead)
    {
        // Ctrl veya (AltGr olmayan) Alt basılıysa kısayoldur → scancode.
        if (_pressed.Contains((ScanCtrl, false)) || _pressed.Contains((ScanCtrl, true))) return false;
        if (_pressed.Contains((ScanAlt, false)) || (_pressed.Contains((ScanAlt, true)) && !_altGrActive)) return false;
        // TranslateMessage, WM_KEYDOWN işlenmeden önce WM_CHAR'ı kuyruğa koymuştur.
        return lookahead.PeekChar() is PeekedChar.Dead or PeekedChar.Printable;
    }

    /// <summary>Karakter mesajı. true = işlendi.</summary>
    public bool HandleChar(int msg, long wParam)
    {
        if (!InputEnabled) return false;
        if (Mode != ViewerKeyboardMode.Text) return true; // fiziksel modda karakterler scancode olarak zaten gitti
        if (msg is WM_DEADCHAR or WM_SYSDEADCHAR)
        {
            _expectChar = false;
            return true;
        }
        if (msg == WM_SYSCHAR || !_expectChar) return true;

        var c = (char)(wParam & 0xFFFF);
        if (char.IsHighSurrogate(c))
        {
            _highSurrogate = c; // vekil çiftinin ikinci yarısını bekle
            return true;
        }
        // _expectChar bir sonraki tuş mesajına kadar açık kalır: birleşmeyen ölü tuş + harf (ör. "^" sonra "x")
        // aynı tuş basışından iki WM_CHAR üretir ("^", "x"); ikisi de gönderilir.
        string? text = null;
        if (char.IsLowSurrogate(c))
        {
            if (_highSurrogate != '\0') text = new string([_highSurrogate, c]);
        }
        else if (c >= 0x20 && c != 0x7F)
        {
            text = c.ToString();
        }
        _highSurrogate = '\0';
        if (text != null) Text?.Invoke(text);
        return true;
    }

    /// <summary>Basılı tüm tuşları uzak tarafta bırakır (odak kaybı, mod değişimi, kapanış).</summary>
    public void ReleaseAll()
    {
        foreach (var (scan, ext) in _pressed.ToArray()) Key?.Invoke(scan, true, ext);
        _pressed.Clear();
        _textKeys.Clear();
        _altGrActive = false;
        _expectChar = false;
        _highSurrogate = '\0';
    }

    /// <summary>lParam yardımcısı (testler ve Win32 katmanı): scancode, extended, (yukarı için) geçiş biti.</summary>
    public static long MakeLParam(ushort scan, bool extended, bool up)
    {
        long lp = 1 | ((long)scan << 16);
        if (extended) lp |= 1L << 24;
        if (up) lp |= (1L << 30) | (1L << 31);
        return lp;
    }
}
