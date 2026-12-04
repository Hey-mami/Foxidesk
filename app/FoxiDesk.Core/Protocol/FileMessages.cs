using System.Buffers.Binary;
using System.Text.Json;

namespace FoxiDesk.Core.Protocol;

/// <param name="Dir">S5-2: isteğe bağlı alt klasör ("a/b"); null = hedef klasörün kendisi. Doğrulaması host'ta (bad_name).</param>
internal sealed record FileOfferMessage(uint Id, string Name, ulong Size, string Sha256Hex, string? Dir = null);

internal readonly record struct FileOffsetMessage(uint Id, ulong Offset);

internal sealed record FileResultMessage(uint Id, bool Ok, string? Reason);

/// <summary>FILE_CHUNK. <see cref="Data"/> çerçeve yükünün bir dilimidir (kopyalanmaz).</summary>
internal readonly record struct FileChunkMessage(uint Id, ulong Offset, ReadOnlyMemory<byte> Data);

/// <summary>
/// S3-2 dosya aktarımı mesajları (docs/protocol.md §4.2). Decode* yöntemleri yükü düşman kabul eder:
/// biçim hatası <see cref="ProtocolException"/> fırlatır. Ad doğrulaması (güvenli dosya adı) burada değil,
/// <see cref="FileNameRules"/>'ta yapılır: kötü ad protokol ihlali değil, "bad_name" sonucudur.
/// </summary>
internal static class FileMessages
{
    // ── FILE_OFFER ───────────────────────────────────────────────────────────
    public static byte[] EncodeOffer(FileOfferMessage m) => JsonSerializer.SerializeToUtf8Bytes(new FileOfferDto
    {
        Id = m.Id, Name = m.Name, Size = m.Size, Sha256 = m.Sha256Hex, Dir = string.IsNullOrEmpty(m.Dir) ? null : m.Dir,
    }, CoreJsonContext.Default.FileOfferDto);

    public static FileOfferMessage DecodeOffer(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FileOfferDto);
        if (d.Id is not uint id || d.Name is not { } name || d.Size is not ulong size || d.Sha256 is not { } hash)
            throw new ProtocolException("FILE_OFFER alanları eksik.");
        if (!IsSha256Hex(hash))
            throw new ProtocolException("FILE_OFFER sha256 geçersiz.");
        return new FileOfferMessage(id, name, size, hash.ToLowerInvariant(), d.Dir);
    }

    // ── FILE_ACCEPT / FILE_ACK ───────────────────────────────────────────────
    public static byte[] EncodeOffset(FileOffsetMessage m) => JsonSerializer.SerializeToUtf8Bytes(new FileOffsetDto
    {
        Id = m.Id, Offset = m.Offset,
    }, CoreJsonContext.Default.FileOffsetDto);

    public static FileOffsetMessage DecodeOffset(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FileOffsetDto);
        if (d.Id is not uint id || d.Offset is not ulong offset)
            throw new ProtocolException("FILE_ACCEPT/FILE_ACK alanları eksik.");
        return new FileOffsetMessage(id, offset);
    }

    // ── FILE_RESULT ──────────────────────────────────────────────────────────
    public static byte[] EncodeResult(FileResultMessage m) => JsonSerializer.SerializeToUtf8Bytes(new FileResultDto
    {
        Id = m.Id, Ok = m.Ok, Reason = m.Ok ? null : m.Reason,
    }, CoreJsonContext.Default.FileResultDto);

    public static FileResultMessage DecodeResult(ReadOnlySpan<byte> p)
    {
        var d = CoreJsonContext.Parse(p, CoreJsonContext.Default.FileResultDto);
        if (d.Id is not uint id || d.Ok is not bool ok)
            throw new ProtocolException("FILE_RESULT alanları eksik.");
        return new FileResultMessage(id, ok, ok ? null : TextSanitizer.ReasonCode(d.Reason));
    }

    // ── FILE_CHUNK ───────────────────────────────────────────────────────────
    public static byte[] EncodeChunk(uint id, ulong offset, ReadOnlySpan<byte> data)
    {
        if (data.Length is < 1 or > ProtocolLimits.MaxFileChunkData)
            throw new ArgumentOutOfRangeException(nameof(data), "FILE_CHUNK verisi 1..64 KiB olmalı.");
        var b = new byte[ProtocolLimits.FileChunkHeaderBytes + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(b, id);
        BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(4), offset);
        data.CopyTo(b.AsSpan(ProtocolLimits.FileChunkHeaderBytes));
        return b;
    }

    public static FileChunkMessage DecodeChunk(ReadOnlyMemory<byte> p)
    {
        int len = p.Length - ProtocolLimits.FileChunkHeaderBytes;
        if (len is < 1 or > ProtocolLimits.MaxFileChunkData)
            throw new ProtocolException("FILE_CHUNK uzunluğu geçersiz.");
        var s = p.Span;
        return new FileChunkMessage(
            BinaryPrimitives.ReadUInt32BigEndian(s),
            BinaryPrimitives.ReadUInt64BigEndian(s[4..]),
            p[ProtocolLimits.FileChunkHeaderBytes..]);
    }

    // ── FILE_DONE / FILE_CANCEL: u32 id (Messages.EncodeU32/DecodeU32) ──────

    private static bool IsSha256Hex(string s)
    {
        if (s.Length != 64)
            return false;
        foreach (char c in s)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        return true;
    }
}
