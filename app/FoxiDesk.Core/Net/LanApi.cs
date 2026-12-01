// Yerel ağ modu (sunucusuz) genel API'si. Bkz. docs/core-api.md "Yerel ağ modu", docs/protocol.md §5.
using System.Net;

namespace FoxiDesk.Core.Net;

/// <summary>Yerel ağ modunda host dinleyici ayarları.</summary>
/// <param name="Port">İlk denenen TCP portu (varsayılan 45000). 0 = işletim sistemi seçer (testler).</param>
/// <param name="PortAttempts">Port doluysa sırayla denenecek port sayısı (45000–45009).</param>
/// <param name="BindAddress">Dinlenen adres; null = tüm IPv4 arayüzleri.</param>
public sealed record LanHostOptions(int Port = LanHostOptions.DefaultPort, int PortAttempts = 10, IPAddress? BindAddress = null)
{
    public const int DefaultPort = 45000;
}

/// <summary>
/// Viewer'ın aradığı yerel ağ ID'si, host'un TLS sertifikasından türetilen ID ile eşleşmiyor: biri başka bir cihazın
/// kimliğine bürünmeye çalışıyor olabilir (veya duyuru bayat). Bağlantı TLS el sıkışmasında kesilir.
/// </summary>
public sealed class LanIdMismatchException(string expectedId, string actualId)
    : Exception($"Aranan yerel ağ ID'si {expectedId}, karşı cihazın anahtarından türetilen ID {actualId}.")
{
    public string ExpectedId { get; } = expectedId;
    public string ActualId { get; } = actualId;
}

/// <summary>
/// Yerel ağ modu hata kodları (<see cref="RelayError.Code"/>, <see cref="LanDiscovery.Error"/>).
/// Viewer tarafı TCP/TLS hataları <see cref="RelayException"/> kodlarını kullanır ("unreachable", "timeout", "tls" …).
/// </summary>
public static class LanErrorCodes
{
    /// <summary>45000–45009 portlarının hepsi kullanımda (başka bir örnek veya program).</summary>
    public const string PortInUse = "lan_port_in_use";
    /// <summary>Dinleyici başka bir nedenle açılamadı veya kapandı.</summary>
    public const string Listen = "lan_listen";
    /// <summary>UDP 45100 bağlanamadı: duyurular alınamıyor (yalnızca sorgu yanıtları ve IP ile bağlanma çalışır).</summary>
    public const string DiscoveryPortInUse = "lan_discovery_port_in_use";
    /// <summary>UDP soketi hiç açılamadı veya yayın gönderilemiyor (ağ/güvenlik duvarı).</summary>
    public const string DiscoveryBlocked = "lan_discovery_blocked";
}

/// <summary>Ağda görülen bir cihaz. <paramref name="Endpoint"/> = duyurunun kaynak IP'si + duyurulan TCP portu.</summary>
public sealed record LanDevice(string Id, IPEndPoint Endpoint, DateTimeOffset LastSeen);
