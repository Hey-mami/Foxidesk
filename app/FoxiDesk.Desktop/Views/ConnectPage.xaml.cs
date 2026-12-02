using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FoxiDesk.Desktop.Views;

public partial class ConnectPage : UserControl
{
    public ConnectPage()
    {
        InitializeComponent();
        // S4-2: şifre bağlanmaz (PasswordBox.Password bağlanabilir değil, bilerek): bağlanırken bir kez okunur ve alan temizlenir.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.UnattendedPasswordSource = () =>
                {
                    var p = UnattendedPassword.Password;
                    UnattendedPassword.Clear();
                    return p.Length > 0 ? p : null;
                };
            }
        };
    }

    /// <summary>"IP adresiyle bağlanın": odağı ID/IP alanına taşır.</summary>
    private void FocusTarget(object sender, RoutedEventArgs e) => Keyboard.Focus(Target);
}
