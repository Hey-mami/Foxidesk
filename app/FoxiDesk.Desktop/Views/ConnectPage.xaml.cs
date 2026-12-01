using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FoxiDesk.Desktop.Views;

public partial class ConnectPage : UserControl
{
    public ConnectPage() => InitializeComponent();

    /// <summary>"IP adresiyle bağlanın": odağı ID/IP alanına taşır.</summary>
    private void FocusTarget(object sender, RoutedEventArgs e) => Keyboard.Focus(Target);
}
