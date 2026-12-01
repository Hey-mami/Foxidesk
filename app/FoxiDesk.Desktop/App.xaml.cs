using System.Windows;
using System.Windows.Media;
using FoxiDesk.Core;

namespace FoxiDesk.Desktop;

/// <summary>WPF uygulama nesnesi. Bileşim kökü <see cref="Services.AppHost"/>'tadır; giriş noktası <see cref="Program"/>.</summary>
public partial class App : Application
{
    /// <summary>Logo rengi brand.json'dan (vurgu renginden bağımsız — §3.1); tema yuvalarının dışında, uygulama düzeyinde.</summary>
    public void InstallBrandResources()
    {
        Color logo;
        try
        {
            logo = (Color)ColorConverter.ConvertFromString(Brand.Color("primary"));
        }
        catch (FormatException)
        {
            logo = Color.FromRgb(0xE8, 0x64, 0x1B);
        }
        var b = new SolidColorBrush(logo);
        b.Freeze();
        Resources["Brush.Logo"] = b;
    }
}
