using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using static FoxiDesk.App.NativeMethods;

namespace FoxiDesk.App.Viewer;

/// <summary>
/// Uzak ekranı çizen ve yerel klavye/fare olaylarını yakalayan denetim.
/// - Karolar ağ iş parçacığında arka tampon Bitmap'e çizilir (<see cref="ApplyTiles"/>), yalnızca değişen bölgeler geçersiz kılınır.
/// - Fiziksel klavye modu: WM_KEY*/WM_SYSKEY* → scancode + extended. AltGr'nin ürettiği sahte LCtrl ayıklanır.
/// - Metin modu: karakter üreten tuşlar WM_CHAR ile metin olarak, diğerleri (kısayollar, oklar…) scancode olarak gider.
/// - Basılı tuş/düğmeler izlenir; odak kaybında hepsi bırakılır (takılı tuş olmaz).
/// </summary>
internal sealed class RemoteView : ScrollableControl
{
    public const int MaxScreenSide = 16384;
    private const int MaxCursorSide = 256;
    private const int VK_F11 = 0x7A;
    private const ushort ScanCtrl = 0x1D;
    private const ushort ScanAlt = 0x38;
    private const ushort ScanPrintScreen = 0x37; // extended (E0 37)
    private static readonly TimeSpan MoveInterval = TimeSpan.FromMilliseconds(8); // ~120 olay/sn

    /// <summary>Kısmi (kırpılmış) ölçekli çizimde kenar dikişlerini önler: kaynak dışı örnekler aynalanır, saydam/siyah olmaz.</summary>
    private readonly ImageAttributes _edgeClamp = CreateEdgeClamp();

    private static ImageAttributes CreateEdgeClamp()
    {
        var a = new ImageAttributes();
        a.SetWrapMode(WrapMode.TileFlipXY);
        return a;
    }

    private static readonly Lazy<Cursor> HiddenCursor = new(() =>
    {
        using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        return new Cursor(bmp.GetHicon()); // tutamaç süreç ömrü boyunca açık kalır (tek örnek)
    });

    // Arka tampon: ağ iş parçacığı yazar, UI okur.
    private readonly object _bufferLock = new();
    private Bitmap? _buffer;
    private bool _disposed; // _bufferLock altında

    // Aşağıdakiler yalnızca UI iş parçacığında.
    private int _sw, _sh;
    private Bitmap? _cursor;
    private int _hotX, _hotY, _curX, _curY;
    private bool _curVisible;
    private bool _inputEnabled;
    private bool _fit = true;
    private string? _overlay;

    private readonly HashSet<(ushort Scan, bool Ext)> _pressed = [];
    private readonly HashSet<(ushort Scan, bool Ext)> _textKeys = [];
    private readonly HashSet<MouseButton> _buttons = [];
    private bool _altGrActive;
    private bool _expectChar;
    private char _highSurrogate;

    private MouseInput? _pendingMove;
    private readonly Stopwatch _moveClock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _moveTimer = new() { Interval = 8 };
    private Point _lastMouse;

    public event Action<ushort, bool, bool>? KeyInput;     // scancode, up, extended
    public event Action<string>? TextInput;
    public event Action<MouseInput>? MouseInputEvent;
    public event Action? ReleaseAllRequested;
    public event Action? FullscreenToggleRequested;

    public RemoteView()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                 | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        BackColor = Color.FromArgb(24, 26, 30);
        _moveTimer.Tick += (_, _) => FlushMove();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public KeyboardMode Mode { get; set; } = KeyboardMode.Physical;

    /// <summary>Kontrol izni varsa ve oturum açıksa true. Kapatılınca basılı her şey bırakılır.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool InputEnabled
    {
        get => _inputEnabled;
        set
        {
            if (_inputEnabled == value) return;
            if (!value) ReleaseAllLocal();
            _inputEnabled = value;
            UpdateLocalCursor();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FitToWindow
    {
        get => _fit;
        set
        {
            _fit = value;
            UpdateScrollSize();
            Invalidate();
        }
    }

    /// <summary>Görüntünün üstünde ortalanmış durum metni (null = yok).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? Overlay
    {
        get => _overlay;
        set
        {
            _overlay = value;
            Invalidate();
        }
    }

    public bool HasImage => _sw > 0;

    // ───────────────────────────── Görüntü ─────────────────────────────

    /// <summary>Ağ iş parçacığından çağrılır. JPEG'leri çözer, arka tampona çizer, değişen bölgeleri geçersiz kılar.</summary>
    public void ApplyTiles(TileUpdate update)
    {
        int w = update.ScreenWidth, h = update.ScreenHeight;
        if (w <= 0 || h <= 0 || w > MaxScreenSide || h > MaxScreenSide) return;

        var changed = new List<Rectangle>(update.Tiles.Count);
        var resized = false;
        lock (_bufferLock)
        {
            if (_disposed) return;
            if (_buffer == null || _buffer.Width != w || _buffer.Height != h)
            {
                _buffer?.Dispose();
                _buffer = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                using var gc = Graphics.FromImage(_buffer);
                gc.Clear(Color.Black);
                resized = true;
            }

            using var g = Graphics.FromImage(_buffer);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            foreach (var (rect, jpeg) in update.Tiles)
            {
                if (rect.IsEmpty || rect.X < 0 || rect.Y < 0 || rect.Right > w || rect.Bottom > h || jpeg.Length == 0) continue;
                try
                {
                    using var ms = new MemoryStream(jpeg, writable: false);
                    using var img = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: true);
                    if (img.Width != rect.Width || img.Height != rect.Height) continue;
                    var dest = new Rectangle(rect.X, rect.Y, rect.Width, rect.Height);
                    g.DrawImage(img, dest, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
                    changed.Add(dest);
                }
                catch (Exception e) when (e is ArgumentException or ExternalException or OutOfMemoryException)
                {
                    // Bozuk karo (ağdan gelen veri düşmandır): atla.
                }
            }
        }

        Ui.Post(this, () =>
        {
            if (resized || _sw != w || _sh != h)
            {
                _sw = w;
                _sh = h;
                UpdateScrollSize();
                Invalidate();
                return;
            }
            foreach (var r in changed) Invalidate(RemoteToView(r));
        });
    }

    /// <summary>UI iş parçacığında çağrılır.</summary>
    public void SetCursor(CursorState state)
    {
        var old = CursorViewRect();
        if (state.Shape is { } s && s.Width > 0 && s.Height > 0 && s.Width <= MaxCursorSide && s.Height <= MaxCursorSide
            && s.Bgra.Length == s.Width * s.Height * 4)
        {
            var bmp = new Bitmap(s.Width, s.Height, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, s.Width, s.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (var y = 0; y < s.Height; y++)
                    Marshal.Copy(s.Bgra, y * s.Width * 4, data.Scan0 + y * data.Stride, s.Width * 4);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            _cursor?.Dispose();
            _cursor = bmp;
            _hotX = Math.Clamp(s.HotX, 0, s.Width - 1);
            _hotY = Math.Clamp(s.HotY, 0, s.Height - 1);
            UpdateLocalCursor();
        }
        _curX = state.X;
        _curY = state.Y;
        if (_curVisible != state.Visible)
        {
            _curVisible = state.Visible;
            UpdateLocalCursor();
        }
        Invalidate(old);
        Invalidate(CursorViewRect());
    }

    /// <summary>Uzak imleç çiziliyorsa yerel imleç gizlenir; uzak imleç görünmüyorsa (gizli/başka monitörde) yerel imleç gösterilir.</summary>
    private void UpdateLocalCursor()
    {
        var wanted = _inputEnabled && _cursor != null && _curVisible ? HiddenCursor.Value : Cursors.Default;
        if (Cursor != wanted) Cursor = wanted;
    }

    private void UpdateScrollSize()
    {
        if (_fit || _sw <= 0)
        {
            AutoScrollMinSize = Size.Empty;
            AutoScroll = false;
        }
        else
        {
            AutoScroll = true;
            AutoScrollMinSize = new Size(_sw, _sh);
        }
    }

    private (float Scale, float OffX, float OffY) GetTransform()
    {
        var cs = ClientSize;
        if (_sw <= 0 || _sh <= 0 || cs.Width <= 0 || cs.Height <= 0) return (1f, 0f, 0f);
        if (_fit)
        {
            var s = Math.Min(1f, Math.Min(cs.Width / (float)_sw, cs.Height / (float)_sh));
            if (s <= 0) s = 1f;
            return (s, (cs.Width - _sw * s) / 2f, (cs.Height - _sh * s) / 2f);
        }
        return (1f, AutoScrollPosition.X + Math.Max(0, (cs.Width - _sw) / 2), AutoScrollPosition.Y + Math.Max(0, (cs.Height - _sh) / 2));
    }

    private Rectangle RemoteToView(Rectangle r)
    {
        var (s, ox, oy) = GetTransform();
        var x0 = (int)Math.Floor(ox + r.X * s) - 2;
        var y0 = (int)Math.Floor(oy + r.Y * s) - 2;
        var x1 = (int)Math.Ceiling(ox + r.Right * s) + 2;
        var y1 = (int)Math.Ceiling(oy + r.Bottom * s) + 2;
        return Rectangle.FromLTRB(x0, y0, x1, y1);
    }

    private Rectangle CursorViewRect()
    {
        if (_cursor == null) return Rectangle.Empty;
        return RemoteToView(new Rectangle(_curX - _hotX, _curY - _hotY, _cursor.Width, _cursor.Height));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var (s, ox, oy) = GetTransform();
        var clip = e.ClipRectangle;

        lock (_bufferLock)
        {
            if (_buffer != null)
            {
                // Yalnızca kırpma bölgesine denk gelen kaynak kısmı çiz (tam ekran yeniden çizimden kaçın).
                var sx0 = Math.Max(0f, (clip.Left - ox) / s - 2);
                var sy0 = Math.Max(0f, (clip.Top - oy) / s - 2);
                var sx1 = Math.Min(_buffer.Width, (clip.Right - ox) / s + 2);
                var sy1 = Math.Min(_buffer.Height, (clip.Bottom - oy) / s + 2);
                if (sx1 > sx0 && sy1 > sy0)
                {
                    var src = RectangleF.FromLTRB(sx0, sy0, sx1, sy1);
                    var dst = new RectangleF(ox + src.X * s, oy + src.Y * s, src.Width * s, src.Height * s);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = s < 1f ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    PointF[] corners = [new(dst.Left, dst.Top), new(dst.Right, dst.Top), new(dst.Left, dst.Bottom)];
                    g.DrawImage(_buffer, corners, src, GraphicsUnit.Pixel, _edgeClamp);
                }
            }
        }

        g.CompositingMode = CompositingMode.SourceOver;
        if (_curVisible && _cursor != null && _sw > 0)
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(_cursor, new RectangleF(ox + (_curX - _hotX) * s, oy + (_curY - _hotY) * s, _cursor.Width * s, _cursor.Height * s));
        }

        if (!string.IsNullOrEmpty(_overlay))
        {
            var font = Ui.Font(14, FontStyle.Bold); // önbellekteki paylaşılan yazı tipi: dispose edilmez
            var size = g.MeasureString(_overlay, font, Math.Max(200, ClientSize.Width - 80));
            var box = new RectangleF((ClientSize.Width - size.Width) / 2 - 24, (ClientSize.Height - size.Height) / 2 - 18, size.Width + 48, size.Height + 36);
            using var bg = new SolidBrush(Color.FromArgb(220, Ui.Dark));
            using var fg = new SolidBrush(Ui.Light);
            using var border = new Pen(Ui.Primary, 2);
            g.FillRectangle(bg, box);
            g.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(_overlay, font, fg, box, fmt);
        }
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    // ───────────────────────────── Fare ─────────────────────────────

    private bool TryMap(Point p, out ushort nx, out ushort ny)
    {
        nx = ny = 0;
        if (_sw <= 0 || _sh <= 0) return false;
        var (s, ox, oy) = GetTransform();
        var rx = Math.Clamp((p.X - ox) / s, 0, _sw - 1);
        var ry = Math.Clamp((p.Y - oy) / s, 0, _sh - 1);
        nx = (ushort)Math.Round(rx * 65535.0 / Math.Max(1, _sw - 1));
        ny = (ushort)Math.Round(ry * 65535.0 / Math.Max(1, _sh - 1));
        return true;
    }

    private static MouseButton? MapButton(MouseButtons b) => b switch
    {
        MouseButtons.Left => MouseButton.Left,
        MouseButtons.Right => MouseButton.Right,
        MouseButtons.Middle => MouseButton.Middle,
        MouseButtons.XButton1 => MouseButton.X1,
        MouseButtons.XButton2 => MouseButton.X2,
        _ => null,
    };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _lastMouse = e.Location;
        if (!_inputEnabled || !TryMap(e.Location, out var x, out var y)) return;
        _pendingMove = new MouseInput(MouseKind.Move, MouseButton.Left, x, y, 0);
        if (_moveClock.Elapsed >= MoveInterval) FlushMove();
        else if (!_moveTimer.Enabled) _moveTimer.Start();
    }

    private void FlushMove()
    {
        _moveTimer.Stop();
        if (_pendingMove is not { } m) return;
        _pendingMove = null;
        _moveClock.Restart();
        MouseInputEvent?.Invoke(m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!Focused) Focus();
        base.OnMouseDown(e);
        if (!_inputEnabled || MapButton(e.Button) is not { } b || !TryMap(e.Location, out var x, out var y)) return;
        FlushMove();
        _buttons.Add(b);
        MouseInputEvent?.Invoke(new MouseInput(MouseKind.Down, b, x, y, 0));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_inputEnabled || MapButton(e.Button) is not { } b || !TryMap(e.Location, out var x, out var y)) return;
        FlushMove();
        if (_buttons.Remove(b)) MouseInputEvent?.Invoke(new MouseInput(MouseKind.Up, b, x, y, 0));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!_inputEnabled)
        {
            base.OnMouseWheel(e); // yalnızca izleme: 1:1 modda yerel kaydırma
            return;
        }
        if (!TryMap(e.Location, out var x, out var y)) return;
        FlushMove();
        MouseInputEvent?.Invoke(new MouseInput(MouseKind.Wheel, MouseButton.Left, x, y, (short)Math.Clamp(e.Delta, short.MinValue, short.MaxValue)));
    }

    // ───────────────────────────── Klavye ─────────────────────────────

    protected override bool IsInputKey(Keys keyData) => true;
    protected override bool IsInputChar(char charCode) => true;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        !_inputEnabled && base.ProcessCmdKey(ref msg, keyData); // kontrol sırasında form kısayolları devre dışı

    protected override bool ProcessDialogKey(Keys keyData) => !_inputEnabled && base.ProcessDialogKey(keyData);
    protected override bool ProcessDialogChar(char charCode) => !_inputEnabled && base.ProcessDialogChar(charCode);

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_GETDLGCODE:
                m.Result = DLGC_WANTALLKEYS | DLGC_WANTARROWS | DLGC_WANTTAB | DLGC_WANTCHARS;
                return;
            case WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP:
                if (HandleKey(ref m)) return; // DefWindowProc'a gitmez: Alt/F10 menüyü açmaz, Alt+F4 yerelde çalışmaz
                break;
            case WM_CHAR or WM_SYSCHAR or WM_DEADCHAR or WM_SYSDEADCHAR:
                if (HandleChar(ref m)) return;
                break;
            case WM_MOUSEHWHEEL:
                if (_inputEnabled)
                {
                    var delta = unchecked((short)((m.WParam.ToInt64() >> 16) & 0xFFFF));
                    var lp = m.LParam.ToInt64();
                    var screen = new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));
                    if (TryMap(PointToClient(screen), out var x, out var y))
                    {
                        FlushMove();
                        MouseInputEvent?.Invoke(new MouseInput(MouseKind.HWheel, MouseButton.Left, x, y, delta));
                    }
                    m.Result = 0;
                    return;
                }
                break;
        }
        base.WndProc(ref m);
    }

    private bool HandleKey(ref Message m)
    {
        var up = m.Msg is WM_KEYUP or WM_SYSKEYUP;
        var lp = m.LParam.ToInt64();
        var scan = (ushort)((lp >> 16) & 0xFF);
        var ext = ((lp >> 24) & 1) != 0;
        var vk = (int)(m.WParam.ToInt64() & 0xFFFF);

        if (vk == VK_F11)
        {
            if (!up) FullscreenToggleRequested?.Invoke(); // F11 yerelde kalır (tam ekran)
            return true;
        }
        if (!_inputEnabled) return false;
        // Önceki tuşun WM_CHAR'ları bitti (TranslateMessage hepsini bir sonraki tuş mesajından önce kuyruğa koyar).
        _expectChar = false;
        if (scan == 0) return true;
        var key = (scan, ext);

        if (!up)
        {
            // AltGr = Windows'un ürettiği sahte LCtrl + RAlt(extended), aynı zaman damgalı. Sahte LCtrl gönderilmez.
            if (scan == ScanCtrl && !ext && NextIsRightAlt(keyDown: true))
            {
                _altGrActive = true;
                return true;
            }
            // Metin modunda AltGr uzak makineye gönderilmez (karakter zaten metin olarak gidecek).
            if (Mode == KeyboardMode.Text && scan == ScanAlt && ext && _altGrActive) return true;
            if (Mode == KeyboardMode.Text && CharFollows())
            {
                _textKeys.Add(key);
                _expectChar = true;
                return true;
            }
            _pressed.Add(key); // otomatik tekrar: aynı tuş tekrar "basıldı" olarak gider
            KeyInput?.Invoke(scan, false, ext);
        }
        else
        {
            if (scan == ScanAlt && ext) _altGrActive = false;
            if (_textKeys.Remove(key)) return true;
            // Yalnızca gönderdiğimiz basışların bırakması gider (sahte LCtrl'nin bırakması dahil olmaz).
            if (_pressed.Remove(key))
            {
                KeyInput?.Invoke(scan, true, ext);
            }
            else if (scan == ScanPrintScreen && ext)
            {
                // PrintScreen: Windows yalnızca WM_KEYUP gönderir (basış sistem kısayolunca yutulur). Bas + bırak gönder.
                KeyInput?.Invoke(scan, false, ext);
                KeyInput?.Invoke(scan, true, ext);
            }
        }
        return true;
    }

    /// <summary>Kuyruktaki bir sonraki tuş mesajı aynı zaman damgalı RAlt(extended) mi?</summary>
    private bool NextIsRightAlt(bool keyDown)
    {
        if (!PeekMessage(out var next, Handle, WM_KEYFIRST, WM_KEYLAST, PM_NOREMOVE)) return false;
        var isDown = next.message is WM_KEYDOWN or WM_SYSKEYDOWN;
        var isUp = next.message is WM_KEYUP or WM_SYSKEYUP;
        if (keyDown ? !isDown : !isUp) return false;
        var nscan = (next.lParam >> 16) & 0xFF;
        var next_ext = ((next.lParam >> 24) & 1) != 0;
        return nscan == ScanAlt && next_ext && next.time == unchecked((uint)GetMessageTime());
    }

    /// <summary>Metin modu: bu tuş basışı yazdırılabilir bir karakter (veya ölü tuş) üretecek mi?</summary>
    private bool CharFollows()
    {
        // Ctrl veya (AltGr olmayan) Alt basılıysa kısayoldur → scancode.
        if (_pressed.Contains((ScanCtrl, false)) || _pressed.Contains((ScanCtrl, true))) return false;
        if (_pressed.Contains((ScanAlt, false)) || (_pressed.Contains((ScanAlt, true)) && !_altGrActive)) return false;
        // TranslateMessage, WM_KEYDOWN gönderilmeden önce WM_CHAR'ı kuyruğa koymuştur.
        if (!PeekMessage(out var next, Handle, WM_CHAR, WM_DEADCHAR, PM_NOREMOVE)) return false;
        if (next.message == WM_DEADCHAR) return true;
        var c = (char)next.wParam;
        return c >= 0x20 && c != 0x7F;
    }

    private bool HandleChar(ref Message m)
    {
        if (!_inputEnabled) return false;
        if (Mode != KeyboardMode.Text) return true; // fiziksel modda karakterler scancode olarak zaten gitti
        if (m.Msg is WM_DEADCHAR or WM_SYSDEADCHAR)
        {
            _expectChar = false;
            return true;
        }
        if (m.Msg == WM_SYSCHAR || !_expectChar) return true;

        var c = (char)(m.WParam.ToInt64() & 0xFFFF);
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
        if (text != null) TextInput?.Invoke(text);
        return true;
    }

    /// <summary>Basılı tüm tuş ve düğmeleri uzak tarafta bırakır (odak kaybı, mod değişimi, kapanış).</summary>
    public void ReleaseAllLocal()
    {
        _moveTimer.Stop();
        _pendingMove = null;
        foreach (var (scan, ext) in _pressed) KeyInput?.Invoke(scan, true, ext);
        _pressed.Clear();
        _textKeys.Clear();
        _altGrActive = false;
        _expectChar = false;
        _highSurrogate = '\0';
        if (_buttons.Count > 0)
        {
            TryMap(_lastMouse, out var x, out var y);
            foreach (var b in _buttons) MouseInputEvent?.Invoke(new MouseInput(MouseKind.Up, b, x, y, 0));
            _buttons.Clear();
        }
        if (_inputEnabled) ReleaseAllRequested?.Invoke();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        ReleaseAllLocal();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _moveTimer.Dispose();
            _cursor?.Dispose();
            _edgeClamp.Dispose();
            lock (_bufferLock)
            {
                _disposed = true;
                _buffer?.Dispose();
                _buffer = null;
            }
        }
        base.Dispose(disposing);
    }
}
