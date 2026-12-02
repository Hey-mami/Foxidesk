using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace FoxiDesk.Windows.Service;

/// <summary>
/// S4-2: servis ↔ oturum ajanı adlandırılmış kanalı (named pipe). Güvenlik:
/// <list type="bullet">
/// <item>ACL yalnızca SYSTEM'e izin verir (Administrators dahil başka kimse bağlanamaz/okuyamaz).</item>
/// <item>Ad her başlatmada rastgeledir ve <see cref="PipeOptions.FirstPipeInstance"/> ile açılır: önceden aynı adla
///   kanal açan (squatting) olursa oluşturma başarısız olur.</item>
/// <item>Uzak istemciler reddedilir (<see cref="PipeOptions.CurrentUserOnly"/> değil: istemci başka oturumdaki SYSTEM;
///   bunun yerine ACL + <c>PIPE_REJECT_REMOTE_CLIENTS</c> varsayılanı).</item>
/// <item>Servis, bağlanan istemcinin süreç kimliğinin kendi başlattığı ajan olduğunu doğrular
///   (<see cref="ClientProcessId"/>); ajan da kanalın sahibinin SYSTEM olduğunu doğrular (<see cref="VerifyServerIsSystem"/>).</item>
/// </list>
/// </summary>
public static class AgentPipe
{
    public static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    /// <summary>Tahmin edilemez kanal adı (ör. "FoxiDesk-agent-3f9a…").</summary>
    public static string NewName(string product) =>
        $"{product}-agent-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";

    /// <summary>Yalnızca SYSTEM'in bağlanabildiği tek örnekli sunucu kanalı.</summary>
    public static NamedPipeServerStream CreateServer(string name)
    {
        ValidateName(name);
        // Sahip belirtilmez: belirtecin varsayılan sahibi (SYSTEM veya Administrators) kullanılır.
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(LocalSystem, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: 64 * 1024, outBufferSize: 1024 * 1024, security);
    }

    /// <summary>Bağlanan istemcinin süreç kimliği.</summary>
    public static int ClientProcessId(NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return ServiceNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid) ? (int)pid : -1;
    }

    /// <summary>Ajan tarafı: kanala bağlanır ve sahibinin SYSTEM olduğunu doğrular.</summary>
    public static async Task<NamedPipeClientStream> ConnectAsync(string name, TimeSpan timeout, CancellationToken ct)
    {
        ValidateName(name);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        try
        {
            await client.ConnectAsync((int)timeout.TotalMilliseconds, ct).ConfigureAwait(false);
            VerifyServerIsSystem(client);
            // Servisler oturum 0'da çalışır; kullanıcı süreçleri asla oturum 0'da değildir.
            if (!ServiceNative.GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out uint serverPid)
                || !ServiceNative.ProcessIdToSessionId(serverPid, out uint serverSession) || serverSession != 0)
                throw new UnauthorizedAccessException("Ajan kanalının sunucusu oturum 0'daki servis değil.");
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>
    /// Kanal nesnesinin sahibi SYSTEM veya Administrators değilse <see cref="UnauthorizedAccessException"/>. Standart bir
    /// kullanıcı sahibi yalnızca kendisi olan bir kanal açabilir; yönetici zaten makinenin sahibidir.
    /// </summary>
    public static void VerifyServerIsSystem(PipeStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (owner is not SecurityIdentifier sid || !(sid.Equals(LocalSystem) || sid.Equals(Administrators)))
            throw new UnauthorizedAccessException("Ajan kanalının sahibi SYSTEM/Administrators değil.");
    }

    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Length > 200 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw new ArgumentException("Geçersiz kanal adı.", nameof(name));
    }
}
