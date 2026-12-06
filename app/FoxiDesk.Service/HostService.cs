using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Service;
using FoxiDesk.Windows.Audit;
using FoxiDesk.Windows.Identity;
using FoxiDesk.Windows.Policy;
using FoxiDesk.Windows.Imaging;
using FoxiDesk.Windows.Service;
using FoxiDesk.Windows.Tools;
using Microsoft.Extensions.Hosting;

namespace FoxiDesk.Service;

/// <summary>
/// S4-2: servisin ana döngüsü. Ayarları (<see cref="ServicePaths.ConfigFile"/>) okur, makine kimliğiyle
/// <see cref="HostAgent"/>'ı (LAN veya relay) çalıştırır, oturum ajanını yönetir ve herkesin okuyabildiği durum dosyasını
/// yazar. Ayarlarda mod/relay/ad değişirse host ajanı yeniden başlatılır. Katılımsız erişim ayarları her denemede
/// dosyadan okunur (yönetici değiştirince servis yeniden başlatılmadan geçerli olur).
/// </summary>
internal sealed class HostService(SessionChanges changes) : BackgroundService
{
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ServiceLog.Write("service failed: " + ex.GetType().Name + " " + ex.Message);
            throw; // SCM hata eylemleri (yeniden başlatma) devreye girer
        }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        if (!SecureDirectory.IsLocalSystem())
            ServiceLog.Write("warning: not running as LocalSystem; session agent cannot be started");
        SecureDirectory.Ensure(ServicePaths.DataDir, usersCanRead: false);
        SecureDirectory.Ensure(ServicePaths.StatusDir, usersCanRead: true);
        ServiceLog.Write("service starting");

        var store = new ServiceConfigStore(ServicePaths.ConfigFile);
        using var identity = new CngDeviceIdentity(ServicePaths.DeviceCertFile, machineKey: true);
        var unattended = new UnattendedAccess(store);
        var sas = new SasSender();
        // S6-3/S6-4: Grup İlkesi (HKLM\Software\Policies\<Ürün>) her denemede/turda okunur: değişiklik yeniden başlatmasız geçerli.
        var policy = new ManagedPolicyRegistrySource();
        // S6-4: denetim kaydı hem dosyaya hem Windows Olay Günlüğü'ne (kaynak MSI'da kayıtlı; yoksa SYSTEM oluşturur).
        if (!EventLogAuditLog.EnsureSource())
            ServiceLog.Write("event log source unavailable");
        var eventLog = new EventLogAuditLog(policy.WriteEventLog); // hata avı 2: yalnızca bir DWORD (grup adı çevirisi yok)
        var audit = new CompositeAuditLog(new JsonLinesAuditLog(ServicePaths.AuditFile), eventLog);
        eventLog.Write(AuditEventIds.ServiceStarted, AuditLevel.Information, $"{FoxiDesk.Core.Brand.ProductName} servisi başladı.\nevent=service_start\n");
        // S6-3: domain grubuyla katılımsız erişim (varsayılan kapalı; ilke veya yönetici ayarı açar).
        var domainAuth = new DomainUnattendedAccess(new NegotiateDomainAuthenticator(),
            () => DomainAuthPolicy.Effective(store.Read(), policy.Read()), unattended.IsKnownDevice);
        AgentManager? agents = null;
        // S4-4: H.264 servis sürecinde kodlanır (yakalama ajanından gelen BGRA farkları birleştirilir); kodlayıcı yoksa JPEG.
        using var hub = new AgentHub(() => agents?.UserLoggedOn == true, "", new GdiJpegEncoder(), VideoFactory());
        hub.AgentChanged += (role, up) => ServiceLog.Write($"{role.WireName()} agent {(up ? "connected" : "disconnected")}");
        hub.BannerUnavailable += () => ServiceLog.Write("session ended: banner (ui agent) unavailable");
        agents = new AgentManager(hub, changes);
        var agentsTask = agents.RunAsync(stop);
        using var status = new StatusWriter(store, sas, hub, policy);
        unattended.Changed += status.Poke;

        try
        {
            while (!stop.IsCancellationRequested)
            {
                ServiceConfig config;
                try
                {
                    config = store.Read();
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    ServiceLog.Write("config unreadable: " + ex.GetType().Name);
                    status.Write(null, ServiceConfig.ModeLan, "error");
                    await Task.Delay(TimeSpan.FromSeconds(10), stop).ConfigureAwait(false);
                    continue;
                }
                var key = (config.Mode, config.RelayHost, config.RelayPort, config.RelayPin, config.DisplayName);
                if (!config.IsLanMode && !config.IsRelayConfigured)
                {
                    status.Write(null, config.Mode, "needs_setup");
                    await WaitConfigChangeAsync(store, key, status, null, stop).ConfigureAwait(false);
                    continue;
                }

                var platform = hub.ReplacePlatform(config.DisplayName);
                // S5-4: servis modu tek oturum (yakalama ajanı tek yakalayıcı açar, bant IPC'si tek oturum bildirir).
                await using var agent = config.IsLanMode
                    ? new HostAgent(new LanHostOptions(), identity, platform, audit) { Unattended = unattended, DomainAuth = domainAuth, Sas = sas, MaxSessions = 1 }
                    : new HostAgent(config.ToEndpoint(), identity, platform, audit) { Unattended = unattended, DomainAuth = domainAuth, Sas = sas, MaxSessions = 1 };
                // S5-3: oturum araçları; onay/kilit arayüz ajanında, katılımsız yeniden başlatma yalnızca servis ayarıyla.
                agent.Tools = new WindowsSessionTools(() => AgentToolsUi.For(hub), () => UnattendedRestartAllowed(store), serviceMode: true);
                agent.Policy = HostPolicyReader.Current; // S6-2: Grup İlkesi her bağlantıda yeniden okunur
                hub.Bind(agent);
                agent.StatusChanged += _ => status.Poke();
                LanDiscovery? discovery = null;
                if (config.IsLanMode)
                {
                    discovery = new LanDiscovery(LanId.For(identity));
                    discovery.Error += code => ServiceLog.Write("lan discovery: " + code);
                    discovery.Start();
                }
                using var runCts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                var run = agent.RunAsync(runCts.Token);
                ServiceLog.Write("host agent started: " + config.Mode);
                try
                {
                    await WaitConfigChangeAsync(store, key, status, () =>
                    {
                        // S6-2: ilke gelen bağlantıları kapattıysa ID duyurulmaz (bağlanmaya çalışan reddedilirdi zaten).
                        bool announce = (agent.Status is HostAgentStatus.Online or HostAgentStatus.InSession) && HostPolicyReader.Current().IncomingAllowed;
                        discovery?.SetAnnounceName(AnnouncedName(policy)); // S6-4: yalnızca ilke açtıysa
                        discovery?.SetAnnounce(announce ? agent.LanPort : null);
                        return agent;
                    }, stop).ConfigureAwait(false);
                }
                finally
                {
                    await runCts.CancelAsync().ConfigureAwait(false);
                    try { await run.ConfigureAwait(false); }
                    catch (Exception ex) when (ex is OperationCanceledException) { }
                    if (discovery is not null)
                        await discovery.DisposeAsync().ConfigureAwait(false);
                }
                ServiceLog.Write("host agent restarting (config changed)");
            }
        }
        finally
        {
            try { await agentsTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            agents.Dispose();
            eventLog.Write(AuditEventIds.ServiceStopped, AuditLevel.Information, $"{FoxiDesk.Core.Brand.ProductName} servisi durdu.\nevent=service_stop\n");
            ServiceLog.Write("service stopped");
        }
    }

    /// <summary>
    /// S6-4: yerel ağ duyurusundaki bilgisayar adı — yalnızca Grup İlkesi <c>AllowLanNameBroadcast=1</c> ise
    /// (varsayılan: ad yok, W-6). Ad geçersizse (ör. alt çizgi) yayınlanmaz.
    /// </summary>
    internal static string? AnnouncedName(ManagedPolicyRegistrySource policy)
    {
        if (!policy.AnnounceComputerName())
            return null;
        string name = Environment.MachineName;
        return HostNames.IsValidComputerName(name) ? name : null;
    }

    /// <summary>S5-3: katılımsız oturumda uzaktan yeniden başlatma (varsayılan kapalı; yönetici penceresinden açılır).</summary>
    private static bool UnattendedRestartAllowed(ServiceConfigStore store)
    {
        try { return store.Read().Unattended.AllowRestart; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static FoxiDesk.Core.Platform.IVideoEncoderFactory? VideoFactory()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(8))
            return null;
        return FoxiDesk.Windows.Encode.MfVideoEncoderFactory.Shared;
    }

    /// <summary>Ayarların bağlantı kısmı değişene kadar bekler; arada durum dosyasını yeniler.</summary>
    private static async Task WaitConfigChangeAsync(ServiceConfigStore store,
        (string, string?, int, string?, string) key, StatusWriter status, Func<HostAgent>? tick, CancellationToken stop)
    {
        while (true)
        {
            var agent = tick?.Invoke();
            status.Write(agent);
            await status.WaitAsync(StatusInterval, stop).ConfigureAwait(false);
            try
            {
                var c = store.Read();
                if ((c.Mode, c.RelayHost, c.RelayPort, c.RelayPin, c.DisplayName) != key)
                    return;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return; // bozuk ayar: dış döngü hata durumunu yazar
            }
        }
    }

    /// <summary>Durum dosyası (herkes okur; sır yok).</summary>
    private sealed class StatusWriter(ServiceConfigStore store, SasSender sas, AgentHub hub, ManagedPolicyRegistrySource policy) : IDisposable
    {
        private readonly SemaphoreSlim _poke = new(0, int.MaxValue);
        private HostAgent? _last;

        public void Poke() => _poke.Release();

        public void Dispose() => _poke.Dispose();

        public async Task WaitAsync(TimeSpan timeout, CancellationToken ct) =>
            await _poke.WaitAsync(timeout, ct).ConfigureAwait(false);

        public void Write(HostAgent? agent) => Write(agent, null, null);

        public void Write(HostAgent? agent, string? mode, string? state)
        {
            _last = agent ?? _last;
            var a = agent;
            var s = new ServiceStatus { Updated = DateTimeOffset.UtcNow };
            try
            {
                var c = store.Read();
                s.Mode = mode ?? c.Mode;
                s.UnattendedEnabled = c.Unattended.Enabled;
                s.PasswordSet = c.Unattended.Password is not null;
                s.LockedUntil = c.Unattended.Lockout.LockedUntil;
                s.AllowedDevices = [.. c.Unattended.AllowedDevices.Select(d => new AllowedDeviceStatus { Spki = d.Spki, Name = d.Name, Added = d.Added })];
                var dp = DomainAuthPolicy.Effective(c, policy.Read()); // S6-3
                s.DomainAuthEnabled = dp.Enabled;
                s.DomainAuthByPolicy = dp.ByPolicy;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                s.Mode = mode ?? ServiceConfig.ModeLan;
                state ??= "error";
            }
            s.Id = a?.Id;
            s.State = state ?? (a?.Status switch
            {
                HostAgentStatus.Online => hub.InSession ? "in_session" : "online",
                HostAgentStatus.InSession => "in_session",
                HostAgentStatus.Reconnecting => "reconnecting",
                _ => "starting",
            });
            try { s.SasAvailable = sas.IsAvailable; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            try
            {
                ServiceConfigStore.WriteAtomic(ServicePaths.StatusFile, ServiceConfigJson.SerializeStatus(s));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ServiceLog.Write("status write failed: " + ex.GetType().Name);
            }
        }
    }
}
