using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>true → Collapsed, false → Visible.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v != Visibility.Visible;
}

/// <summary>Kalite çubuğu: düzey (int) ≥ parametre (çubuk sırası 1..3) ise tam opak, değilse soluk.</summary>
public sealed class QualityBarOpacityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var level = value is int i ? i : 0;
        var bar = parameter is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : 1;
        return level >= bar ? 1.0 : 0.25;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
