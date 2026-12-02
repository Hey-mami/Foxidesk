using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FoxiDesk.Desktop.Views.Controls;

namespace FoxiDesk.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        WindowSetup.Apply(this, captionHeight: 52);
        vm.PropertyChanged += OnVmChanged;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public MainViewModel ViewModel => (MainViewModel)DataContext;

    /// <summary>Kapatma isteği (×, Alt+F4); bileşim kökü karar verir (oturum açıksa sheet — §5.2 3l).</summary>
    public Func<bool>? CanClose { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (CanClose != null && !CanClose()) e.Cancel = true;
        base.OnClosing(e);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Sheet) && ViewModel.Sheet != null)
            Dispatcher.BeginInvoke(FocusSheetDefault, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Sheet açılınca odak varsayılan (renkli) düğmede.</summary>
    private void FocusSheetDefault()
    {
        // Metin alanı olan sheet'te (Yeniden adlandır) odak alanda; diğerlerinde varsayılan (renkli) düğmede.
        if (FindChild<TextBox>(SheetLayer) is { } box)
        {
            Keyboard.Focus(box);
            box.SelectAll();
            return;
        }
        var target = FindDefault(SheetLayer);
        if (target != null) Keyboard.Focus(target);
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private static Button? FindDefault(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button { IsDefault: true } b) return b;
            if (FindDefault(child) is { } found) return found;
        }
        return null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var vm = ViewModel;
        if (vm.Sheet != null)
        {
            if (e.Key == Key.Escape)
            {
                var cancel = vm.Sheet switch
                {
                    MessageSheetViewModel m => m.Cancel,
                    KeyChangedViewModel k => k.CancelCommand,
                    RenameSheetViewModel r => r.CancelCommand,
                    _ => null,
                };
                cancel?.Execute(null);
                e.Handled = true;
            }
            return;
        }
        // Ctrl+1…4: sayfalar arası (§4.11)
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            MainPage? page = e.Key switch
            {
                Key.D1 or Key.NumPad1 => MainPage.Host,
                Key.D2 or Key.NumPad2 => MainPage.Connect,
                Key.D3 or Key.NumPad3 => MainPage.Devices,
                Key.D4 or Key.NumPad4 => MainPage.Settings,
                _ => null,
            };
            if (page is { } p)
            {
                vm.Page = p;
                e.Handled = true;
            }
        }
    }
}
