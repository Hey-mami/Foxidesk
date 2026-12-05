using System.IO;
using System.Text;
using System.Windows;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Views;
using Microsoft.Win32;

namespace FoxiDesk.Desktop.Services;

/// <summary>S5-3: oturum geçmişi sayfası, "Uyandır" (Wake-on-LAN) ve MAC kaydı.</summary>
public sealed partial class AppHost : ISessionToolsActions
{
    private readonly HostSessionHistory _hostHistory = new(SessionHistoryStores.Default);

    private void InitTools()
    {
        _vm.ToolsActions = this;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Page) && _vm.Page == MainPage.History)
                RefreshHistory();
        };
    }

    private void OnHostMac(string peerId, bool lan, string mac)
    {
        if (!_settings.SetRecentMac(peerId, lan, mac)) return;
        _settings.Save();
        RefreshRecent();
    }

    public void WakeRecent(RecentItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var mac = item.Device.Mac;
        if (!MacAddress.TryNormalize(mac, out _)) return;
        _ = WakeAsync(mac, item.Title);
    }

    private async Task WakeAsync(string mac, string title)
    {
        try
        {
            var sent = await WakeOnLan.SendAsync(mac);
            ShowNotice(sent > 0
                ? $"{title} için uyandırma sinyali gönderildi. Açılması bir dakika kadar sürebilir."
                : "Uyandırma sinyali gönderilemedi. Ağ bağlantınızı kontrol edin.");
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or InvalidOperationException or ArgumentException)
        {
            AppLog.Error("Wake-on-LAN gönderilemedi", ex);
            ShowNotice("Uyandırma sinyali gönderilemedi. Ağ bağlantınızı kontrol edin.");
        }
    }

    public void RefreshHistory()
    {
        try
        {
            _vm.SetHistory(SessionHistoryStores.Default.ReadAll());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Oturum geçmişi okunamadı", ex);
            _vm.SetHistory([]);
        }
    }

    public void ExportHistory()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Oturum geçmişini kaydet",
            FileName = $"{UiText.Product}-oturum-gecmisi-{DateTime.Now:yyyyMMdd}.csv",
            DefaultExt = ".csv",
            Filter = "CSV dosyası (*.csv)|*.csv",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(_window) != true) return;
        try
        {
            var csv = SessionHistoryStore.ToCsv(_vm.History.Select(h => h.Record));
            File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); // Excel Türkçe karakterler
            ShowNotice("Oturum geçmişi kaydedildi.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Oturum geçmişi dışa aktarılamadı", ex);
            ShowNotice("Dosya kaydedilemedi. Başka bir klasör seçip yeniden deneyin.");
        }
    }

    public void ClearHistory()
    {
        var owner = _window;
        var answer = owner != null
            ? MessageBox.Show(owner, "Oturum geçmişi bu bilgisayardan silinsin mi? Bu işlem geri alınamaz.", "Oturum geçmişi",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBoxResult.No;
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            SessionHistoryStores.Default.Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Oturum geçmişi silinemedi", ex);
        }
        RefreshHistory();
    }
}
