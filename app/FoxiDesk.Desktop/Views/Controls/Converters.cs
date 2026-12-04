using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FoxiDesk.Desktop.Views.Controls;

/// <summary>null değilse true (boş metin de false).</summary>
public sealed class NullToBool : IValueConverter
{
    public static readonly NullToBool Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            null => false,
            string s => s.Length > 0,
            _ => true,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>true/dolu → Visible; parametre "!" ise tersi.</summary>
public sealed class VisibleIf : IValueConverter
{
    public static readonly VisibleIf Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var on = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            _ => true,
        };
        if (parameter as string == "!") on = !on;
        return on ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Değer parametreye eşitse true (enum → RadioButton.IsChecked); geri dönüşte true ise parametreyi verir.</summary>
public sealed class EqualsTo : IValueConverter
{
    public static readonly EqualsTo Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value != null && parameter != null && string.Equals(value.ToString(), parameter.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not true || parameter == null) return Binding.DoNothing;
        var t = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (t == typeof(bool)) return bool.Parse(parameter.ToString()!);
        if (t == typeof(int)) return int.Parse(parameter.ToString()!, CultureInfo.InvariantCulture);
        return t.IsEnum ? Enum.Parse(t, parameter.ToString()!) : parameter;
    }
}

/// <summary>Değer parametreye eşitse Visible (sayfa/adım seçimi).</summary>
public sealed class VisibleIfEquals : IValueConverter
{
    public static readonly VisibleIfEquals Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var p = parameter?.ToString() ?? "";
        var neg = p.StartsWith('!');
        if (neg) p = p[1..];
        var eq = value != null && p.Split('|').Contains(value.ToString(), StringComparer.Ordinal);
        return eq != neg ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Tüm değerler true ise Visible.</summary>
public sealed class AllTrueVisible : IMultiValueConverter
{
    public static readonly AllTrueVisible Instance = new();

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values.All(v => v is true) ? Visibility.Visible : Visibility.Collapsed;

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => [];
}

/// <summary>Metnin ilk harfi (logo).</summary>
public sealed class FirstLetter : IValueConverter
{
    public static readonly FirstLetter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } s ? s[..1] : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Soluk (8 sn duyurusuz) cihaz satırının simge opaklığı: true → 0,55 (yalnızca simge; metin karşıtlığı korunur).</summary>
public sealed class StaleOpacity : IValueConverter
{
    public static readonly StaleOpacity Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? 0.55 : 1.0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
