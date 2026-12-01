using System.Buffers.Binary;
using System.Globalization;

namespace FoxiDesk.Core.Identity;

/// <summary>
/// Yerel ağ modu ID'si (docs/protocol.md §5.1): cihaz anahtarından türetilir, kendini doğrular.
/// <c>id = BE_u64(SHA-256(SPKI DER)[0..8]) % 900_000_000 + 100_000_000</c> → 9 hane, ilk hane 1–9.
/// Viewer, TLS sonrası host sertifikasından aynı değeri hesaplayıp aradığı ID ile karşılaştırır.
/// Uyarı: ~30 bit; çevrimdışı ~1e9 anahtar üretimiyle çakışma aranabilir. Güvenlik kodu + TOFU korumayı sürdürür.
/// </summary>
public static class LanId
{
    /// <param name="spkiSha256">SHA-256(SPKI DER), 32 bayt (<see cref="IDeviceIdentity.SpkiSha256"/>).</param>
    public static string FromSpkiSha256(ReadOnlySpan<byte> spkiSha256)
    {
        if (spkiSha256.Length != 32)
            throw new ArgumentException("SPKI SHA-256 32 bayt olmalı.", nameof(spkiSha256));
        ulong v = BinaryPrimitives.ReadUInt64BigEndian(spkiSha256);
        return (v % 900_000_000UL + 100_000_000UL).ToString(CultureInfo.InvariantCulture);
    }

    public static string For(IDeviceIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return FromSpkiSha256(identity.SpkiSha256);
    }

    /// <summary>9 hane, ilk hane 1–9 (relay ID biçimiyle aynı).</summary>
    public static bool IsValid(string? id) =>
        id is { Length: 9 } && id[0] is >= '1' and <= '9' && id.All(char.IsAsciiDigit);

    /// <summary>TOFU deposundaki anahtar: relay ID'leriyle karışmasın diye "lan:" önekli.</summary>
    internal static string KnownHostsKey(string id) => "lan:" + id;
}
