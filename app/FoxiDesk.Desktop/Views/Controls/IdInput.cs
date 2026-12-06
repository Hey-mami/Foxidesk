using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FoxiDesk.Desktop.Views.Logic;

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
            if (allowIp && (c is '.' or ':' or '-' || char.IsAsciiLetter(c))) continue; // S6-4: IP veya bilgisayar adı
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
        var cleaned = IdInputLogic.CleanPaste(text, GetAllowIp(tb));
        e.CancelCommand();
        tb.SelectedText = cleaned;
        tb.CaretIndex = tb.SelectionStart + tb.SelectionLength;
        tb.SelectionLength = 0;
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var tb = (TextBox)sender;
        if ((bool)tb.GetValue(BusyProperty)) return;
        if (IdInputLogic.Reformat(tb.Text, tb.CaretIndex) is not { } r) return; // IPv4 veya zaten biçimli
        tb.SetValue(BusyProperty, true);
        try
        {
            tb.Text = r.Text;
            tb.CaretIndex = r.Caret;
        }
        finally
        {
            tb.SetValue(BusyProperty, false);
        }
    }
}
