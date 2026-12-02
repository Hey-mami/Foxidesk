using System.ServiceProcess;
using System.IO.Pipes;
using FoxiDesk.Core;
using FoxiDesk.Core.Service;
using FoxiDesk.Windows.Service;

namespace FoxiDesk.Service;

/// <summary>
/// S4-2/S4-4: yardımcı süreçlerin yaşam döngüsü. Etkin konsol oturumunda iki süreç çalışır (en az yetki):
/// <list type="bullet">
/// <item><b>Yakalama</b> — <c>FoxiDesk.Service.exe --session-capture</c>, SYSTEM, arayüzsüz (WPF yok): ekran yakalama +
///   girdi; oturum açma ekranında da çalışır. Kanal ACL'i yalnızca SYSTEM.</item>
/// <item><b>Arayüz</b> — <c>FoxiDesk.exe --session-ui</c>, oturum açmış KULLANICI olarak (<c>WTSQueryUserToken</c> +
///   <c>CreateProcessAsUser</c>): onay paneli, bant, bildirim alanı, pano. Kanal ACL'i SYSTEM + yalnızca o kullanıcının
///   SID'i. Kullanıcı yoksa (oturum açma ekranı) başlatılmaz; kullanıcı oturum açınca başlar.</item>
/// </list>
/// Her biri için: rastgele adlı kanal (FirstPipeInstance) → süreç başlatılır → bağlanan istemcinin süreç kimliği ve
/// oturumu (<c>GetNamedPipeClientProcessId/SessionId</c>) doğrulanır → HELLO'daki rol/pid/oturum doğrulanır →
/// <see cref="AgentHub"/>. Süreç çıkarsa, kanal koparsa veya etkin konsol oturumu değişirse yeniden başlatılır.
/// </summary>
internal sealed class AgentManager(AgentHub hub, SessionChanges changes) : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);
    private readonly Lock _lock = new();
    private readonly List<SemaphoreSlim> _signals = [];
    private volatile int _sessionId = -1;

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var s in _signals)
                s.Dispose();
            _signals.Clear();
        }
    }

    /// <summary>Yakalama ajanının çalıştığı oturumda kullanıcı oturum açmış mı (onay penceresi gösterilebilir mi).</summary>
    public bool UserLoggedOn
    {
        get
        {
            int sid = _sessionId;
            return sid >= 0 && SessionAgentLauncher.IsUserLoggedOn((uint)sid);
        }
    }

    public async Task RunAsync(CancellationToken stop)
    {
        changes.Changed += OnSessionChanged;
        try
        {
            await Task.WhenAll(
                SuperviseAsync(AgentRole.Capture, stop),
                SuperviseAsync(AgentRole.Ui, stop)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        finally
        {
            changes.Changed -= OnSessionChanged;
        }
    }

    private void OnSessionChanged(SessionChangeReason reason, int sessionId)
    {
        ServiceLog.Write($"session change: {reason} (session {sessionId})");
        lock (_lock)
        {
            foreach (var s in _signals)
            {
                try { s.Release(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private async Task SuperviseAsync(AgentRole role, CancellationToken stop)
    {
        var signal = new SemaphoreSlim(0, int.MaxValue);
        lock (_lock)
            _signals.Add(signal);
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            uint? sid = SessionAgentLauncher.ActiveConsoleSession();
            if (sid is null)
            {
                await WaitSignalAsync(signal, TimeSpan.FromSeconds(2), stop).ConfigureAwait(false);
                continue;
            }
            var result = await RunOneAsync(role, sid.Value, signal, stop).ConfigureAwait(false);
            if (result == RunResult.NoUser)
            {
                // Oturum açma ekranı: arayüz süreci yok. Oturum açma bildirimi veya 2 sn yoklama ile tekrar denenir.
                failures = 0;
                await WaitSignalAsync(signal, TimeSpan.FromSeconds(2), stop).ConfigureAwait(false);
                continue;
            }
            failures = result == RunResult.Healthy ? 0 : failures + 1;
            if (!stop.IsCancellationRequested)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(30, failures == 0 ? 1 : 1 << Math.Min(failures, 5)));
                await WaitSignalAsync(signal, delay, stop).ConfigureAwait(false);
            }
        }
    }

    private enum RunResult { Healthy, Failed, NoUser }

    private async Task<RunResult> RunOneAsync(AgentRole role, uint sid, SemaphoreSlim signal, CancellationToken stop)
    {
        string name = role.WireName();
        string exe = Path.Combine(AppContext.BaseDirectory, role == AgentRole.Capture ? ServicePaths.ServiceExe : ServicePaths.AppExe);
        if (!File.Exists(exe))
        {
            ServiceLog.Write($"{name} agent exe missing: {Path.GetFileName(exe)}");
            return RunResult.Failed;
        }
        string product = new([.. Brand.ProductName.Where(char.IsAsciiLetterOrDigit)]);
        string pipeName = AgentPipe.NewName(product, role == AgentRole.Capture ? "capture" : "ui");
        NamedPipeServerStream? pipe = null;
        AgentProcess? proc = null;
        UserToken? user = null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            if (role == AgentRole.Ui)
            {
                user = SessionAgentLauncher.OpenUserToken(sid);
                if (user is null)
                    return RunResult.NoUser;
                pipe = AgentPipe.CreateServer(pipeName, user.Sid);
                proc = SessionAgentLauncher.LaunchAsUser(user, exe, "--session-ui " + pipeName, AppContext.BaseDirectory);
            }
            else
            {
                pipe = AgentPipe.CreateServer(pipeName);
                proc = SessionAgentLauncher.Launch(sid, exe, "--session-capture " + pipeName, AppContext.BaseDirectory);
                _sessionId = (int)sid;
            }
            ServiceLog.Write($"{name} agent started: pid {proc.Id}, session {sid}");

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                connectCts.CancelAfter(ConnectTimeout);
                var exited = proc.WaitForExitAsync(connectCts.Token);
                var connect = pipe.WaitForConnectionAsync(connectCts.Token);
                if (await Task.WhenAny(connect, exited).ConfigureAwait(false) != connect || !connect.IsCompletedSuccessfully)
                {
                    ServiceLog.Write($"{name} agent did not connect");
                    return RunResult.Failed;
                }
            }
            int clientPid = AgentPipe.ClientProcessId(pipe);
            int clientSession = AgentPipe.ClientSessionId(pipe);
            if (clientPid != proc.Id || clientSession != (int)sid)
            {
                // Başka bir süreç (ör. aynı kullanıcının başka bir programı) önce bağlandı: kabul etme.
                ServiceLog.Write($"{name} agent pipe client mismatch");
                return RunResult.Failed;
            }
            var expectedPid = proc.Id;
            var link = hub.RunLinkAsync(pipe, role, (pid, session) => pid == expectedPid && session == (int)sid, cts.Token);
            pipe = null; // artık bağlantının
            var exit = proc.WaitForExitAsync(cts.Token);
            var sessionMoved = WatchConsoleSessionAsync(sid, signal, cts.Token);
            var done = await Task.WhenAny(link, exit, sessionMoved).ConfigureAwait(false);
            ServiceLog.Write($"{name} agent: " + (done == link ? "link ended" : done == exit ? "exited" : "console session changed"));
            await cts.CancelAsync().ConfigureAwait(false);
            try { await link.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
            return RunResult.Healthy;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ServiceLog.Write($"{name} agent launch failed: " + ex.GetType().Name + " " + ex.Message);
            return RunResult.Failed;
        }
        finally
        {
            if (role == AgentRole.Capture)
                _sessionId = -1;
            if (proc is not null)
            {
                try { proc.Kill(); }
                catch (Exception ex) { ServiceLog.Write($"{name} agent kill failed: " + ex.GetType().Name); }
                proc.Dispose();
            }
            if (pipe is not null)
                await pipe.DisposeAsync().ConfigureAwait(false);
            user?.Dispose();
        }
    }

    /// <summary>Etkin konsol oturumu <paramref name="sid"/>'den farklı olunca tamamlanır (oturum değişikliği sinyali veya 2 sn yoklama).</summary>
    private static async Task WatchConsoleSessionAsync(uint sid, SemaphoreSlim signal, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await WaitSignalAsync(signal, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            if (SessionAgentLauncher.ActiveConsoleSession() is { } now && now != sid)
                return;
        }
        ct.ThrowIfCancellationRequested();
    }

    private static async Task WaitSignalAsync(SemaphoreSlim signal, TimeSpan timeout, CancellationToken ct)
    {
        try { await signal.WaitAsync(timeout, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    }
}
