using System.IO;
using System.Windows;

namespace FoxiDesk.Desktop.Views;

/// <summary>S4-2: katılımsız erişim yönetici penceresi. Şifreler PasswordBox'tan bir kez okunur, alanlar hemen temizlenir.</summary>
public partial class UnattendedAdminWindow : Window
{
    public UnattendedAdminWindow(UnattendedAdminViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        ViewModel = vm;
    }

    public UnattendedAdminViewModel ViewModel { get; }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        string p1 = Password1.Password, p2 = Password2.Password;
        try
        {
            if (ViewModel.Save(p1, p2) == null)
            {
                Password1.Clear();
                Password2.Clear();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Services.AppLog.Error("Katılımsız erişim ayarı kaydedilemedi", ex);
            MessageBox.Show(this, "Ayar kaydedilemedi: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
