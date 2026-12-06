using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views;
using Microsoft.Win32;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>S5-3: "Oturum araçları" menüsü (kısayollar, ekran görüntüsü, kalite, sistem bilgisi, yeniden başlatma).</summary>
public partial class ViewerWindow : IViewerToolsView
{
    private SystemKeyHook? _keyHook;
    private ContextMenu? _toolsMenu;
    private MenuItem? _captureItem;
    private MenuItem? _qualityInfoItem;
    private readonly List<(MenuItem Item, QualityPreset Preset)> _qualityItems = [];

    /// <summary>Kurucudan: araç menüsünü hazırlar.</summary>
    private void InitTools()
    {
        _toolsMenu = BuildToolsMenu();
        SessionToolsButton.Click += (_, _) => OpenToolsMenu(SessionToolsButton);
        PullToolsButton.Click += (_, _) => OpenToolsMenu(PullToolsButton);
        Deactivated += (_, _) => _keyHook?.ReleaseCaptured();
        _vm.HostMacReceived += (id, mac) => HostMacReceived?.Invoke(id, mac);
    }

    /// <summary>Host MAC adresini bildirdi (Wake-on-LAN için son bağlantılara kaydedilir): (hedef ID, MAC). UI iş parçacığında.</summary>
    public event Action<string, string>? HostMacReceived;

    /// <summary>Oturum geçmişi deposu (null: yazılmaz).</summary>
    public FoxiDesk.Core.Diagnostics.SessionHistoryStore? History
    {
        get => _vm.History;
        init => _vm.History = value;
    }

    private MenuItem? _credentialItem;

    /// <summary>Oturum açma ekranına (etki alanı dahil) kullanıcı adı + şifre yazdırma penceresi.</summary>
    private void OpenCredentialWindow()
    {
        if (!_vm.CanUseShortcuts) return;
        Action? sas = _vm.SasCommand.CanExecute(null) ? () => _vm.SasCommand.Execute(null) : null;
        var w = new CredentialWindow(_vm.PeerLabel, text =>
        {
            _vm.SendText(text);
            FocusRemote();
        }, sas) { Owner = this };
        w.ShowDialog();
    }

    private ContextMenu BuildToolsMenu()
    {
        _qualityItems.Clear();
        var menu = new ContextMenu { DataContext = _vm };

        var shortcuts = new MenuItem { Header = Label("Kısayol gönder") };
        foreach (var s in RemoteShortcuts.All)
        {
            shortcuts.Items.Add(new MenuItem
            {
                Header = Label(s.Label),
                Command = _vm.ShortcutCommand,
                CommandParameter = s.Id,
            });
        }
        menu.Items.Add(shortcuts);

        _captureItem = new MenuItem
        {
            Header = Label("Sistem kısayollarını uzak bilgisayara gönder"),
            IsCheckable = true,
            ToolTip = "Açıkken bu pencere öndeyken Win, Alt+Tab, Ctrl+Esc ve PrtSc uzak bilgisayara gider.",
        };
        _captureItem.Click += (_, _) => _vm.CaptureSystemKeys = _captureItem.IsChecked;
        menu.Items.Add(_captureItem);
        menu.Items.Add(new Separator());

        menu.Items.Add(new MenuItem { Header = Label("Ekran görüntüsü kaydet…"), Command = _vm.ScreenshotCommand });

        var quality = new MenuItem { Header = Label("Görüntü kalitesi") };
        foreach (var p in new[] { QualityPreset.BestQuality, QualityPreset.Balanced, QualityPreset.Fastest })
        {
            var item = new MenuItem
            {
                Header = Label(ViewerViewModel.PresetLabel(p)),
                ToolTip = ViewerViewModel.PresetHint(p),
                IsCheckable = true,
                Command = _vm.QualityCommand,
                CommandParameter = p,
            };
            _qualityItems.Add((item, p));
            quality.Items.Add(item);
        }
        quality.Items.Add(new Separator());
        _qualityInfoItem = new MenuItem { IsEnabled = false };
        quality.Items.Add(_qualityInfoItem);
        menu.Items.Add(quality);

        _credentialItem = new MenuItem
        {
            Header = Label("Kullanıcı adı ve şifre yaz…"),
            ToolTip = "Uzak bilgisayarın oturum açma (etki alanı) ekranına yazar. Hiçbir yere kaydedilmez.",
        };
        _credentialItem.Click += (_, _) => OpenCredentialWindow();
        menu.Items.Add(_credentialItem);
        menu.Items.Add(new MenuItem { Header = Label("Sistem bilgisi…"), Command = _vm.SystemInfoCommand });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = Label("Bilgisayarı yeniden başlat…"), Command = _vm.RestartCommand });
        return menu;
    }

    /// <summary>Karşı taraftan gelebilecek metin içermez; yine de erişim tuşu (_) yorumlanmasın diye TextBlock.</summary>
    private static TextBlock Label(string text) => new() { Text = text };

    private void RefreshToolsMenu()
    {
        if (_captureItem != null)
        {
            _captureItem.IsChecked = _vm.CaptureSystemKeys;
            _captureItem.IsEnabled = _vm.CanUseShortcuts;
        }
        foreach (var (item, p) in _qualityItems) item.IsChecked = _vm.QualityPreset == p;
        if (_credentialItem != null) _credentialItem.IsEnabled = _vm.CanUseShortcuts;
        if (_qualityInfoItem != null) _qualityInfoItem.Header = Label($"Şu an: {_vm.FpsText} · {_vm.BitrateText}");
    }

    private void OpenToolsMenu(FrameworkElement target)
    {
        if (_toolsMenu is not { } menu) return;
        RefreshToolsMenu();
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ───────────────────────────── IViewerToolsView ─────────────────────────────

    void IViewerToolsView.SetSystemKeyCapture(bool on)
    {
        if (_sample) return;
        if (on)
        {
            _keyHook ??= new SystemKeyHook(IsSystemKeyCaptureActive, (scan, up, ext) => _vm.SendSystemKey(scan, up, ext));
            if (!_keyHook.Install()) _vm.CaptureSystemKeys = false;
        }
        else
        {
            _keyHook?.Uninstall();
        }
    }

    /// <summary>Kancadan (UI iş parçacığı): tuş şu an uzağa alınsın mı.</summary>
    private bool IsSystemKeyCaptureActive()
    {
        if (_keyHook != null) _keyHook.CaptureModifiers = _vm.KeyboardMode == ViewerKeyboardMode.Physical;
        return IsActive && _vm.SystemKeyCaptureActive && Surface.IsKeyboardFocusWithin
               && KeySheet.Visibility != Visibility.Visible;
    }

    string? IViewerToolsView.SaveScreenshot(string defaultFileName)
    {
        var image = Surface.Snapshot();
        if (image == null) return null;
        var dialog = new SaveFileDialog
        {
            Title = "Ekran görüntüsünü kaydet",
            FileName = defaultFileName,
            DefaultExt = ".png",
            Filter = "PNG resmi (*.png)|*.png",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(this) != true) return null;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var fs = new FileStream(dialog.FileName, FileMode.Create, FileAccess.Write, FileShare.None))
            encoder.Save(fs);
        return dialog.FileName;
    }

    void IViewerToolsView.ShowSystemInfo(RemoteSystemInfo info, string peerLabel)
    {
        var w = new SystemInfoWindow(info, peerLabel) { Owner = this };
        w.Show();
    }

    bool IViewerToolsView.ConfirmRestart(string peerLabel) =>
        MessageBox.Show(this,
            $"{peerLabel} bilgisayarı yeniden başlatılsın mı?\n\nKarşı taraf onaylarsa açık programlar kapanır; kaydedilmemiş işler kaybolabilir. " +
            "Bilgisayar açılınca otomatik olarak yeniden bağlanılır.",
            "Yeniden başlat", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Kapanırken (OnClosing).</summary>
    private void CloseTools()
    {
        _keyHook?.Dispose();
        _keyHook = null;
        if (_toolsMenu != null) _toolsMenu.IsOpen = false;
    }

    /// <summary>
    /// Örnek kip: araç menüsünü açık gösterir (ekran görüntüsü senaryosu). Açılır pencere (popup) pencere çiziminde
    /// görünmediği için menü tuvalin sağ üstüne yerleştirilir.
    /// </summary>
    internal void OpenToolsMenuForSample()
    {
        _vm.CaptureSystemKeys = true;
        if (!_sample)
        {
            OpenToolsMenu(SessionToolsButton);
            return;
        }
        var menu = BuildToolsMenu();
        RefreshToolsMenu();
        // ContextMenu bir panele eklenemez (WPF yalnızca popup kökü olarak kabul eder): öğeleri aynı görünümlü
        // bir kutuya taşı.
        var items = menu.Items.Cast<object>().ToList();
        menu.Items.Clear();
        var list = new StackPanel { DataContext = _vm };
        foreach (var item in items)
        {
            if (item is UIElement el) list.Children.Add(el);
        }
        var box = new Border
        {
            Child = list,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0, 4, 0, 4),
            MinWidth = 190,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 120, 0),
        };
        box.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        box.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
        TextElement.SetFontSize(box, 13);
        box.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text");
        CanvasHost.Children.Add(box);
    }

    /// <summary>Ekran görüntüsü senaryosu için örnek viewer (araç menüsü açık).</summary>
    public static ViewerWindow CreateToolsSample()
    {
        var w = CreateSample("connected");
        w.OpenToolsMenuForSample();
        return w;
    }
}
