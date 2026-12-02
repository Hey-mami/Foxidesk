using FoxiDesk.Core.Config;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Service;

namespace FoxiDesk.Tests;

/// <summary>S3-6: bağlantı kodu (docs/protocol.md §6) — çözümleme tablosu, hata metinleri, biçimleme.</summary>
public class ConnectionCodeTests
{
    private const string Pin = "32f7ff1c9a0b4e5d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a39281706f5e4d3b051";

    public static TheoryData<string, string, int> Valid => new()
    {
        { $"FOXI1:192.168.1.10:8443:{Pin}", "192.168.1.10", 8443 },
        { $"FOXI1:relay.firma.com.tr:443:{Pin}", "relay.firma.com.tr", 443 },
        { $"FOXI1:[2001:db8::1]:8443:{Pin}", "2001:db8::1", 8443 },
        { $"FOXI1:[::1]:1:{Pin}", "::1", 1 },
        { $"FOXI1:localhost:65535:{Pin}", "localhost", 65535 },
        // Büyük harfli pin kabul edilir, küçük harfe çevrilir.
        { $"FOXI1:10.0.0.5:8443:{Pin.ToUpperInvariant()}", "10.0.0.5", 8443 },
        // Baştaki/sondaki boşluk ve satır sonu atılır.
        { $"  \tFOXI1:10.0.0.5:8443:{Pin}\r\n", "10.0.0.5", 8443 },
        // Relay çıktısındaki satırın tamamı kopyalanmış.
        { $"Bağlantı kodu (LAN 192.168.1.10): FOXI1:192.168.1.10:8443:{Pin}", "192.168.1.10", 8443 },
    };

    [Theory]
    [MemberData(nameof(Valid))]
    public void Valid_codes_parse(string code, string host, int port)
    {
        var r = ConnectionCode.Parse(code);
        Assert.True(r.IsValid, r.Message);
        Assert.Equal(ConnectionCodeError.None, r.Error);
        Assert.Null(r.Message);
        Assert.Equal(new RelayEndpoint(host, port, Pin), r.Endpoint);
    }

    public static TheoryData<string?, ConnectionCodeError, string> Invalid => new()
    {
        { null, ConnectionCodeError.Empty, ConnectionCode.NotACodeMessage },
        { "   ", ConnectionCodeError.Empty, ConnectionCode.NotACodeMessage },
        { "merhaba", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { "https://relay.firma.com.tr", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        // Önek büyük/küçük harf duyarlı.
        { $"foxi1:10.0.0.5:8443:{Pin}", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { $"FOXI1:10.0.0.5:8443:{Pin}\nFOXI1:10.0.0.6:8443:{Pin}", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { $"FOXI1:10.0.0.5:8443\n:{Pin}", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { $"FOXI1:10.0.0.5 :8443:{Pin}", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { "FOXI1:", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { "FOXI1:10.0.0.5", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { $"FOXI1:{Pin}", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { $"FOXI0:10.0.0.5:8443:{Pin}", ConnectionCodeError.NotACode, ConnectionCode.NotACodeMessage },
        { $"FOXI2:10.0.0.5:8443:{Pin}", ConnectionCodeError.NewerVersion, "Bu kod daha yeni bir sürüm için (FOXI2). Uygulamayı güncelleyin." },
        { "FOXI12:herhangi", ConnectionCodeError.NewerVersion, "Bu kod daha yeni bir sürüm için (FOXI12). Uygulamayı güncelleyin." },
        { $"FOXI1:10.0.0.5:0:{Pin}", ConnectionCodeError.BadPort, "Port 1–65535 arasında olmalı." },
        { $"FOXI1:10.0.0.5:65536:{Pin}", ConnectionCodeError.BadPort, "Port 1–65535 arasında olmalı." },
        { $"FOXI1:10.0.0.5:84a3:{Pin}", ConnectionCodeError.BadPort, "Port 1–65535 arasında olmalı." },
        { $"FOXI1:10.0.0.5::{Pin}", ConnectionCodeError.BadPort, "Port 1–65535 arasında olmalı." },
        { $"FOXI1:10.0.0.5:+443:{Pin}", ConnectionCodeError.BadPort, "Port 1–65535 arasında olmalı." },
        { "FOXI1:10.0.0.5:8443:32f7ff1c", ConnectionCodeError.BadPinLength, "Sunucu kimliği 64 karakter olmalı (şu an 8)." },
        { $"FOXI1:10.0.0.5:8443:{Pin}00", ConnectionCodeError.BadPinLength, "Sunucu kimliği 64 karakter olmalı (şu an 66)." },
        { "FOXI1:10.0.0.5:8443:", ConnectionCodeError.BadPinLength, "Sunucu kimliği 64 karakter olmalı (şu an 0)." },
        { $"FOXI1:10.0.0.5:8443:{new string('g', 64)}", ConnectionCodeError.BadPinChars, ConnectionCode.BadPinCharsMessage },
        // Köşeli parantezsiz IPv6, boş host, eksik IPv4, bölge kimliği.
        { $"FOXI1:2001:db8::1:8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        { $"FOXI1::8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        { $"FOXI1:192.168.1:8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        { $"FOXI1:[fe80::1%3]:8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        { $"FOXI1:[10.0.0.5]:8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        { $"FOXI1:010.0.0.5:8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        { $"FOXI1:10.0.0.256:8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        { $"FOXI1:relay_firma!:8443:{Pin}", ConnectionCodeError.BadHost, ConnectionCode.BadHostMessage },
        // Sık hata: relay'in pin satırı ya da yalnızca pin yapıştırıldı.
        { $"Relay SPKI SHA-256 pin: {Pin}", ConnectionCodeError.PinLinePasted, ConnectionCode.PinLineMessage },
        { Pin, ConnectionCodeError.PinLinePasted, ConnectionCode.PinLineMessage },
        { $"  {Pin.ToUpperInvariant()}  ", ConnectionCodeError.PinLinePasted, ConnectionCode.PinLineMessage },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_codes_report_exact_turkish_reason(string? code, ConnectionCodeError error, string message)
    {
        var r = ConnectionCode.Parse(code);
        Assert.False(r.IsValid);
        Assert.Null(r.Endpoint);
        Assert.Equal(error, r.Error);
        Assert.Equal(message, r.Message);
    }

    [Fact]
    public void Design_texts_are_exact()
    {
        Assert.Equal("Bu bir bağlantı kodu değil. Kod FOXI1: ile başlar ve tek satırdır.", ConnectionCode.NotACodeMessage);
        Assert.Equal("Port 1–65535 arasında olmalı.", ConnectionCode.BadPortMessage);
        Assert.Equal("Sunucu kimliği 64 karakter olmalı (şu an 63).", ConnectionCode.PinLengthMessage(63));
    }

    [Fact]
    public void Very_long_input_is_rejected_without_parsing()
    {
        var r = ConnectionCode.Parse("FOXI1:" + new string('a', 5000));
        Assert.Equal(ConnectionCodeError.NotACode, r.Error);
        Assert.False(ConnectionCode.IsValidCode(new string('x', 100_000)));
    }

    [Theory]
    [InlineData("192.168.1.10", 8443, "FOXI1:192.168.1.10:8443:")]
    [InlineData("relay.firma.com.tr", 443, "FOXI1:relay.firma.com.tr:443:")]
    [InlineData("2001:db8::1", 8443, "FOXI1:[2001:db8::1]:8443:")]
    [InlineData("[2001:db8::1]", 8443, "FOXI1:[2001:db8::1]:8443:")]
    public void Format_round_trips(string host, int port, string prefix)
    {
        var code = ConnectionCode.Format(new RelayEndpoint(host, port, Pin.ToUpperInvariant()));
        Assert.Equal(prefix + Pin, code);
        var back = ConnectionCode.Parse(code);
        Assert.True(back.IsValid);
        Assert.Equal(host.Trim('[', ']'), back.Endpoint!.Host);
        Assert.True(ConnectionCode.IsValidCode(code));
    }

    [Fact]
    public void Format_rejects_invalid_endpoint() =>
        Assert.Throws<ArgumentException>(() => ConnectionCode.Format(new RelayEndpoint("10.0.0.5", 0, Pin)));

    [Fact]
    public void Service_config_switches_to_relay_and_keeps_unattended_settings()
    {
        var c = new ServiceConfig { DisplayName = "Muhasebe" };
        c.Unattended.Enabled = true;
        c.SetRelay(ConnectionCode.Parse($"FOXI1:[2001:db8::1]:8443:{Pin.ToUpperInvariant()}").Endpoint!);
        Assert.False(c.IsLanMode);
        Assert.True(c.IsRelayConfigured);
        Assert.Equal(new RelayEndpoint("2001:db8::1", 8443, Pin), c.ToEndpoint());
        Assert.True(c.Unattended.Enabled);
        Assert.Equal("Muhasebe", c.DisplayName);
    }
}
