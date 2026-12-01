using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Net;

/// <summary>
/// Relay'e tek bir TCP + dış TLS bağlantısı (docs/protocol.md §2). Relay sertifikası zincirle değil,
/// SPKI SHA-256 pini ile doğrulanır. Handshake satırları bayt bayt okunur: <c>paired</c> sonrasında aynı
/// akış ham bayt taşıdığı için satır sonunun ötesi asla okunmaz/tamponlanmaz.
/// </summary>
internal sealed class RelayConnection : IAsyncDisposable
{
    public const int MaxLineBytes = 4096;

    private readonly SslStream _ssl;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _lineBuf = new byte[MaxLineBytes];
    private int _detached;

    private RelayConnection(SslStream ssl, byte[] pin)
    {
        _ssl = ssl;
        PinRaw = pin;
    }

    /// <summary>Relay'in SPKI SHA-256 değeri (32 ham bayt).</summary>
    public byte[] PinRaw { get; }

    /// <summary>Pin hex'ini çözer (64 hex karakter).</summary>
    public static byte[] ParsePin(string pinHex)
    {
        if (pinHex is not { Length: 64 })
            throw new ArgumentException("Relay pini 64 hex karakter olmalı.", nameof(pinHex));
        try { return Convert.FromHexString(pinHex); }
        catch (FormatException) { throw new ArgumentException("Relay pini geçersiz hex.", nameof(pinHex)); }
    }

    /// <summary>TCP bağlantısı açar ve pinli dış TLS kurar. Pin uyuşmazsa <see cref="RelayException"/>("pin").</summary>
    public static async Task<RelayConnection> OpenAsync(RelayEndpoint ep, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ep);
        byte[] pin = ParsePin(ep.PinSpkiSha256Hex);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        SslStream? ssl = null;
        bool pinMismatch = false;
        try
        {
            try
            {
                await socket.ConnectAsync(ep.Host, ep.Port, ct).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                // Bağlantı reddedildi, ağ/sunucu erişilemez, DNS çözülemedi, işletim sistemi zaman aşımı…
                throw new RelayException(RelayErrorCodes.Unreachable, "Relay'e ulaşılamadı: " + ex.SocketErrorCode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Çağıranın zaman aşımı TCP kurulmadan doldu: bu "timeout" değil "unreachable" sayılır.
                throw new RelayConnectCanceledException(ct);
            }

            ssl = new SslStream(new NetworkStream(socket, ownsSocket: true), leaveInnerStreamOpen: false);
            var opts = new SslClientAuthenticationOptions
            {
                TargetHost = ep.Host,
                // Zincir/ad hataları yok sayılır (kendinden imzalı); tek ölçüt SPKI pini.
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null)
                        return false;
                    if (!CryptographicOperations.FixedTimeEquals(Spki.Sha256(cert), pin))
                    {
                        pinMismatch = true;
                        return false;
                    }
                    return true;
                },
            };
            TlsPolicy.Harden(opts);
            try
            {
                await ssl.AuthenticateAsClientAsync(opts, ct).ConfigureAwait(false);
            }
            catch (AuthenticationException) when (pinMismatch)
            {
                throw new RelayException("pin", "Relay sertifikası sabitlenmiş pinle eşleşmiyor.");
            }
            catch (AuthenticationException)
            {
                throw new RelayException("io", "Relay ile TLS kurulamadı.");
            }
            catch (IOException) when (!pinMismatch)
            {
                throw new RelayException("io", "Relay ile TLS kurulurken bağlantı koptu.");
            }

            var conn = new RelayConnection(ssl, pin);
            ssl = null;
            return conn;
        }
        catch
        {
            if (ssl is not null)
                await ssl.DisposeAsync().ConfigureAwait(false);
            else
                socket.Dispose();
            throw;
        }
    }

    public async Task WriteLineAsync(RelayLine line, CancellationToken ct)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(line, CoreJsonContext.Default.RelayLine);
        if (json.Length + 1 > MaxLineBytes)
            throw new InvalidOperationException("Relay satırı çok uzun.");
        var buf = new byte[json.Length + 1];
        json.CopyTo(buf, 0);
        buf[^1] = (byte)'\n';
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _ssl.WriteAsync(buf, ct).ConfigureAwait(false);
            await _ssl.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw new RelayException("io", "Relay bağlantısı koptu.");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Tek satır okur. <c>{"t":"error"}</c> satırı <see cref="RelayException"/>(code) olarak fırlatılır.
    /// Satır sonundan sonraki tek bir bayt bile okunmaz.
    /// </summary>
    public async Task<RelayLine> ReadLineAsync(CancellationToken ct)
    {
        int n = 0;
        while (true)
        {
            int r;
            try
            {
                r = await _ssl.ReadAsync(_lineBuf.AsMemory(n, 1), ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                throw new RelayException("io", "Relay bağlantısı koptu.");
            }
            if (r == 0)
                throw new RelayException("io", "Relay bağlantıyı kapattı.");
            if (_lineBuf[n] == (byte)'\n')
                break;
            if (++n >= MaxLineBytes)
                throw new RelayException("io", "Relay satırı çok uzun.");
        }

        RelayLine? line;
        try
        {
            line = JsonSerializer.Deserialize(_lineBuf.AsSpan(0, n), CoreJsonContext.Default.RelayLine);
        }
        catch (JsonException)
        {
            throw new RelayException("io", "Relay'den geçersiz satır.");
        }
        if (line?.T is null)
            throw new RelayException("io", "Relay'den geçersiz satır.");
        if (line.T == "error")
        {
            string code = TextSanitizer.ReasonCode(line.Code);
            throw new RelayException(code, "Relay hatası: " + code);
        }
        return line;
    }

    /// <summary>Ham akışın sahipliğini çağırana devreder (paired sonrası).</summary>
    public Stream Detach()
    {
        if (Interlocked.Exchange(ref _detached, 1) != 0)
            throw new InvalidOperationException("Akış zaten devredildi.");
        return _ssl;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _detached, 1) != 0)
            return;
        await _ssl.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>TCP bağlantısı kurulmadan iptal edildi (iptal türü korunur; zaman aşımında "unreachable" olur).</summary>
internal sealed class RelayConnectCanceledException(CancellationToken ct)
    : OperationCanceledException("Relay'e TCP bağlantısı kurulmadan iptal edildi.", ct);
