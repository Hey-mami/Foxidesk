using System.Buffers;
using System.Buffers.Binary;

namespace FoxiDesk.Core.Protocol;

/// <summary>
/// <c>[u32 BE uzunluk][u8 tip][yük]</c> çerçeveleme. Tek okuyucu (çağıran garanti eder),
/// çok yazıcı (SemaphoreSlim ile sıraya konur).
/// </summary>
internal sealed class FrameStream : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _header = new byte[5];
    private volatile bool _writeBroken;
    private int _disposed;

    public FrameStream(Stream stream) => _stream = stream;

    public Stream Inner => _stream;

    /// <summary>Bir sonraki çerçeveyi okur. Çerçeve sınırında temiz EOF ise null döner.</summary>
    /// <exception cref="ProtocolException">Geçersiz uzunluk.</exception>
    /// <exception cref="EndOfStreamException">Çerçeve ortasında bağlantı kapandı.</exception>
    public async ValueTask<Frame?> ReadAsync(CancellationToken ct)
    {
        int got = await _stream.ReadAtLeastAsync(_header, _header.Length, throwOnEndOfStream: false, ct)
            .ConfigureAwait(false);
        if (got == 0)
            return null;
        if (got < _header.Length)
            throw new EndOfStreamException("Çerçeve başlığı yarım kaldı.");

        uint len = BinaryPrimitives.ReadUInt32BigEndian(_header);
        if (len < 1 || len > ProtocolLimits.MaxFrameLength)
            throw new ProtocolException("Geçersiz çerçeve uzunluğu.");
        var type = (MessageType)_header[4];
        var payload = len == 1 ? [] : new byte[len - 1];
        if (payload.Length > 0)
            await _stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return new Frame(type, payload);
    }

    /// <summary>Bir çerçeve yazar ve akışı boşaltır. Yarıda iptal edilen yazma akışı bozar: sonraki yazmalar reddedilir.</summary>
    public async ValueTask WriteAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (payload.Length > ProtocolLimits.MaxPayload)
            throw new ArgumentOutOfRangeException(nameof(payload), "Çerçeve 8 MiB sınırını aşıyor.");

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        byte[]? rented = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_writeBroken)
                throw new IOException("Yazma kanalı bozuk.");

            int total = 5 + payload.Length;
            rented = ArrayPool<byte>.Shared.Rent(total);
            BinaryPrimitives.WriteUInt32BigEndian(rented, (uint)(1 + payload.Length));
            rented[4] = (byte)type;
            payload.Span.CopyTo(rented.AsSpan(5));
            try
            {
                await _stream.WriteAsync(rented.AsMemory(0, total), ct).ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                _writeBroken = true;
                throw;
            }
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _writeBroken = true;
        await _stream.DisposeAsync().ConfigureAwait(false);
        // _writeLock bilerek dispose edilmez: bekleyen bir WaitAsync ObjectDisposedException yerine
        // kendi hatasını alsın.
    }
}
