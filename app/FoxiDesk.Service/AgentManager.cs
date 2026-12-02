using System.IO.Pipes;
using System.ServiceProcess;
using FoxiDesk.Core;
using FoxiDesk.Core.Service;
using FoxiDesk.Windows.Service;

namespace FoxiDesk.Service;

/// <summary>
/// S4-2: oturum ajanının yaşam döngüsü. Etkin konsol oturumunda tek bir ajan çalışır:
/// rastgele adlı, yalnızca SYSTEM'e açık bir kanal oluşturulur → ajan <c>CreateProcessAsUser</c> ile o oturumda
/// SYSTEM olarak başlatılır → bağlanan istemcinin süreç kimliği ve oturumu doğrulanır → <see cref="AgentHub"/>.
/// Ajan çıkarsa, kanal koparsa veya etkin konsol oturumu değişirse (kullanıcı değiştirme, oturum kapatma) ajan
/// yeniden başlatılır. Oturum açma/kilit aynı oturumda olur: ajan giriş masaüstünü kendisi izler.
/// </summary>
internal sealed class AgentManager(AgentHub hub, SessionChanges changes) : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
    private volatile int _sessionId = -1;

    public void Dispose() => _signal.Dispose();

    /// <summary>Ajanın çalıştığı oturumda kullanıcı oturum açmış mı (onay penceresi gösterilebilir mi).</summary>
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
        int failures = 0;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                uint? sid = SessionAgentLauncher.ActiveConsoleSession();
                if (sid is null)
                {
                    await WaitSignalAsync(TimeSpan.FromSeconds(2), stop).ConfigureAwait(false);
                    continue;
                }
                bool ok = await RunOneAsync(sid.Value, stop).ConfigureAwait(false);
                failures = ok ? 0 : failures + 1;
                if (!stop.IsCancellationRequested)
                {
                    var delay = TimeSpan.FromSeconds(Math.Min(30, failures == 0 ? 1 : 1 << Math.Min(failures, 5)));
                    await WaitSignalAsync(delay, stop).ConfigureAwait(false);
                }
            }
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
        _signal.Release();
    }

    /// <returns>true: ajan en az bir kez bağlandı (sağlıklı çalıştı).</returns>
    private async Task<bool> RunOneAsync(uint sid, CancellationToken stop)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, ServicePaths.AppExe);
        if (!File.Exists(exe))
        {
            ServiceLog.Write("agent exe missing: " + ServicePaths.AppExe);
            return false;
        }
        string pipeName = AgentPipe.NewName(new string([.. Brand.ProductName.Where(char.IsAsciiLetterOrDigit)]));
        NamedPipeServerStream? pipe = null;
        AgentProcess? proc = null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            pipe = AgentPipe.CreateServer(pipeName);
            proc = SessionAgentLauncher.Launch(sid, exe, "--session-agent " + pipeName, AppContext.BaseDirectory);
            _sessionId = (int)sid;
            ServiceLog.Write($"agent started: pid {proc.Id}, session {sid}");

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                connectCts.CancelAfter(ConnectTimeout);
                var exited = proc.WaitForExitAsync(connectCts.Token);
                var connect = pipe.WaitForConnectionAsync(connectCts.Token);
                if (await Task.WhenAny(connect, exited).ConfigureAwait(false) != connect || !connect.IsCompletedSuccessfully)
                {
                    ServiceLog.Write("agent did not connect");
                    return false;
                }
            }
            int clientPid = AgentPipe.ClientProcessId(pipe);
            if (clientPid != proc.Id)
            {
                // Başka bir SYSTEM süreci bağlandı: kabul etme.
                ServiceLog.Write("agent pipe client mismatch");
                return false;
            }
            var expectedPid = proc.Id;
            var link = hub.RunLinkAsync(pipe, (pid, session) => pid == expectedPid && session == (int)sid, cts.Token);
            pipe = null; // artık bağlantının
            var exit = proc.WaitForExitAsync(cts.Token);
            var sessionMoved = WatchConsoleSessionAsync(sid, cts.Token);
            var done = await Task.WhenAny(link, exit, sessionMoved).ConfigureAwait(false);
            ServiceLog.Write(done == link ? "agent link ended" : done == exit ? "agent exited" : "console session changed");
            await cts.CancelAsync().ConfigureAwait(false);
            try { await link.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ServiceLog.Write("agent launch failed: " + ex.GetType().Name + " " + ex.Message);
            return false;
        }
        finally
        {
            _sessionId = -1;
            if (proc is not null)
            {
                try { proc.Kill(); }
                catch (Exception ex) { ServiceLog.Write("agent kill failed: " + ex.GetType().Name); }
                proc.Dispose();
            }
            if (pipe is not null)
                await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Etkin konsol oturumu <paramref name="sid"/>'den farklı olunca tamamlanır (oturum değişikliği sinyali veya 2 sn yoklama).</summary>
    private async Task WatchConsoleSessionAsync(uint sid, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await WaitSignalAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            if (SessionAgentLauncher.ActiveConsoleSession() is { } now && now != sid)
                return;
        }
        ct.ThrowIfCancellationRequested();
    }

    private async Task WaitSignalAsync(TimeSpan timeout, CancellationToken ct)
    {
        try { await _signal.WaitAsync(timeout, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    }
}
