using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views.Controls;

/// <summary>
/// ID alanı davranışı (§4.2): yalnızca rakam; yazarken 3-3-3 gruplar ("482 9" → "482 913 075"), imleç gruplamadan sonra
/// doğru yerde kalır; yapıştırmada boşluk/tire/nokta temizlenir. <see cref="AllowIpProperty"/> açıkken (yerel ağ) nokta
/// içeren giriş IPv4 sayılır ve biçimlenmez. 9'dan fazla hane kesilmez; doğrulama satır içi hata verir.
/// </summary>
public static class IdInput
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(IdInput), new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty AllowIpProperty =
        DependencyProperty.RegisterAttached("AllowIp", typeof(bool), typeof(IdInput), new PropertyMetadata(false));

    private static readonly DependencyProperty BusyProperty =
        DependencyProperty.RegisterAttached("Busy", typeof(bool), typeof(IdInput), new PropertyMetadata(false));

    public static bool GetIsEnabled(DependencyObject o) => (bool)o.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject o, bool v) => o.SetValue(IsEnabledProperty, v);
    public static bool GetAllowIp(DependencyObject o) => (bool)o.GetValue(AllowIpProperty);
    public static void SetAllowIp(DependencyObject o, bool v) => o.SetValue(AllowIpProperty, v);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;
        if ((bool)e.NewValue)
        {
            tb.PreviewTextInput += OnPreviewTextInput;
            tb.TextChanged += OnTextChanged;
            DataObject.AddPastingHandler(tb, OnPasting);
            InputMethod.SetIsInputMethodEnabled(tb, false);
        }
        else
        {
            tb.PreviewTextInput -= OnPreviewTextInput;
            tb.TextChanged -= OnTextChanged;
            DataObject.RemovePastingHandler(tb, OnPasting);
        }
    }

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        var tb = (TextBox)sender;
        var allowIp = GetAllowIp(tb);
        foreach (var c in e.Text)
        {
            if (char.IsAsciiDigit(c) || c == ' ') continue;
            if (allowIp && c is '.' or ':') continue;
            e.Handled = true;
            return;
        }
    }

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        var tb = (TextBox)sender;
        if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
        {
            e.CancelCommand();
            return;
        }
        var text = (e.SourceDataObject.GetData(DataFormats.UnicodeText, true) as string ?? "").Trim();
        var cleaned = CleanPaste(text, GetAllowIp(tb));
        e.CancelCommand();
        tb.SelectedText = cleaned;
        tb.CaretIndex = tb.SelectionStart + tb.SelectionLength;
        tb.SelectionLength = 0;
    }

    /// <summary>Yapıştırılan metni temizler: ID biçimleri ("482-913-075", "482.913.075") rakamlara iner; IPv4 korunur.</summary>
    public static string CleanPaste(string text, bool allowIp)
    {
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        var idLike = text.All(c => char.IsAsciiDigit(c) || c is ' ' or '-' or '.' or ' ')
                     && (!text.Contains('.', StringComparison.Ordinal) || text.Split('.').Length <= 3);
        if (idLike) return digits;
        if (allowIp) return new string(text.Where(c => char.IsAsciiDigit(c) || c is '.' or ':').ToArray());
        return digits;
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var tb = (TextBox)sender;
        if ((bool)tb.GetValue(BusyProperty)) return;
        var text = tb.Text;
        if (text.Contains('.', StringComparison.Ordinal) || text.Contains(':', StringComparison.Ordinal)) return; // IPv4: biçimlenmez
        var caret = Math.Min(tb.CaretIndex, text.Length);
        var digitsBefore = text[..caret].Count(char.IsAsciiDigit);
        var formatted = UiText.GroupDigits(text);
        if (formatted == text) return;
        tb.SetValue(BusyProperty, true);
        try
        {
            tb.Text = formatted;
            var pos = 0;
            var seen = 0;
            while (pos < formatted.Length && seen < digitsBefore)
            {
                if (char.IsAsciiDigit(formatted[pos])) seen++;
                pos++;
            }
            tb.CaretIndex = pos;
        }
        finally
        {
            tb.SetValue(BusyProperty, false);
        }
    }
}
