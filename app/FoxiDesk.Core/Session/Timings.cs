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
    /// <summary>S7 (P5): uçuş penceresinin alt sınırı (RTT/ortalama kare bilinmiyorken de bu kadar onaysız kare).</summary>
    public int MinUnackedFrames { get; init; } = 2;
    /// <summary>S7 (P5): uçuş penceresinin üst sınırı (kuyruk ve bellek sınırlı kalır).</summary>
    public int MaxUnackedFrames { get; init; } = 8;
    /// <summary>S7 (P5): alt sınırın üstündeki kareler için en eski onaysız karenin taban RTT'yi aşabileceği pay.</summary>
    public TimeSpan QueueDelaySlack { get; init; } = TimeSpan.FromMilliseconds(50);
    public int JpegQuality { get; init; } = 70;

    // Faz 7 (S4-1): performans
    /// <summary>Viewer'ın RTT ölçümü için PING aralığı (PingInterval'dan kısaysa o kullanılır).</summary>
    public TimeSpan RttProbeInterval { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Hibrit netlik: ekran bu kadar değişmezse video üzerine yüksek kaliteli JPEG karolar gönderilir.</summary>
    public TimeSpan HybridRefreshDelay { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Hibrit yenileme karolarının JPEG kalitesi.</summary>
    public int HybridJpegQuality { get; init; } = 90;
    /// <summary>Tek bir hibrit yenileme TILES mesajının yaklaşık üst sınırı (kalanı sonraki mesajlara).</summary>
    public int HybridMaxBytes { get; init; } = 512 * 1024;
    /// <summary>KEYFRAME_REQ en fazla bu aralıkla karşılanır (bekleyen istek birleştirilir).</summary>
    public TimeSpan KeyframeMinInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>Uyarlanabilir kalite (AIMD) sınırları; null = varsayılanlar.</summary>
    public AdaptiveLimits Adaptive { get; init; } = AdaptiveLimits.Default;
}
