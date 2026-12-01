using System.Windows;

namespace FoxiDesk.Desktop;

/// <summary>Uygulama girişi. Bileşim kökü (composition root) Ajan A tarafından doldurulur.</summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
    }
}
