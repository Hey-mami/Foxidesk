using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Desktop.Viewer.Logic;
using CoreMouseButton = FoxiDesk.Core.Platform.MouseButton;
using WpfMouseButton = System.Windows.Input.MouseButton;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>
/// Uzak ekran yüzeyi (WinForms <c>RemoteView</c>'in WPF karşılığı).
/// - Karolar çözme iş parçacığında JPEG'den çözülür, UI iş parçacığında <see cref="WriteableBitmap"/>'e yalnızca değişen
///   dikdörtgenler kopyalanır (Lock/AddDirtyRect). Karolarda çağıran UI kopyalamayı bekler (ACK = doğal geri basınç).
///   Video (S7 P6): UI yalnızca en son kareyi çizer (<see cref="DrawVideo"/>), çözme iş parçacığı UI'ı beklemez.
/// - Uzak imleç bindirmesi (şekil + sıcak nokta); kontrol modunda uzak imleç görünürken yerel imleç gizlenir.
/// - Sığdır (yalnızca küçültür) / 1:1 (her uzak piksel bir ekran pikseli, kaydırma çubuklu).
/// - Klavye: <see cref="ComponentDispatcher.ThreadFilterMessage"/> ile ham WM_KEY*/WM_CHAR mesajları WPF'ten ÖNCE
///   alınır (WPF tuşları WndProc kancasından önce, ön işlemede yönlendirilmiş olaylara çevirip Tab/ok/Alt'ı tüketir).
///   Pencere kancası (<see cref="HwndSource.AddHook"/>) yatay tekerlek ve Alt menü (SC_KEYMENU) için kullanılır.
/// </summary>
internal sealed class RemoteSurface : Border
{
    private readonly ScrollViewer _scroll;
    private readonly Viewbox _viewbox;
    private readonly Grid _content;
    private readonly Image _image;
    private readonly Canvas _overlay;
    private readonly Image _cursorImage;
    private readonly KeyTranslator _keys = new();
    private readonly MoveThrottle _throttle = new(MoveThrottle.DefaultInterval);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _moveTimer;
    private readonly HashSet<CoreMouseButton> _buttons = [];
    private readonly LocalCursorPolicy _cursorPolicy = new(); // S7 (P3): imleç yerelde çizilir

    private WriteableBitmap? _bitmap;
    private int _sw, _sh;
    private double _dipPerPixel = 1;
    private bool _fit = true;
    private bool _inputEnabled;
    private bool _hasCursorShape;
    private bool _curVisible;
    private int _curX, _curY, _hotX, _hotY, _curW, _curH;
    private Point _lastMouse;
    private volatile bool _closed;

    private Window? _window;
    private HwndSource? _hwndSource;
    private nint _hwnd;

    public event Action<ushort, bool, bool>? KeyInput;     // scancode, up, extended
    public event Action<string>? RemoteTextInput;
    public event Action<MouseInput>? MouseInputEvent;
    public event Action? ReleaseAllRequested;
    public event Action? FullscreenToggleRequested;
    /// <summary>S7: Ctrl+Shift+D (kontrol modunda uzağa gitmez).</summary>
    public event Action? StatsToggleRequested;
    /// <summary>UI iş parçacığında, bir TILES güncellemesi uygulanınca.</summary>
    public event Action? FrameApplied;
    /// <summary>UI iş parçacığında, ilk görüntü geldiğinde veya ekran boyutu değiştiğinde.</summary>
    public event Action? ImageSizeChanged;

    public RemoteSurface()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        AllowDrop = true;
        SetResourceReference(BackgroundProperty, "Viewer.CanvasBrush");

        _image = new Image { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _cursorImage = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        RenderOptions.SetBitmapScalingMode(_cursorImage, BitmapScalingMode.Linear);
        _overlay = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        _overlay.Children.Add(_cursorImage);
        _content = new Grid { UseLayoutRounding = true, SnapsToDevicePixels = true, Visibility = Visibility.Collapsed };
        _content.Children.Add(_image);
        _content.Children.Add(_overlay);
        _viewbox = new Viewbox
        {
            Child = _content,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _scroll = new ScrollViewer
        {
            Content = _viewbox,
            Focusable = false,
            UseLayoutRounding = true,
            Background = Brushes.Transparent,
            PanningMode = PanningMode.None,
        };
        Child = _scroll;
        ApplyScaleMode();

        _moveTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = MoveThrottle.DefaultInterval };
        _moveTimer.Tick += (_, _) => FlushMove();

        _keys.Key += (scan, up, ext) => KeyInput?.Invoke(scan, up, ext);
        _keys.Text += t => RemoteTextInput?.Invoke(t);
        _keys.FullscreenToggle += () => FullscreenToggleRequested?.Invoke();
        _keys.StatsToggle += () => StatsToggleRequested?.Invoke();
    }

    /// <summary>
    /// Erişilebilirlik / UI Automation: yüzey ekran okuyuculara ve otomasyona "Uzak ekran" bölmesi olarak görünür
    /// (Border varsayılan olarak UIA ağacında yer almaz). Duman testi konumunu buradan okur; davranış değişmez.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new SurfaceAutomationPeer(this);

    private sealed class SurfaceAutomationPeer(RemoteSurface owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
        protected override string GetClassNameCore() => nameof(RemoteSurface);
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }

    /// <summary>Görüntü var mı (ilk karo geldi mi)?</summary>
    public bool HasImage => _sw > 0;

    public int RemoteWidth => _sw;
    public int RemoteHeight => _sh;

    public ViewerKeyboardMode Mode
    {
        get => _keys.Mode;
        set => _keys.Mode = value;
    }

    /// <summary>Kontrol izni varsa ve oturum açıksa true. Kapatılınca basılı her şey bırakılır.</summary>
    public bool InputEnabled
    {
        get => _inputEnabled;
        set
        {
            if (_inputEnabled == value) return;
            if (!value) ReleaseAllLocal();
            _inputEnabled = value;
            _keys.InputEnabled = value;
            if (!value) _cursorPolicy.Reset();
            PlaceCursor();
            UpdateLocalCursor();
        }
    }

    private bool _mouseSuppressed;

    /// <summary>
    /// S5-1: çizim kipi — fare uzak bilgisayara gönderilmez (klavye etkilenmez). Açılınca basılı fare düğmeleri bırakılır.
    /// </summary>
    public bool MouseSuppressed
    {
        get => _mouseSuppressed;
        set
        {
            if (_mouseSuppressed == value) return;
            if (value)
            {
                _moveTimer.Stop();
                _throttle.Clear();
                ReleaseButtons();
                _cursorPolicy.Reset();
            }
            _mouseSuppressed = value;
            PlaceCursor();
        }
    }

    private bool MouseLive => _inputEnabled && !_mouseSuppressed;

    /// <summary>S5-1: uzak görüntüyle aynı boyut/ölçekte, imlecin üstünde bir katman ekler (ör. çizim katmanı).</summary>
    internal void AddContentLayer(UIElement layer) => _content.Children.Add(layer);

    public bool FitToWindow
    {
        get => _fit;
        set
        {
            if (_fit == value) return;
            _fit = value;
            ApplyScaleMode();
        }
    }

    private void ApplyScaleMode()
    {
        if (_fit)
        {
            _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _viewbox.Stretch = Stretch.Uniform;
            _viewbox.StretchDirection = StretchDirection.DownOnly;
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        }
        else
        {
            _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _viewbox.Stretch = Stretch.None;
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        }
    }

    // ───────────────────────────── Pencereye bağlanma ─────────────────────────────

    /// <summary>Pencerenin tutamacı oluşunca çağrılır: klavye filtresi ve pencere kancası.</summary>
    public void Attach(Window window)
    {
        _window = window;
        _hwnd = new WindowInteropHelper(window).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
        UpdateDpi();
    }

    /// <summary>Pencere kapanırken: basılı her şeyi bırakır, kancaları kaldırır, karo uygulamayı durdurur.</summary>
    public void Detach()
    {
        ReleaseAllLocal();
        InputEnabled = false;
        _closed = true;
        _moveTimer.Stop();
        ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    /// <summary>Klavye girdisi şu an uzak tarafa mı yönlendiriliyor?</summary>
    private bool OwnsKeyboard => _window is { IsActive: true } && IsKeyboardFocused;

    private void OnThreadFilterMessage(ref MSG msg, ref bool handled)
    {
        if (handled || msg.hwnd != _hwnd || _closed) return;
        var m = msg.message;
        if (KeyTranslator.IsKeyMessage(m))
        {
            if (!OwnsKeyboard) return;
            if (_inputEnabled)
            {
                // WPF'e gitmeyecek: WM_CHAR'ları (metin modu, ileriye bakış) kendimiz üretiriz.
                ViewerNative.Translate(in msg);
            }
            var look = new ViewerNative.Lookahead(_hwnd, unchecked((uint)msg.time));
            handled = _keys.HandleKey(m, msg.wParam.ToInt64(), msg.lParam.ToInt64(), look);
        }
        else if (KeyTranslator.IsCharMessage(m))
        {
            if (!OwnsKeyboard) return;
            handled = _keys.HandleChar(m, msg.wParam.ToInt64());
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case ViewerNative.WM_MOUSEHWHEEL when MouseLive && IsMouseOver && !_closed:
            {
                var delta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
                var lp = lParam.ToInt64();
                var screen = new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));
                if (PresentationSource.FromVisual(_content) != null && TryMap(_content.PointFromScreen(screen), out var x, out var y))
                {
                    FlushMove();
                    MouseInputEvent?.Invoke(new MouseInput(MouseKind.HWheel, CoreMouseButton.Left, x, y, delta));
                }
                handled = true;
                return 0;
            }
            case ViewerNative.WM_SYSCOMMAND when _inputEnabled && OwnsKeyboard && (wParam.ToInt64() & 0xFFF0) == ViewerNative.SC_KEYMENU:
                handled = true; // Alt/F10 pencere menüsünü açmasın (tuşlar uzak tarafa gidiyor)
                return 0;
        }
        return 0;
    }

    // ───────────────────────────── Görüntü ─────────────────────────────

    private sealed record DecodedTile(PixelRect Rect, byte[] Pixels);

    /// <summary>
    /// Ağ iş parçacığından çağrılır. JPEG'leri çözer (bozuk/taşan karolar atlanır), UI iş parçacığında bitmap'e kopyalar
    /// ve bitmesini bekler (en fazla 2 sn).
    /// </summary>
    public void ApplyTiles(TileUpdate update)
    {
        if (_closed) return;
        int w = update.ScreenWidth, h = update.ScreenHeight;
        if (!SurfaceMath.IsValidScreen(w, h)) return;

        var decoded = new List<DecodedTile>(update.Tiles.Count);
        foreach (var (rect, jpeg) in update.Tiles)
        {
            if (!SurfaceMath.IsValidTile(rect, w, h, jpeg.Length)) continue;
            var px = DecodeJpeg(jpeg, rect);
            if (px != null) decoded.Add(new DecodedTile(rect, px));
        }

        try
        {
            var op = Dispatcher.InvokeAsync(() => ApplyDecoded(w, h, decoded), DispatcherPriority.Render);
            op.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is InvalidOperationException or TaskCanceledException or OperationCanceledException)
        {
            // Pencere/dağıtıcı kapanıyor.
        }
    }

    /// <summary>
    /// S7 (P6): UI iş parçacığında. Video posta kutusundaki en son karenin biriken değişen bölgelerini bitmap'e kopyalar
    /// (ara kareler atlanmış olabilir; bölgeleri birikmiş olarak gelir). <see cref="WriteableBitmap"/> yeniden kullanılır,
    /// yalnızca boyut değişince yeniden oluşturulur. Çözme iş parçacığı yalnızca bu kopya süresince bekler.
    /// </summary>
    public bool DrawVideo(LatestFrameBuffer frames, out TimeSpan latency)
    {
        latency = TimeSpan.Zero;
        if (_closed)
        {
            frames.CancelSchedule();
            return false;
        }
        bool resized = false;
        bool drew = frames.Drain((bgra, w, h, stride, rects, _) =>
        {
            if (!SurfaceMath.IsValidScreen(w, h)) return;
            resized = EnsureBitmap(w, h);
            var bmp = _bitmap!;
            // Bitmap yeni oluşturulduysa (ilk kare / boyut / araya giren başka boyutta karolar) tamamı kopyalanır:
            // yalnızca değişen bölgeler kopyalanırsa geri kalanı siyah kalırdı.
            IReadOnlyList<PixelRect> toCopy = resized ? [new PixelRect(0, 0, w, h)] : rects;
            bmp.Lock();
            try
            {
                var dstStride = bmp.BackBufferStride;
                var buffer = bmp.BackBuffer;
                foreach (var r in toCopy)
                {
                    if (r.IsEmpty || r.X < 0 || r.Y < 0 || r.Right > w || r.Bottom > h) continue;
                    var rowBytes = r.Width * 4;
                    for (var y = r.Y; y < r.Bottom; y++)
                        Marshal.Copy(bgra, y * stride + r.X * 4, buffer + y * dstStride + r.X * 4, rowBytes);
                    bmp.AddDirtyRect(new Int32Rect(r.X, r.Y, r.Width, r.Height));
                }
            }
            finally
            {
                bmp.Unlock();
            }
        }, out latency, out _);
        if (!drew) return false;
        if (resized)
        {
            UpdateContentSize();
            _content.Visibility = Visibility.Visible;
            ImageSizeChanged?.Invoke();
        }
        FrameApplied?.Invoke();
        return true;
    }

    /// <summary>Bitmap yoksa veya boyut değiştiyse yeniden oluşturur (siyah). Değiştiyse true.</summary>
    private bool EnsureBitmap(int w, int h)
    {
        if (_bitmap != null && _bitmap.PixelWidth == w && _bitmap.PixelHeight == h) return false;
        _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null); // sıfır = siyah
        _image.Source = _bitmap;
        _sw = w;
        _sh = h;
        return true;
    }

    /// <summary>JPEG → Bgr32 piksel dizisi. Boyut dikdörtgenle uyuşmazsa veya veri bozuksa null.</summary>
    internal static byte[]? DecodeJpeg(byte[] jpeg, PixelRect rect)
    {
        try
        {
            using var ms = new MemoryStream(jpeg, writable: false);
            var decoder = new JpegBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                                                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            BitmapSource frame = decoder.Frames[0];
            if (!SurfaceMath.DecodedSizeMatches(rect, frame.PixelWidth, frame.PixelHeight)) return null;
            if (frame.Format != PixelFormats.Bgr32 && frame.Format != PixelFormats.Bgra32)
                frame = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
            var stride = rect.Width * 4;
            var px = new byte[stride * rect.Height];
            frame.CopyPixels(px, stride, 0);
            return px;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or IOException
                                      or InvalidOperationException or OverflowException or COMException or OutOfMemoryException)
        {
            return null; // bozuk karo (ağdan gelen veri düşmandır): atla
        }
    }

    private void ApplyDecoded(int w, int h, List<DecodedTile> tiles)
    {
        if (_closed) return;
        var resized = EnsureBitmap(w, h);
        if (tiles.Count > 0) CopyTiles(_bitmap!, tiles);
        if (resized)
        {
            UpdateContentSize();
            _content.Visibility = Visibility.Visible;
            ImageSizeChanged?.Invoke();
        }
        FrameApplied?.Invoke();
    }

    private static void CopyTiles(WriteableBitmap bmp, List<DecodedTile> tiles)
    {
        bmp.Lock();
        try
        {
            var stride = bmp.BackBufferStride;
            var buffer = bmp.BackBuffer;
            foreach (var (r, px) in tiles)
            {
                // Çözme öncesinde de doğrulandı; bitmap boyutu değişmiş olabilir: yeniden denetle.
                if (!SurfaceMath.IsValidTile(r, bmp.PixelWidth, bmp.PixelHeight, px.Length)) continue;
                var rowBytes = r.Width * 4;
                if (px.Length < rowBytes * r.Height) continue;
                for (var y = 0; y < r.Height; y++)
                    Marshal.Copy(px, y * rowBytes, buffer + (r.Y + y) * stride + r.X * 4, rowBytes);
                bmp.AddDirtyRect(new Int32Rect(r.X, r.Y, r.Width, r.Height));
            }
        }
        finally
        {
            bmp.Unlock();
        }
    }

    /// <summary>Örnek kip: hazır bir görüntüyü uzak ekran olarak gösterir (ağ yok).</summary>
    public void ShowStaticImage(BitmapSource source)
    {
        var w = source.PixelWidth;
        var h = source.PixelHeight;
        if (!SurfaceMath.IsValidScreen(w, h)) return;
        BitmapSource src = source.Format == PixelFormats.Bgr32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        ApplyDecoded(w, h, [new DecodedTile(new PixelRect(0, 0, w, h), px)]);
    }

    /// <summary>S5-3: o anki uzak görüntünün donmuş kopyası (imleç hariç). Görüntü yoksa null. UI iş parçacığında.</summary>
    public BitmapSource? Snapshot()
    {
        if (_bitmap == null) return null;
        var copy = _bitmap.Clone();
        copy.Freeze();
        return copy;
    }

    /// <summary>UI iş parçacığında çağrılır.</summary>
    public void SetCursor(CursorState state)
    {
        if (SurfaceMath.IsValidCursor(state.Shape))
        {
            var s = state.Shape!;
            var bmp = BitmapSource.Create(s.Width, s.Height, 96, 96, PixelFormats.Bgra32, null, s.Bgra, s.Width * 4);
            bmp.Freeze();
            _cursorImage.Source = bmp;
            _curW = s.Width;
            _curH = s.Height;
            _hotX = Math.Clamp(s.HotX, 0, s.Width - 1);
            _hotY = Math.Clamp(s.HotY, 0, s.Height - 1);
            _hasCursorShape = true;
        }
        _curX = state.X;
        _curY = state.Y;
        _curVisible = state.Visible;
        _cursorPolicy.OnHostPosition(state.X, state.Y, (long)_clock.Elapsed.TotalMilliseconds);
        PlaceCursor();
        UpdateLocalCursor();
    }

    private void PlaceCursor()
    {
        var show = _hasCursorShape && _curVisible && _sw > 0;
        _cursorImage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        _cursorImage.Width = _curW * _dipPerPixel;
        _cursorImage.Height = _curH * _dipPerPixel;
        // S7 (P3): denetimde şekil yerel fare konumunda (gidiş-dönüş beklenmez); aksi hâlde host'un bildirdiği konumda.
        var (x, y) = _cursorPolicy.UseLocal(MouseLive) && _cursorPolicy.Local is { } local ? local : (_curX, _curY);
        Canvas.SetLeft(_cursorImage, (x - _hotX) * _dipPerPixel);
        Canvas.SetTop(_cursorImage, (y - _hotY) * _dipPerPixel);
    }

    /// <summary>Test/tanılama: imleç şu an yerel fare konumunda mı çiziliyor?</summary>
    internal bool CursorDrawnLocally => _cursorPolicy.UseLocal(MouseLive);

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _cursorPolicy.Reset(); // yüzey dışında: host'un konumu
        PlaceCursor();
    }

    /// <summary>Uzak imleç çiziliyorsa yerel imleç gizlenir; uzak imleç görünmüyorsa yerel imleç gösterilir.</summary>
    private void UpdateLocalCursor()
    {
        Cursor = _inputEnabled && _hasCursorShape && _curVisible ? Cursors.None : null;
    }

    private void UpdateDpi()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _dipPerPixel = dpi.DpiScaleX > 0 ? 1.0 / dpi.DpiScaleX : 1.0;
        UpdateContentSize();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateDpi();
    }

    private void UpdateContentSize()
    {
        if (_sw <= 0) return;
        _content.Width = _sw * _dipPerPixel;
        _content.Height = _sh * _dipPerPixel;
        PlaceCursor();
    }

    // ───────────────────────────── Fare ─────────────────────────────

    private bool TryMap(Point p, out ushort nx, out ushort ny) =>
        SurfaceMath.TryMapToRemote(p.X, p.Y, _content.Width, _content.Height, _sw, _sh, out nx, out ny);

    private static CoreMouseButton? MapButton(WpfMouseButton b) => b switch
    {
        WpfMouseButton.Left => CoreMouseButton.Left,
        WpfMouseButton.Right => CoreMouseButton.Right,
        WpfMouseButton.Middle => CoreMouseButton.Middle,
        WpfMouseButton.XButton1 => CoreMouseButton.X1,
        WpfMouseButton.XButton2 => CoreMouseButton.X2,
        _ => null,
    };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _lastMouse = e.GetPosition(_content);
        if (!MouseLive || !TryMap(_lastMouse, out var x, out var y)) return;
        if (_content.Width > 0 && _content.Height > 0)
        {
            var px = (int)Math.Clamp(_lastMouse.X * _sw / _content.Width, 0, _sw - 1);
            var py = (int)Math.Clamp(_lastMouse.Y * _sh / _content.Height, 0, _sh - 1);
            _cursorPolicy.OnLocalMove(px, py, (long)_clock.Elapsed.TotalMilliseconds);
            PlaceCursor();
        }
        var send = _throttle.Offer(new MouseInput(MouseKind.Move, CoreMouseButton.Left, x, y, 0), _clock.Elapsed, out var needsTimer);
        if (send is { } m)
        {
            _moveTimer.Stop();
            MouseInputEvent?.Invoke(m);
        }
        else if (needsTimer && !_moveTimer.IsEnabled)
        {
            _moveTimer.Start();
        }
    }

    private void FlushMove()
    {
        _moveTimer.Stop();
        if (_throttle.Flush(_clock.Elapsed) is { } m) MouseInputEvent?.Invoke(m);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocused) Focus();
        base.OnMouseDown(e);
        if (!MouseLive || MapButton(e.ChangedButton) is not { } b || !TryMap(e.GetPosition(_content), out var x, out var y)) return;
        FlushMove();
        _buttons.Add(b);
        if (!IsMouseCaptured) CaptureMouse(); // bırakma pencere dışında da gelsin
        MouseInputEvent?.Invoke(new MouseInput(MouseKind.Down, b, x, y, 0));
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (!MouseLive || MapButton(e.ChangedButton) is not { } b || !TryMap(e.GetPosition(_content), out var x, out var y)) return;
        FlushMove();
        if (_buttons.Remove(b)) MouseInputEvent?.Invoke(new MouseInput(MouseKind.Up, b, x, y, 0));
        if (_buttons.Count == 0 && IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (!MouseLive) return; // yalnızca izleme: 1:1 modda yerel kaydırma
        e.Handled = true;
        if (!TryMap(e.GetPosition(_content), out var x, out var y)) return;
        FlushMove();
        MouseInputEvent?.Invoke(new MouseInput(MouseKind.Wheel, CoreMouseButton.Left, x, y, SurfaceMath.ClampDelta(e.Delta)));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // Yakalama dışarıdan alındıysa (ör. Alt+Tab) basılı düğmeler bırakılır.
        if (_buttons.Count > 0) ReleaseButtons();
    }

    // ───────────────────────────── Bırakma ─────────────────────────────

    /// <summary>Basılı tüm tuş ve düğmeleri uzak tarafta bırakır (odak kaybı, mod değişimi, kapanış).</summary>
    public void ReleaseAllLocal()
    {
        _moveTimer.Stop();
        _throttle.Clear();
        _keys.ReleaseAll();
        ReleaseButtons();
        if (_inputEnabled) ReleaseAllRequested?.Invoke();
    }

    private void ReleaseButtons()
    {
        if (_buttons.Count == 0) return;
        TryMap(_lastMouse, out var x, out var y);
        foreach (var b in _buttons.ToArray()) MouseInputEvent?.Invoke(new MouseInput(MouseKind.Up, b, x, y, 0));
        _buttons.Clear();
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ReleaseAllLocal();
    }
}
