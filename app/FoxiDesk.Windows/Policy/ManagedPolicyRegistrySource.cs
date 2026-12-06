using System.Security.Principal;
using FoxiDesk.Core;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Policy;
using FoxiDesk.Core.Service;
using Microsoft.Win32;

namespace FoxiDesk.Windows.Policy;

/// <summary>
/// S6-3/S6-4: domain/Olay Günlüğü ilkelerinin okuyucusu (S6-2 genel ilkeler: <see cref="RegistryPolicySource"/>) — <c>HKLM\Software\Policies\&lt;Ürün&gt;</c> (yalnızca yöneticiler/GPO yazabilir;
/// herkes okuyabilir). Değer adları docs/kurumsal-dagitim.md'dedir; adlar <see cref="PolicyNames"/>'dedir (ADMX ile testle eşlenir).
/// Okuma hatası = ilke yok (<see cref="ManagedPolicy.None"/>). Grup adları (<c>ALAN\Grup</c>) SID'e çevrilir; SID tercih edilir.
/// </summary>
public sealed class ManagedPolicyRegistrySource : IManagedPolicySource
{
    public const string DomainAuthEnabled = PolicyNames.DomainAuthEnabled;
    public const string DomainAuthGroups = PolicyNames.DomainAuthGroups;
    public const string DomainAuthRequireKnownDevice = PolicyNames.DomainAuthRequireKnownDevice;
    public const string DomainAuthAllowNtlm = PolicyNames.DomainAuthAllowNtlm;
    public const string LanAnnounceComputerName = PolicyNames.AllowLanNameBroadcast; // S6-2 ADMX adı
    public const string EventLogEnabled = PolicyNames.EventLogEnabled;

    private readonly RegistryKey _hive;
    private readonly string _path;

    /// <summary>Üretim: HKLM\Software\Policies\&lt;Ürün&gt;.</summary>
    public ManagedPolicyRegistrySource() : this(Registry.LocalMachine, KeyPath)
    {
    }

    /// <summary>Testler: başka bir kök/yol (ör. HKCU altında geçici anahtar).</summary>
    internal ManagedPolicyRegistrySource(RegistryKey hive, string path)
    {
        _hive = hive;
        _path = path;
    }

    public static string KeyPath => PolicyNames.RegistrySubKey;

    /// <summary>Ad → SID çevirici (testler sahte verebilir).</summary>
    internal Func<string, string?> TranslateName { get; init; } = TranslateAccount;

    public ManagedPolicy Read()
    {
        try
        {
            using var key = _hive.OpenSubKey(_path, writable: false);
            if (key is null)
                return ManagedPolicy.None;
            return new ManagedPolicy
            {
                DomainAuthEnabled = Flag(key, DomainAuthEnabled),
                DomainAuthGroups = Groups(key),
                DomainAuthRequireKnownDevice = Flag(key, DomainAuthRequireKnownDevice),
                DomainAuthAllowNtlm = Flag(key, DomainAuthAllowNtlm),
                LanAnnounceComputerName = Flag(key, LanAnnounceComputerName),
                EventLogEnabled = Flag(key, EventLogEnabled),
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            CoreDiagnostics.Warn("policy registry unreadable", ex);
            return ManagedPolicy.None;
        }
    }

    /// <summary>DWORD 0/1 (başka tür veya değer = yapılandırılmamış).</summary>
    private static bool? Flag(RegistryKey key, string name)
    {
        if (ValueMissing(key, name) || key.GetValueKind(name) is not RegistryValueKind.DWord)
            return null;
        return key.GetValue(name) is int v ? v switch { 0 => false, 1 => true, _ => null } : null;
    }

    private static bool ValueMissing(RegistryKey key, string name) => !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<string>? Groups(RegistryKey key)
    {
        if (ValueMissing(key, DomainAuthGroups))
            return null;
        string[] raw = key.GetValue(DomainAuthGroups) switch
        {
            string[] multi => multi,
            string single => single.Split([';', ','], StringSplitOptions.RemoveEmptyEntries),
            _ => [],
        };
        var sids = new List<string>();
        foreach (var entry in raw.Take(DomainSids.MaxAllowedGroups * 2))
        {
            string e = entry.Trim();
            if (e.Length is 0 or > 256)
                continue;
            if (DomainSids.IsValid(e))
                sids.Add(e.ToUpperInvariant());
            else if (e.Contains('\\', StringComparison.Ordinal) && TranslateName(e) is { } sid && DomainSids.IsValid(sid))
                sids.Add(sid.ToUpperInvariant());
            else
                CoreDiagnostics.Warn("policy: ignored group entry (not a SID or resolvable DOMAIN\\Group)");
        }
        return sids;
    }

    private static string? TranslateAccount(string name)
    {
        try
        {
            return ((SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier))).Value;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }
}
