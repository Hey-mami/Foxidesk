using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Net;

/// <summary>
/// S5-3: host'un onaydan hemen sonra bildirdiği araçlar (TOOLS_INFO, 0x70). Eski host göndermez: viewer'da
/// <see cref="ViewerSession.HostTools"/> null kalır ve araçlar pasif görünür.
/// </summary>
/// <param name="CanRestart">Uzaktan yeniden başlatma bu oturumda istenebilir (kontrol izni + platform desteği).</param>
/// <param name="CanLock">Uzaktan kilitleme (Win+L karşılığı) istenebilir.</param>
/// <param name="SystemInfo">Sistem bilgisi istenebilir.</param>
/// <param name="MacAddress">Wake-on-LAN için etkin yerel ağ bağdaştırıcısının MAC adresi ("AA-BB-CC-DD-EE-FF") veya null.</param>
public sealed record HostToolsInfo(bool CanRestart, bool CanLock, bool SystemInfo, string? MacAddress);

/// <summary>S5-3: host'un uyguladığı hız/kalite tercihi ve o anki hedefleri (QUALITY_STATE, 0x74).</summary>
public sealed record QualityState(QualityPreset Preset, int Fps, int BitrateBps, int JpegQuality);

/// <summary>S5-3: RESTART_RESULT (0x76). Ok=false ise <see cref="Reason"/> bir <see cref="RestartReasons"/> kodudur.</summary>
public sealed record RestartResult(bool Ok, string? Reason);

public static class RestartReasons
{
    /// <summary>Host kullanıcısı "Hayır" dedi.</summary>
    public const string Rejected = "rejected";
    /// <summary>Host kullanıcısı süresi içinde yanıt vermedi (veya viewer yanıtı beklerken süre doldu).</summary>
    public const string Timeout = "timeout";
    /// <summary>Kontrol izni yok veya katılımsız oturumda yeniden başlatmaya izin verilmemiş.</summary>
    public const string NoPermission = "no_permission";
    /// <summary>Platform desteklemiyor / soracak kimse yok (ör. oturum açma ekranı, onaylı oturum).</summary>
    public const string Unavailable = "unavailable";
    /// <summary>Zaten bir istek sürüyor.</summary>
    public const string Busy = "busy";
    public const string Error = "error";
    /// <summary>Viewer yerel kodu: bağlantı yanıt gelmeden koptu.</summary>
    public const string ConnectionLost = "connection_lost";
}

/// <summary>S5-3: oturum araçlarının kapanma nedeni (host yeniden başlatılıyor).</summary>
public static class SessionToolReasons
{
    public const string Restart = "restart";
}
