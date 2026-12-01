using System.Buffers;
using System.Buffers.Binary;
using System.Net.Security;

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
    /// <summary>Kilidi bekleyen normal öncelikli yazıcı sayısı (düşük öncelikli yazıcılar bunlara yol verir).</summary>
    private int _normalWaiting;
    private int _disposed;

    public FrameStream(Stream stream) => _stream = stream;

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
    public ValueTask WriteAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct) =>
        WriteAsync(type, payload, ct, ct);

    /// <summary>
    /// Bir çerçeve yazar. <paramref name="startCt"/> yalnızca yazma başlamadan önce (sıra beklerken) dikkate alınır:
    /// iptal edilirse çerçeve hiç yazılmaz ve akış sağlam kalır. Başlamış bir yazmayı yalnızca
    /// <paramref name="ioCt"/> keser (yazma zaman aşımı / bağlantının kapanması); bu durumda akış bozulur.
    /// Böylece oturumun iptali yarım bir TLS kaydı bırakıp ardından gelecek CLOSE'u engellemez.
    /// </summary>
    public ValueTask WriteAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken startCt, CancellationToken ioCt) =>
        WriteCoreAsync(type, payload, lowPriority: false, startCt, ioCt);

    /// <summary>
    /// Düşük öncelikli yazma (S3-2 FILE_CHUNK): kilidi aldığında bekleyen normal bir yazıcı (girdi, ACK, PING, TILES…)
    /// varsa kilidi bırakıp sıranın arkasına geçer. Böylece toplu veri etkileşimli mesajları geciktirmez.
    /// </summary>
    public ValueTask WriteLowPriorityAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken startCt, CancellationToken ioCt) =>
        WriteCoreAsync(type, payload, lowPriority: true, startCt, ioCt);

    private async ValueTask WriteCoreAsync(MessageType type, ReadOnlyMemory<byte> payload, bool lowPriority, CancellationToken startCt,
        CancellationToken ioCt)
    {
        if (payload.Length > ProtocolLimits.MaxPayload)
            throw new ArgumentOutOfRangeException(nameof(payload), "Çerçeve 8 MiB sınırını aşıyor.");

        if (lowPriority)
        {
            while (true)
            {
                await WaitWriteLockAsync(startCt, ioCt).ConfigureAwait(false);
                if (Volatile.Read(ref _normalWaiting) == 0)
                    break;
                _writeLock.Release(); // bekleyen normal yazıcıya devret
                await Task.Yield();
            }
        }
        else
        {
            Interlocked.Increment(ref _normalWaiting);
            try { await WaitWriteLockAsync(startCt, ioCt).ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref _normalWaiting); }
        }
        byte[]? rented = null;
        try
        {
            startCt.ThrowIfCancellationRequested();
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
                await _stream.WriteAsync(rented.AsMemory(0, total), ioCt).ConfigureAwait(false);
                await _stream.FlushAsync(ioCt).ConfigureAwait(false);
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

    /// <summary>
    /// Yazma yönünü kapatır (TLS close_notify). Yazma kilidi altında çalışır: süren bir çerçeve yazmasıyla
    /// karışmaz. Sonraki yazmalar reddedilir.
    /// </summary>
    public async ValueTask ShutdownWriteAsync(CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed != 0 || _writeBroken)
                return;
            _writeBroken = true;
            if (_stream is SslStream ssl)
                await ssl.ShutdownAsync().WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async ValueTask WaitWriteLockAsync(CancellationToken a, CancellationToken b)
    {
        if (!b.CanBeCanceled || a == b)
        {
            await _writeLock.WaitAsync(a).ConfigureAwait(false);
            return;
        }
        using var both = CancellationTokenSource.CreateLinkedTokenSource(a, b);
        await _writeLock.WaitAsync(both.Token).ConfigureAwait(false);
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
