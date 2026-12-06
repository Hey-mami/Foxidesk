using System.ComponentModel;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>
/// Teknisyenin uzak ekran penceresi (docs/ui/design.md §5.5). Ajan A açar: <c>new Viewer.ViewerWindow(request).Show()</c>.
/// İsteğe bağlı: <see cref="IsLan"/> (hata metinleri; varsayılan: hedef IP adresiyse true), <see cref="KeyboardMode"/>
/// (ayarlardaki klavye modu), <see cref="Connected"/> (son bağlantılar), <see cref="KeyboardModeChanged"/> (ayara kaydet).
/// </summary>
public partial class ViewerWindow : Window, IViewerView
{
    private readonly ViewerViewModel _vm;
    private readonly bool _sample;
    private readonly DispatcherTimer _pullDownHideTimer;
    private readonly DispatcherTimer _hintTimer;
    private bool _started;
    private bool _fullscreen;
    private WindowState _savedState;
    private WindowStyle _savedStyle;
    private ResizeMode _savedResize;
    private Rect _savedBounds;
    private TaskCompletionSource<bool>? _keySheet;
    /// <summary>S5-4: "Oturumlar" listesindeki kaydı (örnek kipte yok).</summary>
    private ViewerSessionEntry? _sessionEntry;

    public ViewerWindow(ViewerRequest request)
        : this(request ?? throw new ArgumentNullException(nameof(request)), sample: false)
    {
    }

    private ViewerWindow(ViewerRequest? request, bool sample)
    {
        _sample = sample;
        var lan = request != null && IPAddress.TryParse(request.TargetLabel?.Trim(), out _);
        _vm = new ViewerViewModel(request, Dispatcher, lan, ViewerKeyboardMode.Physical);
        _vm.AttachView(this);
        DataContext = _vm;
        InitializeComponent();
        InitCollab(); // S5-1
        Title = _vm.WindowTitle;
        Toolbar.SizeChanged += (_, _) => UpdateToolbarDensity();
        Tools.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(UpdateToolbarDensity, DispatcherPriority.Loaded);
        // Mica (§3.2, Material.Toolbar); Windows 10 / saydamlık kapalı / yüksek karşıtlıkta düz yedek. Ekran görüntüsü modunda kapalı.
        if (!sample) Services.Backdrop.Attach(this);

        _pullDownHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pullDownHideTimer.Tick += (_, _) => { _pullDownHideTimer.Stop(); HidePullDown(); };
        _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); F11Hint.Visibility = Visibility.Collapsed; };

        Surface.KeyInput += _vm.SendKey;
        Surface.RemoteTextInput += _vm.SendText;
        Surface.MouseInputEvent += _vm.SendMouse;
        Surface.ReleaseAllRequested += _vm.SendReleaseAll;
        Surface.FullscreenToggleRequested += ToggleFullscreen;
        Surface.StatsToggleRequested += _vm.ToggleMetrics; // S7
        Surface.FrameApplied += _vm.OnFrameApplied;
        Surface.Mode = _vm.KeyboardMode;

        CanvasHost.DragEnter += OnDragOver;
        CanvasHost.DragOver += OnDragOver;
        CanvasHost.DragLeave += OnDragLeave;
        CanvasHost.Drop += OnDrop;
        PullHandle.MouseEnter += (_, _) => ShowPullDown();
        PullDown.MouseEnter += (_, _) => _pullDownHideTimer.Stop();
        PullDown.MouseLeave += (_, _) => { if (!_vm.ToolbarPinned) _pullDownHideTimer.Start(); };
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.FileManagerRequested += ShowFileManager; // S5-2
        KeySheetTrust.Click += (_, _) => CloseKeySheet(KeySheetUnderstand.IsChecked == true);
        KeySheetCancel.Click += (_, _) => CloseKeySheet(false);
        MinButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaxButton.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        CloseWindowButton.Click += (_, _) => Close();
        StateChanged += (_, _) => UpdateChromeForState();
        InitTools(); // S5-3

        if (!sample)
            Loaded += (_, _) => _sessionEntry ??= ViewerSessions.List.Add(_vm, ActivateFromSwitcher);

        // Açılış boyutu: çalışma alanının %80'i (en az 800×600 DIP).
        var area = SystemParameters.WorkArea;
        Width = Math.Max(800, area.Width * 0.8);
        Height = Math.Max(600, area.Height * 0.8);
    }

    /// <summary>Yerel ağ bağlantısı mı (hata metinleri "sunucu" demesin, kalite panelinde "Doğrudan").</summary>
    public bool IsLan
    {
        get => _vm.IsLan;
        init => _vm.IsLan = value;
    }

    /// <summary>Başlangıç klavye modu (ayarlardan).</summary>
    public ViewerKeyboardMode KeyboardMode
    {
        get => _vm.KeyboardMode;
        init
        {
            _vm.KeyboardModeIndex = value == ViewerKeyboardMode.Text ? 1 : 0;
            Surface.Mode = value;
        }
    }

    /// <summary>Onay alınınca: (hedef ID, karşı tarafın adı; paylaşılmadıysa boş). UI iş parçacığında.</summary>
    public event Action<string, string>? Connected
    {
        add => _vm.Connected += value;
        remove => _vm.Connected -= value;
    }

    /// <summary>Teknisyen klavye modunu değiştirince (ayara kaydetmek için).</summary>
    public event Action<ViewerKeyboardMode>? KeyboardModeChanged
    {
        add => _vm.KeyboardModeChanged += value;
        remove => _vm.KeyboardModeChanged -= value;
    }

    public ViewerViewModel ViewModel => _vm;

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewerViewModel.WindowTitle):
                Title = _vm.WindowTitle;
                break;
            case nameof(ViewerViewModel.ToolbarPinned):
                if (_vm.ToolbarPinned) { _pullDownHideTimer.Stop(); ShowPullDown(); }
                else if (_fullscreen && !PullDown.IsMouseOver) _pullDownHideTimer.Start();
                break;
            case nameof(ViewerViewModel.ShowMonitors):
                Dispatcher.BeginInvoke(UpdateToolbarDensity, DispatcherPriority.Loaded);
                break;
            case nameof(ViewerViewModel.State):
                if (_fullscreen && _vm.State == ViewerState.Ended) ToggleFullscreen(); // kart/eylemler görünsün
                break;
        }
    }

    /// <summary>
    /// WindowChrome ile büyütülmüş pencere ekran kenarından taşar (çerçeve kalınlığı kadar): kök kenar boşluğuyla telafi.
    /// Tam ekranda (WindowStyle=None, NoResize) çerçeve yoktur.
    /// </summary>
    private void UpdateChromeForState()
    {
        var maximized = WindowState == WindowState.Maximized;
        Root.Margin = maximized && !_fullscreen ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxIcon.Data = (System.Windows.Media.Geometry)FindResource(maximized ? "Icon.Restore" : "Icon.Max");
        MaxButton.ToolTip = maximized ? "Önceki boyutuna getir" : "Ekranı kapla";
    }

    // ───────────────────────────── Araç çubuğu yoğunluğu (§4.7) ─────────────────────────────

    /// <summary>
    /// Araç çubuğu sığmıyorsa kademeli sıkıştırır (§4.7 "önce metinler, sonra ⋯ menüsü"):
    /// 1) "Pano paylaş"/"Dosya gönder…" metinleri, 2) kalite metni gizlenir, ad ve monitör listesi daralır,
    /// 3) ölçek, klavye modu ve yenile "⋯" menüsüne, 4) kalite çipi ve "Yalnızca izleme" metni gizlenir (göz simgesi kalır),
    /// 5) tam ekran da menüye, her zaman pasif Ctrl+Alt+Del gizlenir, 6) monitör listesi menüye, ad daha da daralır,
    /// 7) "Pano paylaş" ve "Dosya gönder…" menüye (S3-12: 760 ve 640 px). "Bağlantıyı kes" ve güvenlik kodu asla taşınmaz.
    /// </summary>
    private void UpdateToolbarDensity()
    {
        try
        {
            var available = Toolbar.ActualWidth - Toolbar.Padding.Left - Toolbar.Padding.Right;
            if (available <= 0) return;
            for (var level = 0; level <= MaxDensity; level++)
            {
                ApplyDensity(level);
                if (level == MaxDensity || RequiredToolbarWidth() <= available) break;
            }
        }
        catch (InvalidOperationException e)
        {
            ViewerLog.Error("Araç çubuğu yerleşimi", e);
        }
    }

    private const int MaxDensity = 7;
    private int _density;

    private void ApplyDensity(int level)
    {
        static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        _density = level;
        ClipLabel.Visibility = Show(level < 1);
        FileLabel.Visibility = Show(level < 1);
        QualityLabel.Visibility = Show(level < 2);
        IdentityText.MaxWidth = level >= 7 ? 104 : level >= 6 ? 120 : level >= 2 ? 150 : 240;
        // §8 kural 9: ad kırpılsa da ilk ~40 karakter görünsün — dar çubukta ID satırı gizlenir (pencere başlığında var),
        // ad iki satıra sarılır.
        var tight = level >= 4;
        PeerSubtitleText.Visibility = Show(!tight);
        PeerTitleText.TextWrapping = tight ? TextWrapping.Wrap : TextWrapping.NoWrap;
        PeerTitleText.MaxHeight = tight ? 34 : double.PositiveInfinity;
        MonitorBox.MaxWidth = level >= 2 ? 140 : double.PositiveInfinity;
        var overflow = level >= 3;
        ScaleBox.Visibility = Show(!overflow);
        KeyboardBox.Visibility = Show(!overflow);
        RefreshButton.Visibility = Show(!overflow);
        OverflowButton.Visibility = Show(overflow);
        // Kalite çipinin görünürlüğü bağlı (ShowQuality): bağlamayı ezmemek için genişlikle gizlenir.
        QualityChip.MaxWidth = level >= 4 ? 0 : double.PositiveInfinity;
        QualityChip.Margin = new Thickness(level >= 4 ? 0 : 8, 0, 0, 0);
        ViewOnlyLabel.Visibility = Show(level < 4);
        FullscreenButton.Visibility = Show(level < 5);
        MenuFullscreen.Visibility = Show(level >= 5);
        CadButton.Visibility = Show(level < 5);
        SepMid.Visibility = Show(level < 5);
        SepEnd.Visibility = Show(level < 5);
        MonitorSlot.Visibility = Show(level < 6);
        ToolClipButton.Visibility = Show(level < 7);
        ToolFileButton.Visibility = Show(level < 7);
        MenuShareSep.Visibility = Show(level >= 7);
        MenuClipboard.Visibility = Show(level >= 7);
        MenuFile.Visibility = Show(level >= 7);
        ApplyCollabDensity(level); // S5-1
    }

    private double RequiredToolbarWidth()
    {
        double sum = 0;
        foreach (UIElement child in ToolbarDock.Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            sum += child.DesiredSize.Width;
        }
        ToolbarDock.InvalidateMeasure();
        return sum;
    }

    private void OnOverflowClick(object sender, RoutedEventArgs e)
    {
        if (OverflowButton.ContextMenu is not { } menu) return;
        menu.DataContext = _vm;
        MenuKeyPhysical.IsChecked = _vm.KeyboardModeIndex == 0;
        MenuKeyText.IsChecked = _vm.KeyboardModeIndex == 1;
        FillMonitorMenu();
        menu.PlacementTarget = OverflowButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Monitör listesi menüye taşındıysa (kademe 6+) alt menüyü güncel listeyle doldurur.</summary>
    private void FillMonitorMenu()
    {
        MenuMonitors.Items.Clear();
        var show = _density >= 6 && _vm.ShowMonitors;
        MenuMonitors.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        for (var i = 0; i < _vm.Monitors.Count; i++)
        {
            var index = i;
            // Metin yerelde üretilir (sayılar); yine de erişim tuşu yorumlanmasın diye TextBlock (W-5).
            var item = new MenuItem
            {
                Header = new TextBlock { Text = _vm.Monitors[i].Text },
                IsCheckable = true,
                IsChecked = i == _vm.SelectedMonitor,
            };
            item.Click += (_, _) => _vm.SelectedMonitor = index;
            MenuMonitors.Items.Add(item);
        }
    }

    private void OnMenuKeyboard(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string t } && int.TryParse(t, out var index)) _vm.KeyboardModeIndex = index;
    }

    // ───────────────────────────── Yaşam döngüsü ─────────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Surface.Attach(this);
    }

    protected override async void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_started || _sample) return;
        _started = true;
        try
        {
            await _vm.StartAsync();
        }
        catch (Exception ex)
        {
            ViewerLog.Error("Viewer başlatılamadı", ex);
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_vm.IsConnected && KeySheet.Visibility != Visibility.Visible) FocusRemote();
    }

    // ───────────────────────────── Oturumlar (S5-4) ─────────────────────────────

    private void ActivateFromSwitcher()
    {
        if (WindowState == WindowState.Minimized) WindowState = _fullscreen ? WindowState.Maximized : WindowState.Normal;
        Show();
        Activate();
        if (_vm.IsConnected && KeySheet.Visibility != Visibility.Visible) FocusRemote();
    }

    /// <summary>Açık oturumların menüsü: ad (yalnızca TextBlock — W-5) ve ID/durum; seçilen pencere öne gelir.</summary>
    private void OnSessionsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SessionsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var entry in ViewerSessions.List.Items.ToList())
        {
            var header = new StackPanel();
            header.Children.Add(new TextBlock { Text = entry.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 });
            if (entry.Subtitle.Length > 0)
                header.Children.Add(new TextBlock { Text = entry.Subtitle, FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 });
            var item = new MenuItem { Header = header, IsCheckable = false, IsChecked = entry.Is(_vm) };
            item.Click += (_, _) => entry.Activate();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        Surface.ReleaseAllLocal(); // Alt+Tab vb.: takılı tuş kalmasın
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // Odak araç çubuğundayken de F11 yerelde tam ekranı açar/kapatır (uzak yüzeydeyken filtre yakalar).
        if (e.Key == Key.F11 && !e.Handled && KeySheet.Visibility != Visibility.Visible && (_vm.IsConnected || _fullscreen))
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        // S7: Ctrl+Shift+D ölçüm paneli (kontrol modunda uzak yüzeyin filtresi yakalar ve uzağa göndermez).
        if (e.Key == Key.D && !e.Handled && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && _vm.IsConnected)
        {
            _vm.ToggleMetrics();
            e.Handled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        CloseKeySheet(false);
        if (_sessionEntry is { } entry)
        {
            _sessionEntry = null;
            ViewerSessions.List.Remove(entry);
        }
        CloseFileManagerWindow(); // S5-2
        CloseTools(); // S5-3
        _vm.OnClosing();
        Surface.Detach();
        _pullDownHideTimer.Stop();
        _hintTimer.Stop();
    }

    // ───────────────────────────── IViewerView ─────────────────────────────

    void IViewerView.ApplyTiles(TileUpdate update) => Surface.ApplyTiles(update);

    bool IViewerView.DrawVideo(LatestFrameBuffer frames, out TimeSpan latency) => Surface.DrawVideo(frames, out latency);

    void IViewerView.SetRemoteCursor(CursorState state) => Surface.SetCursor(state);

    void IViewerView.SetInputEnabled(bool on) => Surface.InputEnabled = on;

    void IViewerView.SetKeyboardMode(ViewerKeyboardMode mode) => Surface.Mode = mode;

    void IViewerView.SetFitToWindow(bool fit) => Surface.FitToWindow = fit;

    void IViewerView.ReleaseAllInput() => Surface.ReleaseAllLocal();

    public void FocusRemote()
    {
        if (KeySheet.Visibility == Visibility.Visible || !_vm.IsConnected) return;
        Surface.Focus();
        Keyboard.Focus(Surface);
    }

    string? IViewerView.ChooseFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Gönderilecek dosyayı seçin",
            CheckFileExists = true,
            Multiselect = false,
            DereferenceLinks = true,
        };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    void IViewerView.CloseWindow() => Close();

    // ───────────────────────────── Kimlik değişti sayfası ─────────────────────────────

    Task<bool> IViewerView.AskTrustNewKeyAsync(HostKeyChangedException ex)
    {
        CloseKeySheet(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _keySheet = tcs;
        KeySheetId.Text = ViewerText.FormatId(ex.TargetId);
        FillFingerprint(KeySheetExpected, ex.ExpectedHex, ex.ActualHex);
        FillFingerprint(KeySheetActual, ex.ActualHex, ex.ExpectedHex);
        KeySheetUnderstand.IsChecked = false;
        KeySheet.Visibility = Visibility.Visible;
        // Sheet araç çubuğunun altından 12 px kayarak iner (animasyon ayarı kapalıysa anında).
        if (SystemParameters.ClientAreaAnimation)
            KeySheetShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        // Varsayılan ve odak: İptal (Enter/Esc = İptal).
        Dispatcher.InvokeAsync(() => KeySheetCancel.Focus(), DispatcherPriority.Input);
        return tcs.Task;
    }

    /// <summary>Parmak izini 4'lü gruplarla yazar; öbürüyle farklı gruplar kırmızı ve kalın.</summary>
    private void FillFingerprint(System.Windows.Controls.TextBlock target, string hex, string other)
    {
        target.Inlines.Clear();
        for (var i = 0; i < hex.Length; i += 4)
        {
            var group = hex.Substring(i, Math.Min(4, hex.Length - i));
            var differs = i + group.Length > other.Length || !string.Equals(group, other.Substring(i, group.Length), StringComparison.OrdinalIgnoreCase);
            if (i > 0) target.Inlines.Add(new Run(i % 16 == 0 ? "\n" : " "));
            var run = new Run(group);
            if (differs)
            {
                run.FontWeight = FontWeights.Bold;
                run.SetResourceReference(TextElement.ForegroundProperty, "Brush.Danger");
            }
            target.Inlines.Add(run);
        }
    }

    private void CloseKeySheet(bool trust)
    {
        KeySheet.Visibility = Visibility.Collapsed;
        var tcs = _keySheet;
        _keySheet = null;
        tcs?.TrySetResult(trust);
    }

    // ───────────────────────────── Sürükle-bırak ─────────────────────────────

    private static string[]? DroppedFiles(DragEventArgs e) =>
        e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var ok = _vm.OnDragOver(DroppedFiles(e));
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        // Alt öğeler arasında gezinirken de DragLeave gelir: yalnızca tuvalden gerçekten çıkınca gizle.
        var p = e.GetPosition(CanvasHost);
        if (p.X <= 0 || p.Y <= 0 || p.X >= CanvasHost.ActualWidth || p.Y >= CanvasHost.ActualHeight) _vm.OnDragLeave();
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        _vm.OnDrop(DroppedFiles(e));
        e.Handled = true;
    }

    // ───────────────────────────── Tam ekran (6i) ─────────────────────────────

    public void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            if (!_vm.IsConnected && !_sample) return;
            _savedState = WindowState;
            _savedStyle = WindowStyle;
            _savedResize = ResizeMode;
            _savedBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            WindowState = WindowState.Normal; // stil değişmeden önce: büyütülmüş pencere görev çubuğunu da kaplasın
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            SetFullscreenVisuals(true);
            UpdateChromeForState();
        }
        else
        {
            SetFullscreenVisuals(false);
            WindowStyle = _savedStyle;
            ResizeMode = _savedResize;
            WindowState = WindowState.Normal;
            if (!_savedBounds.IsEmpty)
            {
                Left = _savedBounds.Left;
                Top = _savedBounds.Top;
                Width = _savedBounds.Width;
                Height = _savedBounds.Height;
            }
            WindowState = _savedState;
            UpdateChromeForState();
        }
        FocusRemote();
    }

    private void SetFullscreenVisuals(bool on)
    {
        _fullscreen = on;
        _vm.IsFullscreen = on;
        Toolbar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        PullHandle.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        PullDown.Visibility = on && _vm.ToolbarPinned ? Visibility.Visible : Visibility.Collapsed;
        F11Hint.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _hintTimer.Stop();
        if (on && !_sample) _hintTimer.Start();
    }

    private void ShowPullDown()
    {
        if (!_fullscreen) return;
        _pullDownHideTimer.Stop();
        if (PullDown.Visibility == Visibility.Visible) return;
        PullDown.Visibility = Visibility.Visible;
        PullHandle.Visibility = Visibility.Collapsed;
        if (!SystemParameters.ClientAreaAnimation) return;
        var slide = new DoubleAnimation(-48, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        PullDownShift.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void HidePullDown()
    {
        if (_vm.ToolbarPinned || PullDown.IsMouseOver || PullDown.IsKeyboardFocusWithin) return;
        PullDown.Visibility = Visibility.Collapsed;
        PullHandle.Visibility = _fullscreen ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────────────────────── Örnek kip ─────────────────────────────

    /// <summary>
    /// Ekran görüntüleri için ağsız örnek pencere. <paramref name="state"/>: connecting, consent, connected, viewonly,
    /// filedrop, filexfer, error, fullscreen. Sahte veriler ve üretilmiş bir örnek masaüstü görüntüsü kullanır.
    /// </summary>
    public static ViewerWindow CreateSample(string state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var w = new ViewerWindow(null, sample: true)
        {
            Width = 1100,
            Height = 700,
        };
        var s = state.Trim().ToLowerInvariant();
        w._vm.ApplySample(s == "fullscreen" ? "connected" : s);
        if (s == "metrics") w._vm.ApplyMetricsSample(); // S7
        if (s is "connected" or "viewonly" or "filedrop" or "filexfer" or "fullscreen" or "chat" or "annotate" or "metrics")
        {
            w.Surface.ShowStaticImage(SampleImages.CreateDesktop());
            w.Surface.InputEnabled = s != "viewonly";
            w.Surface.SetCursor(new CursorState(1012, 498, true, SampleImages.CreateArrowCursor()));
            w._vm.OnFrameApplied();
            w.ApplyCollabSample(s); // S5-1
        }
        if (s == "fullscreen")
        {
            w._vm.ToolbarPinned = true;
            w.WindowStyle = WindowStyle.None;
            w.SetFullscreenVisuals(true);
        }
        return w;
    }
}
