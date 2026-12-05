using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer.Logic;
using FoxiDesk.Desktop.Views.Controls;

namespace FoxiDesk.Desktop.Views;

/// <summary>S5-3: uzak sistem bilgisi (kopyala düğmeli). Viewer açar; yalnızca onaylı oturumda istenir.</summary>
public partial class SystemInfoWindow : Window
{
    private readonly DispatcherTimer _copiedTimer;

    public SystemInfoWindow(RemoteSystemInfo info, string peerLabel)
    {
        ArgumentNullException.ThrowIfNull(info);
        InitializeComponent();
        Title = $"Sistem bilgisi – {peerLabel} – {UiText.Product}";
        Caption.Text = $"{UiText.Product} — Sistem bilgisi";
        Heading.Text = $"Sistem bilgisi — {peerLabel}";
        RowsList.ItemsSource = SystemInfoText.Rows(info);
        var text = SystemInfoText.PlainText(info, peerLabel);
        WindowSetup.Apply(this, captionHeight: 44, resizable: false);
        _copiedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _copiedTimer.Tick += (_, _) => { _copiedTimer.Stop(); CopyLabel.Text = "Kopyala"; };
        CopyButton.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(text);
                CopyLabel.Text = "Kopyalandı";
            }
            catch (ExternalException)
            {
                CopyLabel.Text = "Pano meşgul, yeniden deneyin";
            }
            _copiedTimer.Stop();
            _copiedTimer.Start();
        };
        CloseButton.Click += (_, _) => Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _copiedTimer.Stop();
        base.OnClosed(e);
    }
}
