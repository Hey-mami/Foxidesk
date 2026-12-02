using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FoxiDesk.Windows.Service;

/// <summary>
/// S4-2/S4-4: yardımcı süreçleri etkin konsol oturumunda başlatır (YOL-HARITASI §5.1). Yalnızca LocalSystem servisi
/// çağırabilir (SeTcbPrivilege).
/// <list type="bullet">
/// <item><see cref="Launch"/> — yakalama ajanı, SYSTEM: kendi belirtecimiz → <c>DuplicateTokenEx</c> (birincil) →
///   <c>SetTokenInformation(TokenSessionId)</c> → <c>CreateProcessAsUser</c> (<c>winsta0\default</c>). Ortam bloğu
///   verilmez (kullanıcı ortamı SYSTEM sürecine taşınmaz).</item>
/// <item><see cref="LaunchAsUser"/> — arayüz ajanı, oturum açmış kullanıcı (S4-4): <c>WTSQueryUserToken</c> (UAC'li
///   yöneticide süzülmüş, orta bütünlüklü belirteç) → <c>CreateEnvironmentBlock</c> → <c>CreateProcessAsUser</c>.
///   Süreç SYSTEM yetkisi taşımaz.</item>
/// </list>
/// </summary>
public static class SessionAgentLauncher
{
    /// <summary>Etkin konsol oturumu; konsola bağlı oturum yoksa null (ör. geçiş sırasında).</summary>
    public static uint? ActiveConsoleSession()
    {
        uint id = ServiceNative.WTSGetActiveConsoleSessionId();
        return id == 0xFFFFFFFF ? null : id;
    }

    /// <summary>Oturumda etkileşimli kullanıcı oturum açmış mı (oturum açma ekranında false).</summary>
    public static bool IsUserLoggedOn(uint sessionId)
    {
        if (!ServiceNative.WTSQuerySessionInformationW(0, sessionId, ServiceNative.WTSUserName, out nint buf, out uint bytes))
            return false;
        try
        {
            return bytes > 2 && Marshal.PtrToStringUni(buf) is { Length: > 0 };
        }
        finally
        {
            ServiceNative.WTSFreeMemory(buf);
        }
    }

    /// <summary>
    /// Oturumdaki kullanıcının belirteci; oturum açmış kullanıcı yoksa (oturum açma ekranı) null.
    /// Başka hatalarda <see cref="Win32Exception"/>.
    /// </summary>
    public static UserToken? OpenUserToken(uint sessionId)
    {
        if (!ServiceNative.WTSQueryUserToken(sessionId, out nint token))
        {
            int err = Marshal.GetLastPInvokeError();
            if (err == ServiceNative.ERROR_NO_TOKEN)
                return null;
            throw new Win32Exception(err, "WTSQueryUserToken");
        }
        try
        {
            return new UserToken(token, sessionId);
        }
        catch
        {
            ServiceNative.CloseHandle(token);
            throw;
        }
    }

    /// <summary>
    /// <paramref name="exePath"/>'i <paramref name="sessionId"/> oturumunda SYSTEM olarak başlatır. Komut satırı
    /// <c>"exePath" arguments</c> olur. Başarısızlıkta <see cref="Win32Exception"/>.
    /// </summary>
    public static unsafe AgentProcess Launch(uint sessionId, string exePath, string arguments, string workingDirectory)
    {
        CheckPath(exePath);
        nint self = 0, primary = 0;
        try
        {
            if (!ServiceNative.OpenProcessToken(ServiceNative.GetCurrentProcess(),
                    ServiceNative.TOKEN_DUPLICATE | ServiceNative.TOKEN_QUERY | ServiceNative.TOKEN_ASSIGN_PRIMARY
                    | ServiceNative.TOKEN_ADJUST_DEFAULT | ServiceNative.TOKEN_ADJUST_SESSIONID, out self))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "OpenProcessToken");
            if (!ServiceNative.DuplicateTokenEx(self, ServiceNative.MAXIMUM_ALLOWED, 0, ServiceNative.SecurityImpersonation,
                    ServiceNative.TokenPrimary, out primary))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "DuplicateTokenEx");
            uint sid = sessionId;
            if (!ServiceNative.SetTokenInformation(primary, ServiceNative.TokenSessionId, &sid, sizeof(uint)))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetTokenInformation(TokenSessionId)");
            return Start(primary, exePath, arguments, workingDirectory, environment: 0);
        }
        finally
        {
            if (primary != 0) ServiceNative.CloseHandle(primary);
            if (self != 0) ServiceNative.CloseHandle(self);
        }
    }

    /// <summary>
    /// S4-4: <paramref name="exePath"/>'i oturum açmış kullanıcı olarak (onun belirteci ve ortamıyla) başlatır.
    /// Başarısızlıkta <see cref="Win32Exception"/>.
    /// </summary>
    public static AgentProcess LaunchAsUser(UserToken user, string exePath, string arguments, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(user);
        CheckPath(exePath);
        nint env = 0;
        try
        {
            if (!ServiceNative.CreateEnvironmentBlock(out env, user.Handle, inherit: false))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateEnvironmentBlock");
            return Start(user.Handle, exePath, arguments, workingDirectory, env);
        }
        finally
        {
            if (env != 0) ServiceNative.DestroyEnvironmentBlock(env);
        }
    }

    private static void CheckPath(string exePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);
        if (!Path.IsPathFullyQualified(exePath))
            throw new ArgumentException("Tam yol gerekli.", nameof(exePath));
    }

    private static unsafe AgentProcess Start(nint primary, string exePath, string arguments, string workingDirectory, nint environment)
    {
        // CreateProcessAsUserW komut satırını değiştirebilir: yazılabilir tampon.
        string cmd = $"\"{exePath}\" {arguments}";
        char[] cmdBuf = new char[cmd.Length + 1];
        cmd.CopyTo(cmdBuf);
        var si = new ServiceNative.STARTUPINFOW { cb = sizeof(ServiceNative.STARTUPINFOW) };
        ServiceNative.PROCESS_INFORMATION pi;
        uint flags = ServiceNative.CREATE_NO_WINDOW | ServiceNative.CREATE_NEW_PROCESS_GROUP
                     | (environment != 0 ? ServiceNative.CREATE_UNICODE_ENVIRONMENT : 0);
        fixed (char* app = exePath)
        fixed (char* cl = cmdBuf)
        fixed (char* desk = @"winsta0\default")
        fixed (char* cwd = workingDirectory)
        {
            si.lpDesktop = desk;
            if (!ServiceNative.CreateProcessAsUserW(primary, app, cl, 0, 0, false, flags, environment, cwd, &si, &pi))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateProcessAsUser");
        }
        ServiceNative.CloseHandle(pi.hThread);
        return new AgentProcess(new SafeProcessHandle(pi.hProcess, ownsHandle: true), (int)pi.dwProcessId);
    }
}

/// <summary>S4-4: oturum açmış kullanıcının birincil belirteci (<c>WTSQueryUserToken</c>) ve SID'i.</summary>
public sealed class UserToken : IDisposable
{
    private nint _handle;

    internal UserToken(nint handle, uint sessionId)
    {
        _handle = handle;
        SessionId = sessionId;
        using var id = new System.Security.Principal.WindowsIdentity(handle);
        Sid = id.User ?? throw new InvalidOperationException("Kullanıcı SID'i okunamadı.");
    }

    public uint SessionId { get; }

    /// <summary>Kullanıcının SID'i (arayüz kanalının ACL'i için).</summary>
    public System.Security.Principal.SecurityIdentifier Sid { get; }

    internal nint Handle => _handle != 0 ? _handle : throw new ObjectDisposedException(nameof(UserToken));

    public void Dispose()
    {
        nint h = Interlocked.Exchange(ref _handle, 0);
        if (h != 0)
            ServiceNative.CloseHandle(h);
    }
}

/// <summary>Başlatılan ajan süreci.</summary>
public sealed class AgentProcess : IDisposable
{
    private readonly SafeProcessHandle _handle;
    private readonly ManualResetEvent _exited;

    internal AgentProcess(SafeProcessHandle handle, int pid)
    {
        _handle = handle;
        Id = pid;
        _exited = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(handle.DangerousGetHandle(), ownsHandle: false) };
    }

    public int Id { get; }

    public bool HasExited => _exited.WaitOne(0);

    /// <summary>Süreç bitince tamamlanır.</summary>
    public Task WaitForExitAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reg = ThreadPool.RegisterWaitForSingleObject(_exited, (_, _) => tcs.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        ct.Register(() => tcs.TrySetCanceled(ct));
        return tcs.Task.ContinueWith(t =>
        {
            reg.Unregister(null);
            return t;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
    }

    public void Kill()
    {
        if (!HasExited)
            ServiceNative.TerminateProcess(_handle.DangerousGetHandle(), 1);
    }

    public void Dispose()
    {
        _exited.Dispose();
        _handle.Dispose();
    }
}
