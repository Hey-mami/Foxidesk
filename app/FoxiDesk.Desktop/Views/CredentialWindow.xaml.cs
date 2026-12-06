using System.Windows;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views.Controls;

namespace FoxiDesk.Desktop.Views;

/// <summary>
/// Uzak oturum açma ekranına (etki alanı dahil) kullanıcı adı + şifre yazdırır. Şifre yalnızca PasswordBox'ta durur,
/// gönderildikten sonra kutular temizlenir; diske, loga, geçmişe veya panoya yazılmaz. Metin iç TLS içinde INPUT_TEXT ile
/// gider (relay göremez); host yalnızca "Kontrol" izni varsa yazar.
/// </summary>
public partial class CredentialWindow : Window
{
    private readonly Action<string> _send;

    /// <param name="send">Metni uzak bilgisayara yazar (ör. ViewerViewModel.SendText).</param>
    /// <param name="sendSas">null değilse "Ctrl+Alt+Del gönder" düğmesi görünür.</param>
    public CredentialWindow(string peerLabel, Action<string> send, Action? sendSas)
    {
        ArgumentNullException.ThrowIfNull(send);
        InitializeComponent();
        _send = send;
        Title = $"Oturum açma bilgisi – {peerLabel} – {UiText.Product}";
        Caption.Text = $"{UiText.Product} — {peerLabel}";
        WindowSetup.Apply(this, captionHeight: 44, resizable: false);
        if (sendSas is null) SasButton.Visibility = Visibility.Collapsed;
        else SasButton.Click += (_, _) => sendSas();
        SendButton.Click += (_, _) => Send();
        CancelButton.Click += (_, _) => Close();
        Loaded += (_, _) => UserBox.Focus();
    }

    private void Send()
    {
        if (!CredentialText.LooksValidUser(UserBox.Text))
        {
            ShowError("Kullanıcı adı biçimi hatalı. Örnek: FIRMA\\ali veya ali@firma.local");
            return;
        }
        var text = CredentialText.Compose(UserBox.Text, PassBox.Password, EnterBox.IsChecked == true);
        if (text is null)
        {
            ShowError("Kullanıcı adı veya şifre girin.");
            return;
        }
        PassBox.Clear();
        _send(text);
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    protected override void OnClosed(EventArgs e)
    {
        PassBox.Clear();
        UserBox.Clear();
        base.OnClosed(e);
    }
}
