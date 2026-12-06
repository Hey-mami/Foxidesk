using System.Diagnostics;
using FoxiDesk.Core;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Windows.Audit;

/// <summary>
/// S6-4: denetim olaylarını Windows Olay Günlüğü'ne (Application) yazar; kaynak adı <see cref="SourceName"/>
/// (= ürün adı). Olay kimlikleri sabittir (<see cref="AuditEventIds"/>, docs/kurumsal-dagitim.md). Yalnızca meta veri.
/// Kaynak MSI tarafından kaydedilir; servis (SYSTEM) eksikse <see cref="EnsureSource"/> ile oluşturur. Kullanıcı
/// uygulaması kaynak yoksa yazmaz (oluşturmak yönetici ister). Yazma hatası oturumu etkilemez.
/// </summary>
public sealed class EventLogAuditLog : IAuditLog
{
    public const string LogName = "Application";

    private readonly string _source;
    private readonly Func<bool> _enabled;

    /// <param name="enabled">Her yazımda sorulur (Grup İlkesi <c>EventLogEnabled=0</c> kapatır).</param>
    public EventLogAuditLog(Func<bool>? enabled = null) : this(SourceName, enabled)
    {
    }

    internal EventLogAuditLog(string source, Func<bool>? enabled)
    {
        _source = source;
        _enabled = enabled ?? (() => true);
    }

    public static string SourceName => Brand.ProductName;

    /// <summary>
    /// Kaynak kayıtlı mı; değilse oluşturmayı dener (yalnızca yönetici/SYSTEM başarır). Kayıtlıysa veya oluşturulduysa true.
    /// </summary>
    public static bool EnsureSource() => EnsureSource(SourceName);

    internal static bool EnsureSource(string source)
    {
        try
        {
            if (EventLog.SourceExists(source))
                return true;
            EventLog.CreateEventSource(new EventSourceCreationData(source, LogName));
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException
                                   or UnauthorizedAccessException or ArgumentException or IOException)
        {
            CoreDiagnostics.Warn("event log source unavailable", ex);
            return false;
        }
    }

    /// <summary>Kaynak kayıtlı mı (oluşturmaz). Standart kullanıcıda bazı günlükler okunamazsa false.</summary>
    public static bool SourceExists()
    {
        try { return EventLog.SourceExists(SourceName); }
        catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void Write(AuditEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var (id, level) = AuditEventIds.For(e.Event);
        Write(id, level, AuditEventIds.Format(e));
    }

    /// <summary>Servis başladı/durdu gibi oturum dışı olaylar.</summary>
    public void Write(int eventId, AuditLevel level, string message)
    {
        if (!_enabled())
            return;
        try
        {
            EventLog.WriteEntry(_source, message, level == AuditLevel.Warning ? EventLogEntryType.Warning : EventLogEntryType.Information,
                eventId);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException
                                   or ArgumentException or System.ComponentModel.Win32Exception or IOException)
        {
            CoreDiagnostics.Warn("event log write failed", ex);
        }
    }
}
