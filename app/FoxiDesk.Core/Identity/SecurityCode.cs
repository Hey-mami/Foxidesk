using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace FoxiDesk.Core.Identity;

/// <summary>
/// İki tarafın da gördüğü 6 haneli güvenlik kodu (docs/protocol.md §3).
/// <c>h = SHA-256(min(a, b) || max(a, b))</c>, <c>kod = BE_u32(h[0..4]) % 1_000_000</c>, "482 913" biçiminde.
/// </summary>
public static class SecurityCode
{
    /// <param name="spkiA">Bir tarafın SHA-256(SPKI DER) değeri (32 bayt).</param>
    /// <param name="spkiB">Diğer tarafın SHA-256(SPKI DER) değeri (32 bayt).</param>
    public static string Compute(byte[] spkiA, byte[] spkiB)
    {
        ArgumentNullException.ThrowIfNull(spkiA);
        ArgumentNullException.ThrowIfNull(spkiB);
        if (spkiA.Length != 32 || spkiB.Length != 32)
            throw new ArgumentException("SPKI SHA-256 değerleri 32 bayt olmalı.");

        bool aFirst = spkiA.AsSpan().SequenceCompareTo(spkiB) <= 0;
        Span<byte> buf = stackalloc byte[64];
        (aFirst ? spkiA : spkiB).CopyTo(buf);
        (aFirst ? spkiB : spkiA).CopyTo(buf[32..]);

        Span<byte> h = stackalloc byte[32];
        SHA256.HashData(buf, h);
        uint code = BinaryPrimitives.ReadUInt32BigEndian(h) % 1_000_000;
        string digits = code.ToString("D6", CultureInfo.InvariantCulture);
        return string.Concat(digits.AsSpan(0, 3), " ", digits.AsSpan(3, 3));
    }
}
