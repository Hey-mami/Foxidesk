namespace FoxiDesk.Core.Session;

/// <summary>
/// Zaman aşımları ve aralıklar. Varsayılanlar docs/protocol.md'deki değerlerdir;
/// testler daha kısa değerler verebilir (internal).
/// </summary>
internal sealed record Timings
{
    public static readonly Timings Default = new();

    // Relay (§2)
    public TimeSpan RelayHandshakeTimeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Viewer'ın paired beklemesi: relay 15 sn bekler, üstüne ağ payı.</summary>
    public TimeSpan ViewerPairTimeout { get; init; } = TimeSpan.FromSeconds(25);
    public TimeSpan RelayPingInterval { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Kontrol bağlantısında bu kadar süre satır gelmezse bağlantı ölü sayılır.</summary>
    public TimeSpan RelaySilenceTimeout { get; init; } = TimeSpan.FromSeconds(95);
    public TimeSpan ReconnectBase { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ReconnectMax { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Aynı kodlu kayıt hatası için <c>HostAgent.ConnectionError</c> en fazla bu aralıkla yeniden tetiklenir.</summary>
    public TimeSpan ConnectionErrorRepeat { get; init; } = TimeSpan.FromSeconds(60);

    // Oturum (§4)
    public TimeSpan HelloTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan TlsHandshakeTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan ConsentTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan WriteTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>CLOSE gönderildikten sonra karşı tarafın kapatmasını bekleme süresi.</summary>
    public TimeSpan LingerTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan CaptureTimeout { get; init; } = TimeSpan.FromMilliseconds(100);
    public int MaxUnackedFrames { get; init; } = 2;
    public int JpegQuality { get; init; } = 70;
}
