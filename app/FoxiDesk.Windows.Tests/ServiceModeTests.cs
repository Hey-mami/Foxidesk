using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using FoxiDesk.Core.Service;
using FoxiDesk.Windows.Identity;
using FoxiDesk.Windows.Service;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// S4-2: servis modunun Windows parçaları. Yönetici gerektirenler yükseltilmiş değilse atlanır (CI koşucusu yöneticidir).
/// Gerçek servis kur/başlat/durdur/kaldır duman testi yalnızca <c>FOXIDESK_SERVICE_SMOKE=1</c> iken çalışır (CI), geliştirici
/// makinesi değiştirilmez.
/// </summary>
public sealed class ServiceModeTests
{
    private static bool Elevated => OperatingSystem.IsWindows() && SecureDirectory.IsElevated();

    /// <summary>CI'da (FOXIDESK_SERVICE_SMOKE=1) yönetici testleri sessizce atlanamaz: koşucu yönetici değilse test düşer.</summary>
    private static bool RequireElevatedOrSkip()
    {
        if (Environment.GetEnvironmentVariable("FOXIDESK_SERVICE_SMOKE") == "1")
            Assert.True(Elevated, "CI koşucusu yönetici olmalı (servis testleri).");
        return Elevated;
    }

    [WindowsFact]
    public void Machine_key_name_is_separate_from_user_key()
    {
        Assert.NotEqual(CngDeviceIdentity.KeyName, CngDeviceIdentity.MachineKeyName);
        Assert.EndsWith("-ServiceDevice", CngDeviceIdentity.MachineKeyName, StringComparison.Ordinal);
    }

    [WindowsFact]
    public void Machine_scope_cng_key_is_created_persisted_and_deleted()
    {
        if (!RequireElevatedOrSkip()) return; // makine deposu yönetici ister
        string name = "FoxiDeskTest-Machine-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        string dir = Directory.CreateTempSubdirectory("foxisvc").FullName;
        try
        {
            byte[] spki;
            using (var id = new CngDeviceIdentity(Path.Combine(dir, "svc.cer"), name, machineKey: true))
                spki = id.SpkiSha256;
            Assert.True(CngKey.Exists(name, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey));
            Assert.False(CngKey.Exists(name, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.None));
            using (var again = new CngDeviceIdentity(Path.Combine(dir, "svc.cer"), name, machineKey: true))
                Assert.Equal(spki, again.SpkiSha256); // kalıcı: aynı kimlik
            using (var key = CngKey.Open(name, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey))
                Assert.Equal(CngExportPolicies.None, key.ExportPolicy & (CngExportPolicies.AllowExport | CngExportPolicies.AllowPlaintextExport));
        }
        finally
        {
            CngDeviceIdentity.DeleteKey(name, machineKey: true);
            Directory.Delete(dir, true);
        }
        Assert.False(CngKey.Exists(name, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey));
    }

    [WindowsFact]
    public async Task Agent_pipe_acl_allows_only_system()
    {
        string name = AgentPipe.NewName("FoxiDeskTest");
        await using var server = AgentPipe.CreateServer(name);
        var acl = server.GetAccessControl();
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var rule = Assert.Single(rules);
        Assert.Equal(AgentPipe.LocalSystem, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.True(acl.AreAccessRulesProtected, "Kalıtım kapalı olmalı.");

        // Bu test süreci SYSTEM değil (yönetici olsa bile): bağlanamamalı.
        if (!SecureDirectory.IsLocalSystem())
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut);
            Assert.Throws<UnauthorizedAccessException>(() => client.Connect(2000));
        }

        // Aynı adla ikinci kanal açılamaz (squatting'e karşı FirstPipeInstance).
        Assert.ThrowsAny<Exception>(() => AgentPipe.CreateServer(name));
        Assert.Throws<ArgumentException>(() => AgentPipe.CreateServer("bad\\name"));
    }

    [WindowsFact]
    public async Task Ui_pipe_acl_grants_only_system_and_the_session_user()
    {
        using var me = WindowsIdentity.GetCurrent();
        var self = me.User!;
        if (self.Equals(AgentPipe.LocalSystem))
            return; // SYSTEM olarak çalışan bir koşucuda anlamlı değil

        // Kullanıcı SID'i: yalnızca okuma/yazma (+ eşitleme); ACL değiştirme, sahiplenme, yeni örnek oluşturma yok.
        string name = AgentPipe.NewName("FoxiDeskTest", "ui");
        await using (var server = AgentPipe.CreateServer(name, self))
        {
            var acl = server.GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected, "Kalıtım kapalı olmalı.");
            var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
            Assert.Equal(2, rules.Count);
            Assert.Contains(rules, r => r.IdentityReference.Equals(AgentPipe.LocalSystem));
            var user = Assert.Single(rules, r => r.IdentityReference.Equals(self));
            Assert.Equal(AccessControlType.Allow, user.AccessControlType);
            foreach (var forbidden in new[] { PipeAccessRights.ChangePermissions, PipeAccessRights.TakeOwnership,
                         PipeAccessRights.CreateNewInstance, PipeAccessRights.Delete })
                Assert.False(user.PipeAccessRights.HasFlag(forbidden), forbidden.ToString());

            // İzin verilen kullanıcı bağlanır; sunucu istemcinin süreç ve oturum kimliğini okur.
            var accept = server.WaitForConnectionAsync();
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000);
            await accept.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(Environment.ProcessId, AgentPipe.ClientProcessId(server));
            Assert.Equal(System.Diagnostics.Process.GetCurrentProcess().SessionId, AgentPipe.ClientSessionId(server));
            client.WriteByte(7);
            Assert.Equal(7, server.ReadByte());
            // İstemci sunucu tarafını doğrulayabilir: sahip SYSTEM veya Administrators (yükseltilmiş koşucu).
            if (SecureDirectory.IsElevated())
                AgentPipe.VerifyServerIsSystem(client);
        }

        // Başka bir SID'e açılmış kanal: bu kullanıcı (yönetici olsa bile) bağlanamaz.
        string other = AgentPipe.NewName("FoxiDeskTest", "ui");
        var stranger = new SecurityIdentifier("S-1-5-21-1111111111-2222222222-3333333333-1001");
        await using (var server = AgentPipe.CreateServer(other, stranger))
        {
            using var client = new NamedPipeClientStream(".", other, PipeDirection.InOut);
            Assert.Throws<UnauthorizedAccessException>(() => client.Connect(2000));
        }

        // Geniş gruplar reddedilir: kanal tek bir kullanıcıya açılır.
        foreach (var group in new[] { WellKnownSidType.WorldSid, WellKnownSidType.BuiltinUsersSid,
                     WellKnownSidType.AuthenticatedUserSid, WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            Assert.Throws<ArgumentException>(() => AgentPipe.CreateServer(AgentPipe.NewName("FoxiDeskTest", "ui"), new SecurityIdentifier(group, null)));
    }

    /// <summary>
    /// S4-4: SYSTEM yakalama ajanı (FoxiDesk.Service.exe --session-capture) ve bağımlı derlemelerimiz WPF'e başvurmaz;
    /// böylece SYSTEM sürecine WPF yüklenemez. Derlemeler yüklenmeden (meta veri okuyucuyla) denetlenir.
    /// </summary>
    [WindowsFact]
    public void Capture_agent_assemblies_do_not_reference_wpf()
    {
        string dir = DesktopBuildDir();
        var wpf = new[] { "PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml", "PresentationUI",
            "ReachFramework", "UIAutomationClient", "UIAutomationProvider", "WindowsFormsIntegration" };
        foreach (var asm in new[] { "FoxiDesk.Service.dll", "FoxiDesk.Core.dll", "FoxiDesk.Windows.dll" })
        {
            using var fs = File.OpenRead(Path.Combine(dir, asm));
            using var pe = new System.Reflection.PortableExecutable.PEReader(fs);
            var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            var refs = md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)).ToList();
            Assert.NotEmpty(refs);
            foreach (var r in refs)
                Assert.DoesNotContain(r, wpf);
        }
        // Arayüz ajanı (FoxiDesk.exe) WPF kullanır: denetim gerçekten bir şey ölçüyor.
        using (var fs = File.OpenRead(Path.Combine(dir, "FoxiDesk.dll")))
        using (var pe = new System.Reflection.PortableExecutable.PEReader(fs))
        {
            var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            Assert.Contains(md.AssemblyReferences, h => md.GetString(md.GetAssemblyReference(h).Name) == "PresentationFramework");
        }
    }

    [WindowsFact]
    public void Pipe_names_are_unpredictable()
    {
        var a = AgentPipe.NewName("X");
        var b = AgentPipe.NewName("X");
        Assert.NotEqual(a, b);
        Assert.True(a.Length > 30);
    }

    [WindowsFact]
    public void Secure_directory_grants_only_system_and_admins()
    {
        if (!RequireElevatedOrSkip()) return;
        string dir = Path.Combine(Path.GetTempPath(), "foxisec-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)));
        try
        {
            SecureDirectory.Ensure(dir, usersCanRead: false);
            var acl = new DirectoryInfo(dir).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);
            var ids = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Select(r => (SecurityIdentifier)r.IdentityReference).Distinct().ToList();
            Assert.Equal(2, ids.Count);
            Assert.Contains(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), ids);
            Assert.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), ids);
            SecureDirectory.Ensure(dir, usersCanRead: true); // var olan dizin: yeniden uygulanır
            Assert.Contains(new DirectoryInfo(dir).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>(), r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [WindowsFact]
    public void Installer_copies_only_files_listed_in_deps_json()
    {
        string dir = Directory.CreateTempSubdirectory("foxideps").FullName;
        try
        {
            const string deps = """
                {"targets":{".NETCoreApp,Version=v10.0":{
                  "FoxiDesk/0.2.0":{"runtime":{"FoxiDesk.dll":{}}},
                  "Pkg/1.0.0":{"runtime":{"lib/net10.0/Pkg.dll":{}},"runtimeTargets":{"runtimes/win/lib/net10.0/Native.dll":{"rid":"win"}},
                    "resources":{"lib/net10.0/tr/Pkg.resources.dll":{"locale":"tr"},"lib/net10.0/x/../../evil.dll":{"locale":".."}}}}}}
                """;
            File.WriteAllText(Path.Combine(dir, "FoxiDesk.deps.json"), deps);
            File.WriteAllText(Path.Combine(dir, "FoxiDesk.Service.deps.json"), deps.Replace("FoxiDesk/0.2.0", "FoxiDesk.Service/0.2.0", StringComparison.Ordinal));
            foreach (var f in new[] { "FoxiDesk.exe", "FoxiDesk.dll", "FoxiDesk.Service.exe", "Pkg.dll", "evil.dll", "version.dll" })
                File.WriteAllText(Path.Combine(dir, f), "x");
            Directory.CreateDirectory(Path.Combine(dir, "runtimes", "win", "lib", "net10.0"));
            File.WriteAllText(Path.Combine(dir, "runtimes", "win", "lib", "net10.0", "Native.dll"), "x");
            Directory.CreateDirectory(Path.Combine(dir, "tr"));
            File.WriteAllText(Path.Combine(dir, "tr", "Pkg.resources.dll"), "x");
            Directory.CreateDirectory(Path.Combine(dir, "de"));
            File.WriteAllText(Path.Combine(dir, "de", "Unlisted.resources.dll"), "x");
            var files = ServiceInstaller.AppFiles(dir);
            Assert.Contains(Path.Combine("tr", "Pkg.resources.dll"), files); // S4-4: uydu kaynakları kurulur
            Assert.DoesNotContain(Path.Combine("de", "Unlisted.resources.dll"), files);
            Assert.DoesNotContain(files, f => f.Contains("..", StringComparison.Ordinal));
            Assert.Contains("Pkg.dll", files);
            Assert.Contains("FoxiDesk.Service.exe", files);
            Assert.Contains(Path.Combine("runtimes", "win", "lib", "net10.0", "Native.dll"), files);
            Assert.DoesNotContain("evil.dll", files);
            Assert.DoesNotContain("version.dll", files); // DLL arama sırası kaçırma (hijack) adayı kopyalanmaz
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [WindowsFact]
    public void Sas_policy_is_read_without_throwing()
    {
        var sas = new SasSender();
        _ = sas.IsAvailable; // CI'da ilke genelde kapalı: false; ama okuma asla fırlatmamalı
    }

    [WindowsFact]
    public void Input_desktop_name_is_readable_or_null()
    {
        var name = InputDesktop.CurrentName();
        Assert.True(name is null || name.Length > 0);
    }

    /// <summary>
    /// Gerçek servis: kur → çalışıyor → durum dosyasında ID → durdur/kaldır (+ makine anahtarı ve verileri sil).
    /// Yalnızca CI'da (FOXIDESK_SERVICE_SMOKE=1, yönetici). Kaynak: FoxiDesk.Desktop'ın çerçeveye bağlı derleme çıktısı.
    /// </summary>
    [WindowsFact]
    public async Task Service_install_start_status_stop_uninstall_smoke()
    {
        if (Environment.GetEnvironmentVariable("FOXIDESK_SERVICE_SMOKE") != "1" || !RequireElevatedOrSkip())
            return;
        string source = DesktopBuildDir();
        string installDir = Path.Combine(Path.GetTempPath(), "FoxiDeskSvcSmoke");
        var log = new List<string>();
        try
        {
            ServiceInstaller.Install(source, installDir, log.Add);
            Assert.Equal(ServiceState.Running, ServiceInstaller.Query());
            Assert.True(File.Exists(Path.Combine(installDir, ServicePaths.ServiceExe)));

            // Durum dosyası: servis LAN modunda (varsayılan) makine kimliğinden türetilen 9 haneli ID'yi yayımlar.
            ServiceStatus? status = null;
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(ServicePaths.StatusFile))
                {
                    try { status = ServiceConfigJson.DeserializeStatus(File.ReadAllBytes(ServicePaths.StatusFile)); }
                    catch (IOException) { }
                    if (status?.Id is not null) break;
                }
                await Task.Delay(500);
            }
            // S4-4: konsolda etkin bir oturum varsa yardımcı süreçler başlar: yakalama (SYSTEM, WPF yok) ve
            // (oturum açmış kullanıcı varsa) arayüz (kullanıcı). Koşucuda konsol oturumu olmayabilir: o zaman yalnızca raporlanır.
            string svcLog = "";
            var agentsDeadline = DateTime.UtcNow.AddSeconds(45);
            bool hasConsole = FoxiDesk.Windows.Service.SessionAgentLauncher.ActiveConsoleSession() is not null;
            while (hasConsole && DateTime.UtcNow < agentsDeadline)
            {
                svcLog = ReadShared(ServicePaths.LogFile);
                if (svcLog.Contains("capture agent connected", StringComparison.Ordinal)
                    && (svcLog.Contains("ui agent connected", StringComparison.Ordinal) || svcLog.Contains("ui agent launch failed", StringComparison.Ordinal)
                        || !SessionAgentLauncher.IsUserLoggedOn(SessionAgentLauncher.ActiveConsoleSession() ?? 0)))
                    break;
                await Task.Delay(500);
            }
            svcLog = ReadShared(ServicePaths.LogFile);
            string agents = AgentProcessReport(installDir);
            string captureLog = ReadShared(ServicePaths.CaptureLogFile);
            // CI günlüğüne basılmak üzere (ci.yml "Servis duman testi günlüğü"); yalnızca meta veri içerir.
            if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is { Length: > 0 } rt)
                File.WriteAllText(Path.Combine(rt, "foxidesk-service-smoke.log"),
                    $"id={status?.Id} state={status?.State} sas={status?.SasAvailable} console={hasConsole}\n{agents}\n--- service.log\n{svcLog}\n--- capture.log\n{captureLog}");
            Assert.True(status?.Id is { Length: 9 }, "Servis durum dosyası/ID yok. Servis logu:\n" + svcLog);
            Assert.False(status!.UnattendedEnabled); // varsayılan KAPALI
            Assert.True(status.IsFresh(DateTimeOffset.UtcNow));
            Assert.DoesNotContain("service failed", svcLog, StringComparison.Ordinal);
            if (hasConsole)
            {
                // S4-4: konsol oturumu varsa SYSTEM yakalama ajanı ve (kullanıcı oturum açmışsa) kullanıcı arayüz ajanı bağlanır.
                Assert.Contains("capture agent connected", svcLog, StringComparison.Ordinal);
                Assert.Contains("capture agent:", agents, StringComparison.Ordinal);
                if (SessionAgentLauncher.ActiveConsoleSession() is { } console && SessionAgentLauncher.IsUserLoggedOn(console))
                {
                    Assert.Contains("ui agent connected", svcLog, StringComparison.Ordinal);
                    Assert.Contains("ui agent:", agents, StringComparison.Ordinal);
                }
            }

            // Ayar dosyası dizini kullanıcılara kapalı.
            var rules = new DirectoryInfo(ServicePaths.DataDir).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>();
            Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)));

            ServiceInstaller.Stop(TimeSpan.FromSeconds(30));
            Assert.Equal(ServiceState.Stopped, ServiceInstaller.Query());
        }
        finally
        {
            try { ServiceInstaller.Uninstall(installDir, removeFiles: true, log.Add); }
            catch (Exception ex) { log.Add("uninstall: " + ex.Message); }
            CngDeviceIdentity.DeleteMachineKey();
            try { Directory.Delete(ServicePaths.DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(ServicePaths.StatusDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Assert.Equal(ServiceState.NotInstalled, ServiceInstaller.Query());
    }

    private static string DesktopBuildDir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FoxiDesk.sln"))) root = root.Parent;
        Assert.NotNull(root);
        return Directory.EnumerateDirectories(Path.Combine(root!.FullName, "app", "FoxiDesk.Desktop", "bin"), "net10.0-windows", SearchOption.AllDirectories)
            .First(d => File.Exists(Path.Combine(d, ServicePaths.ServiceExe)) && File.Exists(Path.Combine(d, "FoxiDesk.deps.json")));
    }

    private static string ReadShared(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            return r.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "(okunamadı: " + ex.GetType().Name + ")";
        }
    }

    /// <summary>
    /// S4-4: kurulu servisin başlattığı yardımcı süreçler: yakalama ajanı SYSTEM ve WPF modülü yüklü değil; arayüz ajanı
    /// SYSTEM DEĞİL (kullanıcı). Bulunamayan süreç yalnızca raporlanır (koşucuda konsol oturumu olmayabilir).
    /// </summary>
    private static string AgentProcessReport(string installDir)
    {
        var sb = new System.Text.StringBuilder();
        try { System.Diagnostics.Process.EnterDebugMode(); }
        catch (Exception ex) { sb.AppendLine("debug mode: " + ex.GetType().Name); }
        string system = AgentPipe.LocalSystem.Value;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ServicePaths.ServiceExe)))
        {
            using (p)
            {
                if (p.SessionId == 0)
                {
                    sb.AppendLine($"service: pid {p.Id}, session 0, owner {Owner(p) ?? "?"}");
                    continue;
                }
                string? owner = Owner(p);
                var mods = Modules(p);
                var wpf = mods?.Where(m => m.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase)
                                           || m.StartsWith("wpfgfx", StringComparison.OrdinalIgnoreCase)
                                           || m.Equals("WindowsBase.dll", StringComparison.OrdinalIgnoreCase)
                                           || m.Equals("System.Xaml.dll", StringComparison.OrdinalIgnoreCase)).ToList();
                sb.AppendLine($"capture agent: pid {p.Id}, session {p.SessionId}, owner {owner ?? "?"}, modules {mods?.Count.ToString() ?? "?"}, wpf [{string.Join(",", wpf ?? [])}]");
                if (owner is not null)
                    Assert.Equal(system, owner);
                if (wpf is not null)
                    Assert.Empty(wpf);
            }
        }
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ServicePaths.AppExe)))
        {
            using (p)
            {
                string? path = null;
                try { path = p.MainModule?.FileName; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                if (path is null || !path.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                    continue;
                string? owner = Owner(p);
                sb.AppendLine($"ui agent: pid {p.Id}, session {p.SessionId}, owner {owner ?? "?"}");
                if (owner is not null)
                    Assert.NotEqual(system, owner); // arayüz SYSTEM olarak çalışmaz
            }
        }
        return sb.ToString();
    }

    private static string? Owner(System.Diagnostics.Process p)
    {
        try
        {
            if (!ServiceNative.OpenProcessToken(p.Handle, ServiceNative.TOKEN_QUERY, out nint token))
                return null;
            try
            {
                using var id = new WindowsIdentity(token);
                return id.User?.Value;
            }
            finally
            {
                ServiceNative.CloseHandle(token);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<string>? Modules(System.Diagnostics.Process p)
    {
        try { return [.. p.Modules.Cast<System.Diagnostics.ProcessModule>().Select(m => m.ModuleName)]; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}
