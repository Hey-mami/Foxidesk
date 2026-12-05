using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Views.Annotation;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>S5-1: çizim araç paleti — araç ve renk seçimi.</summary>
public partial class AnnotationPalette : UserControl
{
    public AnnotationPalette()
    {
        InitializeComponent();
        foreach (var rb in new[] { ToolPen, ToolArrow, ToolRect, ToolEllipse, ToolLaser })
            rb.Checked += OnToolChecked;
        var style = (Style)FindResource("Palette.Swatch");
        for (var i = 0; i < AnnotationRenderer.Palette.Length; i++)
        {
            var brush = new SolidColorBrush(AnnotationRenderer.Palette[i]);
            brush.Freeze();
            var rb = new RadioButton
            {
                Style = style,
                Background = brush,
                Tag = (byte)i,
                IsChecked = i == 0,
                ToolTip = AnnotationRenderer.ColorNames[i],
            };
            AutomationProperties.SetName(rb, AnnotationRenderer.ColorNames[i]);
            rb.Checked += OnColorChecked;
            Swatches.Children.Add(rb);
        }
    }

    public AnnotationTool Tool { get; private set; } = AnnotationTool.Pen;

    public byte ColorIndex { get; private set; }

    public event Action<AnnotationTool>? ToolChanged;

    public event Action<byte>? ColorChanged;

    private void OnToolChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !byte.TryParse(tag, out var t)) return;
        Tool = (AnnotationTool)t;
        ToolChanged?.Invoke(Tool);
    }

    private void OnColorChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: byte c }) return;
        ColorIndex = c;
        ColorChanged?.Invoke(c);
    }
}
