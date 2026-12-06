using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using FoxiDesk.Core.Service;
using FoxiDesk.Windows.Identity;
using FoxiDesk.Windows.Service;

namespace FoxiDesk.Desktop.Services;

/// <summary>S4-2: servisin herkesin okuyabildiği durum dosyası (sır içermez).</summary>
public static class ServiceStatusReader
{
    /// <summary>Servis çalışıyor ve durum dosyası taze ise durum; değilse null.</summary>
    public static ServiceStatus? ReadFresh()
    {
        try
        {
            var path = ServicePaths.StatusFile;
            if (!File.Exists(path)) return null;
            var s = ServiceConfigJson.DeserializeStatus(File.ReadAllBytes(path));
            return s != null && s.IsFresh(DateTimeOffset.UtcNow) ? s : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool IsInstalled()
    {
        try
        {
            return ServiceInstaller.Query() != ServiceState.NotInstalled;
        }
        catch (Exception ex) when (ex is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}

/// <summary>Ayarlar › Güvenlik › Katılımsız erişim kartının içeriği (salt okunur özet; değişiklik yönetici penceresinde).</summary>
public sealed record UnattendedSettingsSummary(bool ServiceInstalled, bool ServiceRunning, bool Enabled, string Title, string Body,
    IReadOnlyList<string> Devices)
{
    public bool CanManage => ServiceInstalled;
    public bool CanInstall => !ServiceInstalled;
    public bool HasDevices => Devices.Count > 0;

    /// <param name="policy">S6-2: Grup İlkesi katılımsız erişimi yasaklıyorsa kart bunu söyler (servis de reddeder).</param>
    public static UnattendedSettingsSummary Build(ServiceStatus? status, bool installed, FoxiDesk.Core.Policy.HostPolicy? policy = null)
    {
        if (policy is { UnattendedAllowed: false })
        {
            return new(installed, status != null, false, "Katılımsız erişim kurumunuz tarafından kapatıldı",
                "Bu ayar kurumunuz tarafından yönetiliyor. Her bağlantı için onay sorulur; yerel yönetici bile katılımsız erişimi açamaz.",
                []);
        }
        if (!installed)
        {
            return new(false, false, false, "Servis kurulu değil",
                "Katılımsız erişim ve oturum açma ekranına bağlanma için servis gerekir. Kurulum yönetici izni ister. " +
                "Katılımsız erişim kurulumdan sonra da KAPALI kalır.", []);
        }
        if (status == null)
        {
            return new(true, false, false, "Servis çalışmıyor",
                "Servis kurulu ama şu anda çalışmıyor. Hizmetler (services.msc) üzerinden başlatabilirsiniz.", []);
        }
        var devices = status.AllowedDevices
            .Select(d => $"{(string.IsNullOrWhiteSpace(d.Name) ? "Adsız cihaz" : d.Name)} · {UiText.ShortFingerprint(d.Spki)}")
            .ToList();
        string title = !status.UnattendedEnabled ? "Katılımsız erişim kapalı"
            : !status.PasswordSet ? "Katılımsız erişim açık ama şifre ayarlanmamış (çalışmaz)"
            : "Katılımsız erişim AÇIK";
        var body = new StringBuilder();
        body.Append(status.UnattendedEnabled
            ? "İzin listesindeki cihazlar doğru şifreyle onay sormadan bağlanabilir. Bağlantı sırasında üstteki bant yine görünür ve her deneme denetim kaydına yazılır."
            : "Her bağlantı için onay sorulur (önerilen). Açmak için yönetici izni gerekir.");
        if (status.LockedUntil is { } lk && lk > DateTimeOffset.UtcNow)
            body.Append($" Çok fazla yanlış deneme: {lk.ToLocalTime():HH:mm} saatine kadar kilitli.");
        if (!status.SasAvailable)
            body.Append(" Uzaktan Ctrl+Alt+Del kapalı (SoftwareSASGeneration ilkesi).");
        return new(true, true, status.UnattendedEnabled, title, body.ToString(), devices);
    }
}

/// <summary>S4-2: yönetici gerektiren komutlar (UAC ile yeniden başlatma) ve kurulum/kaldırma.</summary>
public static class ServiceCommands
{
    /// <summary>Bu exe'yi yönetici olarak <paramref name="arguments"/> ile başlatır (UAC). Kullanıcı vazgeçerse sessizce döner.</summary>
    public static void LaunchElevated(string arguments)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" })?.Dispose();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // Kullanıcı UAC'yi reddetti.
        }
        catch (Win32Exception ex)
        {
            AppLog.Error("Yönetici olarak başlatılamadı", ex);
        }
    }

    /// <summary><c>--install-service [--allow-sas]</c>. Çıkış kodu: 0 başarı.</summary>
    public static int Install(string[] args)
    {
        if (!SecureDirectory.IsElevated())
        {
            Show("Servis kurulumu yönetici izni gerektirir. Komutu yönetici olarak çalıştırın.", MessageBoxImage.Warning);
            return 5;
        }
        var log = new StringBuilder();
        try
        {
            ServiceInstaller.Install(AppContext.BaseDirectory, ServicePaths.InstallDir, l => log.AppendLine(l));
            bool sas = args.Contains("--allow-sas", StringComparer.OrdinalIgnoreCase);
            if (!sas && !args.Contains("--quiet", StringComparer.OrdinalIgnoreCase) && !SasSender.PolicyAllowsServices())
            {
                sas = MessageBox.Show(
                    "Uzaktan Ctrl+Alt+Del gönderilmesine izin verilsin mi?\n\n" +
                    "Bu, Windows'un \"SoftwareSASGeneration\" ilkesini servisler için açar. Oturum açma ekranına bağlanırken gerekir. " +
                    "UAC kapatılmaz.", Core.Brand.ProductName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            if (sas)
            {
                SasSender.EnablePolicyForServices();
                log.AppendLine("Uzaktan Ctrl+Alt+Del ilkesi açıldı.");
            }
            log.AppendLine("Katılımsız erişim KAPALI (açmak için: Ayarlar › Güvenlik).");
            if (!args.Contains("--quiet", StringComparer.OrdinalIgnoreCase))
                Show(log.ToString(), MessageBoxImage.Information);
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("Servis kurulamadı", ex);
            log.AppendLine($"HATA: {ex.Message}");
            Show(log.ToString(), MessageBoxImage.Error);
            return 1;
        }
    }

    /// <summary><c>--uninstall-service [--purge]</c>: --purge servis kimliğini ve ayarlarını da siler.</summary>
    public static int Uninstall(string[] args)
    {
        if (!SecureDirectory.IsElevated())
        {
            Show("Servisi kaldırmak yönetici izni gerektirir.", MessageBoxImage.Warning);
            return 5;
        }
        var log = new StringBuilder();
        try
        {
            ServiceInstaller.Uninstall(ServicePaths.InstallDir, removeFiles: true, l => log.AppendLine(l));
            if (args.Contains("--purge", StringComparer.OrdinalIgnoreCase))
            {
                if (CngDeviceIdentity.DeleteMachineKey()) log.AppendLine("Servis cihaz anahtarı silindi.");
                if (Directory.Exists(ServicePaths.DataDir)) Directory.Delete(ServicePaths.DataDir, recursive: true);
                if (Directory.Exists(ServicePaths.StatusDir)) Directory.Delete(ServicePaths.StatusDir, recursive: true);
                log.AppendLine("Servis ayarları ve denetim kaydı silindi.");
            }
            if (!args.Contains("--quiet", StringComparer.OrdinalIgnoreCase))
                Show(log.ToString(), MessageBoxImage.Information);
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("Servis kaldırılamadı", ex);
            log.AppendLine($"HATA: {ex.Message}");
            Show(log.ToString(), MessageBoxImage.Error);
            return 1;
        }
    }

    private static void Show(string text, MessageBoxImage icon) =>
        MessageBox.Show(text, Core.Brand.ProductName, MessageBoxButton.OK, icon);
}
