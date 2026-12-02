using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FoxiDesk.Windows.Service;

/// <summary>Servisin durumu (Servis Denetim Yöneticisi).</summary>
public enum ServiceState { NotInstalled, Stopped, StartPending, StopPending, Running, Other }

/// <summary>
/// S4-2: <c>sc.exe</c> karşılığı servis kurulumu (MSI Faz 8'de). Yönetici gerekir.
/// Kurulum: dosyalar <c>Program Files\&lt;Ürün&gt;</c>'e kopyalanır (yalnızca yöneticinin yazabildiği yer; servis exe'si
/// kullanıcı yazılabilir bir dizinden asla çalıştırılmaz), veri dizinleri ACL'lenir, servis LocalSystem / otomatik
/// başlatma / hata durumunda yeniden başlatma ile kaydedilir ve başlatılır. Katılımsız erişim KAPALI kalır.
/// </summary>
public static class ServiceInstaller
{
    /// <param name="sourceDir">Kopyalanacak dosyaların dizini (çalışan exe'nin dizini).</param>
    /// <param name="installDir">Hedef (varsayılan <see cref="ServicePaths.InstallDir"/>).</param>
    /// <param name="log">İlerleme satırları (kullanıcıya gösterilir).</param>
    public static void Install(string sourceDir, string installDir, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        sourceDir = Path.GetFullPath(sourceDir);
        installDir = Path.GetFullPath(installDir);
        if (!File.Exists(Path.Combine(sourceDir, ServicePaths.ServiceExe)))
            throw new FileNotFoundException($"{ServicePaths.ServiceExe} bulunamadı: {sourceDir}");

        // Çalışan servis dosyaları kilitler: önce durdur.
        if (Query() is not (ServiceState.NotInstalled or ServiceState.Stopped))
        {
            log("Servis durduruluyor…");
            Stop(TimeSpan.FromSeconds(30));
        }

        if (!string.Equals(sourceDir.TrimEnd('\\'), installDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            log($"Dosyalar kopyalanıyor: {installDir}");
            CopyTree(sourceDir, installDir);
        }

        log("Veri dizinleri hazırlanıyor (yalnızca SYSTEM ve Yöneticiler)…");
        SecureDirectory.Ensure(ServicePaths.DataDir, usersCanRead: false);
        SecureDirectory.Ensure(ServicePaths.StatusDir, usersCanRead: true);

        string binPath = "\"" + Path.Combine(installDir, ServicePaths.ServiceExe) + "\"";
        nint scm = OpenScm(ServiceNative.SC_MANAGER_CONNECT | ServiceNative.SC_MANAGER_CREATE_SERVICE);
        try
        {
            nint svc = ServiceNative.CreateService(scm, ServicePaths.ServiceName, ServicePaths.DisplayName, ServiceNative.SERVICE_ALL_ACCESS,
                ServiceNative.SERVICE_WIN32_OWN_PROCESS, ServiceNative.SERVICE_AUTO_START, ServiceNative.SERVICE_ERROR_NORMAL,
                binPath, null, 0, null, null /* LocalSystem */, null);
            if (svc == 0)
            {
                int err = Marshal.GetLastPInvokeError();
                if (err != ServiceNative.ERROR_SERVICE_EXISTS)
                    throw new Win32Exception(err, "CreateService");
                svc = ServiceNative.OpenService(scm, ServicePaths.ServiceName, ServiceNative.SERVICE_ALL_ACCESS);
                if (svc == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "OpenService");
                if (!ServiceNative.ChangeServiceConfig(svc, ServiceNative.SERVICE_WIN32_OWN_PROCESS, ServiceNative.SERVICE_AUTO_START,
                        ServiceNative.SERVICE_ERROR_NORMAL, binPath, null, 0, null, "LocalSystem", null, ServicePaths.DisplayName))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "ChangeServiceConfig");
                log("Var olan servis güncellendi.");
            }
            else
            {
                log("Servis kaydedildi (LocalSystem, otomatik başlatma).");
            }
            try
            {
                Configure(svc);
                log("Servis başlatılıyor…");
                if (!ServiceNative.StartService(svc, 0, 0))
                {
                    int err = Marshal.GetLastPInvokeError();
                    if (err != ServiceNative.ERROR_SERVICE_ALREADY_RUNNING)
                        throw new Win32Exception(err, "StartService");
                }
                WaitFor(svc, ServiceNative.SERVICE_RUNNING, TimeSpan.FromSeconds(30));
                log("Servis çalışıyor.");
            }
            finally
            {
                ServiceNative.CloseServiceHandle(svc);
            }
        }
        finally
        {
            ServiceNative.CloseServiceHandle(scm);
        }
    }

    /// <summary>Servisi durdurur ve kaydını siler. <paramref name="removeFiles"/>: kurulum dizinini de siler (mümkünse).</summary>
    public static void Uninstall(string installDir, bool removeFiles, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (Query() == ServiceState.NotInstalled)
        {
            log("Servis kurulu değil.");
        }
        else
        {
            log("Servis durduruluyor…");
            Stop(TimeSpan.FromSeconds(30));
            nint scm = OpenScm(ServiceNative.SC_MANAGER_CONNECT);
            try
            {
                nint svc = ServiceNative.OpenService(scm, ServicePaths.ServiceName, ServiceNative.DELETE);
                if (svc == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "OpenService");
                try
                {
                    if (!ServiceNative.DeleteService(svc))
                    {
                        int err = Marshal.GetLastPInvokeError();
                        if (err != ServiceNative.ERROR_SERVICE_MARKED_FOR_DELETE)
                            throw new Win32Exception(err, "DeleteService");
                    }
                    log("Servis kaydı silindi.");
                }
                finally
                {
                    ServiceNative.CloseServiceHandle(svc);
                }
            }
            finally
            {
                ServiceNative.CloseServiceHandle(scm);
            }
        }
        if (removeFiles && Directory.Exists(installDir))
        {
            string self = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
            if (string.Equals(self, Path.GetFullPath(installDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                log($"Kurulum dizini bu program çalışırken silinemez; elle silin: {installDir}");
            }
            else
            {
                try
                {
                    Directory.Delete(installDir, recursive: true);
                    log($"Kurulum dizini silindi: {installDir}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log($"Kurulum dizini silinemedi ({ex.GetType().Name}); elle silin: {installDir}");
                }
            }
        }
    }

    public static ServiceState Query()
    {
        nint scm = ServiceNative.OpenSCManager(null, null, ServiceNative.SC_MANAGER_CONNECT);
        if (scm == 0)
            return ServiceState.Other;
        try
        {
            nint svc = ServiceNative.OpenService(scm, ServicePaths.ServiceName, ServiceNative.SERVICE_QUERY_STATUS);
            if (svc == 0)
                return Marshal.GetLastPInvokeError() == ServiceNative.ERROR_SERVICE_DOES_NOT_EXIST ? ServiceState.NotInstalled : ServiceState.Other;
            try
            {
                if (!ServiceNative.QueryServiceStatus(svc, out var st))
                    return ServiceState.Other;
                return st.dwCurrentState switch
                {
                    ServiceNative.SERVICE_STOPPED => ServiceState.Stopped,
                    ServiceNative.SERVICE_START_PENDING => ServiceState.StartPending,
                    ServiceNative.SERVICE_STOP_PENDING => ServiceState.StopPending,
                    ServiceNative.SERVICE_RUNNING => ServiceState.Running,
                    _ => ServiceState.Other,
                };
            }
            finally
            {
                ServiceNative.CloseServiceHandle(svc);
            }
        }
        finally
        {
            ServiceNative.CloseServiceHandle(scm);
        }
    }

    public static void Stop(TimeSpan timeout)
    {
        nint scm = OpenScm(ServiceNative.SC_MANAGER_CONNECT);
        try
        {
            nint svc = ServiceNative.OpenService(scm, ServicePaths.ServiceName, ServiceNative.SERVICE_STOP | ServiceNative.SERVICE_QUERY_STATUS);
            if (svc == 0)
            {
                int err = Marshal.GetLastPInvokeError();
                if (err == ServiceNative.ERROR_SERVICE_DOES_NOT_EXIST)
                    return;
                throw new Win32Exception(err, "OpenService");
            }
            try
            {
                if (!ServiceNative.ControlService(svc, ServiceNative.SERVICE_CONTROL_STOP, out _))
                {
                    int err = Marshal.GetLastPInvokeError();
                    if (err != ServiceNative.ERROR_SERVICE_NOT_ACTIVE)
                        throw new Win32Exception(err, "ControlService(STOP)");
                }
                WaitFor(svc, ServiceNative.SERVICE_STOPPED, timeout);
            }
            finally
            {
                ServiceNative.CloseServiceHandle(svc);
            }
        }
        finally
        {
            ServiceNative.CloseServiceHandle(scm);
        }
    }

    private static unsafe void Configure(nint svc)
    {
        fixed (char* desc = ServicePaths.Description)
        {
            var d = new ServiceNative.SERVICE_DESCRIPTIONW { lpDescription = desc };
            ServiceNative.ChangeServiceConfig2(svc, ServiceNative.SERVICE_CONFIG_DESCRIPTION, &d);
        }
        // Çökerse: 5 sn, 10 sn, 60 sn sonra yeniden başlat; sayaç 1 günde sıfırlanır.
        var actions = stackalloc ServiceNative.SC_ACTION[3];
        actions[0] = new ServiceNative.SC_ACTION { Type = ServiceNative.SC_ACTION_RESTART, Delay = 5_000 };
        actions[1] = new ServiceNative.SC_ACTION { Type = ServiceNative.SC_ACTION_RESTART, Delay = 10_000 };
        actions[2] = new ServiceNative.SC_ACTION { Type = ServiceNative.SC_ACTION_RESTART, Delay = 60_000 };
        var fa = new ServiceNative.SERVICE_FAILURE_ACTIONSW { dwResetPeriod = 86_400, cActions = 3, lpsaActions = actions };
        if (!ServiceNative.ChangeServiceConfig2(svc, ServiceNative.SERVICE_CONFIG_FAILURE_ACTIONS, &fa))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "ChangeServiceConfig2(FAILURE_ACTIONS)");
        // Hata koduyla (çökme olmadan) çıkışta da yeniden başlat.
        var flag = new ServiceNative.SERVICE_FAILURE_ACTIONS_FLAG { fFailureActionsOnNonCrashFailures = 1 };
        ServiceNative.ChangeServiceConfig2(svc, ServiceNative.SERVICE_CONFIG_FAILURE_ACTIONS_FLAG, &flag);
    }

    private static void WaitFor(nint svc, uint state, TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            if (!ServiceNative.QueryServiceStatus(svc, out var st))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "QueryServiceStatus");
            if (st.dwCurrentState == state)
                return;
            if (state == ServiceNative.SERVICE_RUNNING && st.dwCurrentState == ServiceNative.SERVICE_STOPPED)
                throw new InvalidOperationException($"Servis başlatılamadı (çıkış kodu {st.dwWin32ExitCode}/{st.dwServiceSpecificExitCode}). Ayrıntı: {ServicePaths.LogFile}");
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException("Servis beklenen duruma geçmedi.");
            Thread.Sleep(250);
        }
    }

    private static nint OpenScm(uint access)
    {
        nint scm = ServiceNative.OpenSCManager(null, null, access);
        return scm != 0 ? scm : throw new Win32Exception(Marshal.GetLastPInvokeError(), "OpenSCManager");
    }

    /// <summary>
    /// Yalnızca uygulamanın kendi dosyaları: iki exe'nin <c>.deps.json</c>'unda listelenen çalışma zamanı dosyaları +
    /// exe/dll/runtimeconfig. Kaynak dizindeki başka dosyalar (ör. İndirilenler'deki rastgele DLL'ler) asla
    /// Program Files'a taşınmaz.
    /// </summary>
    public static IReadOnlyList<string> AppFiles(string from)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in new[] { Path.GetFileNameWithoutExtension(ServicePaths.AppExe), Path.GetFileNameWithoutExtension(ServicePaths.ServiceExe) })
        {
            string deps = Path.Combine(from, app + ".deps.json");
            if (!File.Exists(deps))
                throw new FileNotFoundException($"{app}.deps.json bulunamadı (çerçeveye bağlı derleme çıktısından kurun).", deps);
            foreach (var f in new[] { app + ".exe", app + ".dll", app + ".deps.json", app + ".runtimeconfig.json", app + ".pdb" })
                files.Add(f);
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(deps));
            if (!doc.RootElement.TryGetProperty("targets", out var targets))
                continue;
            foreach (var target in targets.EnumerateObject())
            {
                foreach (var lib in target.Value.EnumerateObject())
                {
                    foreach (var section in new[] { "runtime", "native" })
                    {
                        if (lib.Value.TryGetProperty(section, out var rt))
                        {
                            foreach (var asset in rt.EnumerateObject())
                                files.Add(Path.GetFileName(asset.Name));
                        }
                    }
                    if (lib.Value.TryGetProperty("runtimeTargets", out var rts))
                    {
                        foreach (var asset in rts.EnumerateObject())
                            files.Add(asset.Name.Replace('/', Path.DirectorySeparatorChar));
                    }
                    // S4-4: yerelleştirilmiş uydu derlemeleri (ör. WPF "tr\PresentationFramework.resources.dll").
                    // Yayında <kültür>\<dosya> olarak durur; kültür adı yalnızca harf/rakam/tire olabilir.
                    if (lib.Value.TryGetProperty("resources", out var res))
                    {
                        foreach (var asset in res.EnumerateObject())
                        {
                            if (asset.Value.ValueKind == System.Text.Json.JsonValueKind.Object
                                && asset.Value.TryGetProperty("locale", out var loc) && loc.GetString() is { Length: > 0 and <= 32 } locale
                                && locale.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                                files.Add(Path.Combine(locale, Path.GetFileName(asset.Name)));
                        }
                    }
                }
            }
        }
        return [.. files.Where(f => !Path.IsPathRooted(f) && !f.Split(Path.DirectorySeparatorChar).Contains("..")
                                   && File.Exists(Path.Combine(from, f)))];
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var rel in AppFiles(from))
        {
            string src = Path.Combine(from, rel);
            if (new FileInfo(src).Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue; // bağlantı noktalarını izleme
            string dst = Path.Combine(to, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: true);
        }
    }
}
