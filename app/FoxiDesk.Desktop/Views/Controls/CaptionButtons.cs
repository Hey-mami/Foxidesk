using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shell;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views.Controls;

/// <summary>
/// Pencere düğmeleri (simge durumu / büyüt / kapat) — Windows'taki gibi sağda (§1.7, sahte "trafik ışıkları" yok).
/// <see cref="WindowChrome"/> ile özel başlık alanı kullanan pencerelerde kullanılır.
/// </summary>
public sealed class CaptionButtons : StackPanel
{
    public static readonly DependencyProperty ShowMinMaxProperty =
        DependencyProperty.Register(nameof(ShowMinMax), typeof(bool), typeof(CaptionButtons), new PropertyMetadata(true, (d, _) => ((CaptionButtons)d).Build()));

    public CaptionButtons()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        WindowChrome.SetIsHitTestVisibleInChrome(this, true);
        Build();
    }

    public bool ShowMinMax
    {
        get => (bool)GetValue(ShowMinMaxProperty);
        set => SetValue(ShowMinMaxProperty, value);
    }

    private void Build()
    {
        Children.Clear();
        if (ShowMinMax)
        {
            Children.Add(Make("Icon.min", "Simge durumuna küçült", "Button.Caption", w => w.WindowState = WindowState.Minimized));
            Children.Add(Make("Icon.max", "Büyüt", "Button.Caption",
                w => w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
        }
        Children.Add(Make("Icon.x", "Kapat", "Button.CaptionClose", w => w.Close()));
    }

    private Button Make(string icon, string name, string style, Action<Window> act)
    {
        var b = new Button { ToolTip = name };
        b.SetResourceReference(StyleProperty, style);
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        var ic = new Icon { Width = 14, Height = 14, StrokeThickness = 1.4 };
        ic.SetResourceReference(Icon.DataProperty, icon);
        ic.SetBinding(Control.ForegroundProperty, new Binding(nameof(Control.Foreground)) { Source = b });
        b.Content = ic;
        b.Click += (_, _) =>
        {
            if (Window.GetWindow(this) is { } w) act(w);
        };
        return b;
    }
}

/// <summary>Ortak pencere kurulumu: WindowChrome (özel başlık alanı), malzeme (Backdrop) ve büyütülmüş pencere kenar payı.</summary>
public static class WindowSetup
{
    public static void Apply(Window w, double captionHeight, bool resizable = true, bool mica = true)
    {
        WindowChrome.SetWindowChrome(w, new WindowChrome
        {
            CaptionHeight = captionHeight,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = resizable ? SystemParameters.WindowResizeBorderThickness : new Thickness(0),
            UseAeroCaptionButtons = false,
            CornerRadius = new CornerRadius(0),
        });
        Backdrop.Attach(w, mica);
        // Büyütülmüş WindowChrome penceresi ekran kenarından taşar: içerik kenar payıyla içeri alınır.
        w.StateChanged += (_, _) =>
        {
            if (w.Content is FrameworkElement root)
            {
                var t = SystemParameters.WindowResizeBorderThickness;
                root.Margin = w.WindowState == WindowState.Maximized
                    ? new Thickness(t.Left + 4, t.Top + 4, t.Right + 4, t.Bottom + 4)
                    : new Thickness(0);
            }
        };
        w.SetResourceReference(FrameworkElement.StyleProperty, "Window.App");
        w.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => w.Close()));
    }
}
