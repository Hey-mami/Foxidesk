using System.Windows;
using FoxiDesk.Desktop.Views.Controls;

namespace FoxiDesk.Desktop.Views;

/// <summary>İlk kurulum sihirbazı penceresi. Tamamlanınca DialogResult = true; × ile kapatılırsa varsayılan (yerel ağ) kullanılmaz, uygulama çıkar.</summary>
public partial class FirstRunWindow : Window
{
    public FirstRunWindow(FirstRunViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        WindowSetup.Apply(this, captionHeight: 40, resizable: false);
        vm.Completed += () =>
        {
            Completed = true;
            Close();
        };
    }

    public bool Completed { get; private set; }
}
