using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>Güvenlik denetimi (S1-4) regresyon testleri.</summary>
public sealed class SecurityTests
{
    // ── İç TLS: karşı tarafın sertifikası dışarıya istek yaptıramaz ─────────
    [Fact]
    public async Task Peer_certificate_aia_url_is_never_fetched_by_host()
    {
        await using var aia = new ConnectionProbe();
        using var host = SoftwareDeviceIdentity.CreateEphemeral();
        using var evilViewer = CertIdentity.WithAia(aia.Url);

        // Saldırgan kendi zincirini çevrimdışı kurar: ölçülen tek şey host'un davranışı.
        var (hostChannel, evil) = await HostVersusRawClientAsync(host, evilViewer);
        await hostChannel.Stream.DisposeAsync();
        await evil.DisposeAsync();

        await Task.Delay(500);
        Assert.Equal(0, aia.Connections);
    }

    [Fact]
    public async Task Peer_certificate_aia_url_is_never_fetched_by_viewer()
    {
        await using var aia = new ConnectionProbe();
        using var evilHost = CertIdentity.WithAia(aia.Url);
        using var viewer = SoftwareDeviceIdentity.CreateEphemeral();

        var (h, v) = await HandshakeAsync(evilHost, viewer, new MemoryKnownHosts());
        await h.Stream.DisposeAsync();
        await v.Stream.DisposeAsync();

        await Task.Delay(500);
        Assert.Equal(0, aia.Connections);
    }

    [Theory]
    [InlineData("brainpoolP256r1", true)]
    [InlineData("brainpoolP256r1", false)]
    [InlineData("secp256k1", true)]
    [InlineData("secp256k1", false)]
    public async Task Non_p256_peer_curve_is_rejected(string curve, bool asViewer)
    {
        CertIdentity odd;
        try { odd = CertIdentity.SelfSigned(ECCurve.CreateFromFriendlyName(curve)); }
        catch (Exception e) when (e is PlatformNotSupportedException or CryptographicException) { return; }
        using var _ = odd;
        using var normal = SoftwareDeviceIdentity.CreateEphemeral();
        var ex = await Record.ExceptionAsync(() => asViewer
            ? HandshakeAsync(normal, odd, new MemoryKnownHosts())
            : HandshakeAsync(odd, normal, new MemoryKnownHosts()));
        Assert.NotNull(ex);
    }

    [Fact]
    public async Task Relay_certificate_aia_url_is_never_fetched()
    {
        await using var aia = new ConnectionProbe();
        using var evilRelay = CertIdentity.WithAia(aia.Url);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            await using var ssl = new System.Net.Security.SslStream(c.GetStream(), false);
            await ssl.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions
            {
                ServerCertificateContext = System.Net.Security.SslStreamCertificateContext.Create(evilRelay.Certificate, null, offline: true),
            });
            _ = await ssl.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false); // istemci kapatana kadar
        });
        var ep = new RelayEndpoint("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, Hex.Lower(evilRelay.SpkiSha256));
        await using (var conn = await RelayConnection.OpenAsync(ep, CancellationToken.None)) { }
        try { await server.WaitAsync(TimeSpan.FromSeconds(5)); } catch (IOException) { }

        await Task.Delay(500);
        Assert.Equal(0, aia.Connections);
    }

    // ── Host: onaydan önce gelen girdi / pano / monitör seçimi yok sayılır ───
    [Fact]
    public async Task Input_clipboard_and_monitor_selection_before_consent_are_ignored()
    {
        var gate = new TaskCompletionSource<ConsentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await Harness.StartAsync(new FakeConsent((_, _) => gate.Task));
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        await Wait.UntilAsync(() => !((FakeConsent)h.Platform.Consent).Requests.IsEmpty, "consent asked");

        v.EnforceLocalPermissions = false; // kötü niyetli viewer: onay beklenirken her şeyi gönderir
        await v.SendKeyAsync(0x1E, false, false);
        await v.SendMouseAsync(new MouseInput(MouseKind.Down, MouseButton.Left, 1, 1, 0));
        await v.SendTextAsync("calc");
        await v.ReleaseAllAsync();
        await v.SendClipboardAsync("pre-consent");
        await v.SelectMonitorAsync(1);
        await Task.Delay(300); // host okuma döngüsü bunları onaydan önce işler

        gate.SetResult(new ConsentResult(true, new Permissions(true, true, true)));
        await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        v.EnforceLocalPermissions = true;
        await v.SendKeyAsync(0x2C, false, false); // sıradaki işaret: bundan öncekiler işlenmiş olmalı
        var ev = h.Platform.RecordingInput.Events;
        await Wait.UntilAsync(() => ev.Contains("key:44:False:False"), "marker key");
        Assert.Equal(["key:44:False:False"], ev.ToArray());
        Assert.Empty(h.Platform.FakeClipboard.Set);
        await Wait.UntilAsync(() => !rec.ScreenInfos.IsEmpty, "screen info");
        await Task.Delay(200);
        Assert.All(rec.ScreenInfos, s => Assert.Equal(0, s.Active));
    }

    // ── Onay penceresinde gösterilen ad ─────────────────────────────────────
    [Theory]
    [InlineData("Ali\u202E\u0130nab", "Ali\u0130nab")]          // sağdan sola geçersiz kılma
    [InlineData("A\u200Bl\u200Ci\u2060", "Ali")]                 // sıfır genişlikli karakterler
    [InlineData("\u3164\u3164", "?")]                            // görünmez Hangul dolgu
    [InlineData("\u2800Ali\u115F", "Ali")]                       // Braille boşluğu, Hangul dolgu
    [InlineData("Ali\u3000\u3000\u00A0   Veli", "Ali Veli")]      // boşluk dolgusu tek boşluğa iner
    [InlineData("Ali\n\rVeli\u2028", "AliVeli")]                // satır sonları
    [InlineData("\u0301\u0301Ali", "Ali")]                       // baştaki yetim aksanlar
    [InlineData("Ay\u015Fe \U0001F600", "Ay\u015Fe \U0001F600")]
    [InlineData("I\u0307stanbul", "I\u0307stanbul")]             // tek aksan korunur
    public void Display_name_strips_spoofing_characters(string input, string expected) =>
        Assert.Equal(expected, TextSanitizer.DisplayName(input));

    [Fact]
    public void Display_name_limits_stacked_marks_and_length()
    {
        string zalgo = "A" + new string('\u0336', 50) + "B";
        Assert.Equal("A\u0336\u0336B", TextSanitizer.DisplayName(zalgo));
        Assert.Equal(64, TextSanitizer.DisplayName(new string('x', 500)).Length);
        Assert.Equal("a b", TextSanitizer.DisplayName("a" + new string(' ', 200) + "b"));
    }

    // ── Viewer: kötü niyetli host'un JPEG "bombası" ─────────────────────────
    [Fact]
    public void Jpeg_header_reads_sof_after_other_segments()
    {
        byte[] app0 = [0xFF, 0xE0, 0x00, 0x04, 0xAA, 0xBB];
        byte[] jpeg = [.. RawEncoder.Header(64, 48)[..2], .. app0, .. RawEncoder.Header(64, 48)[2..], 0xFF, 0xD9];
        Assert.True(JpegHeader.TryReadFrameSize(jpeg, out int w, out int h));
        Assert.Equal((64, 48), (w, h));
    }

    [Fact]
    public void Jpeg_header_rejects_malformed_and_unsupported()
    {
        var good = RawEncoder.Header(10, 10);
        Assert.False(JpegHeader.TryReadFrameSize([], out _, out _));
        Assert.False(JpegHeader.TryReadFrameSize(good[..^1], out _, out _));          // kesik
        Assert.False(JpegHeader.TryReadFrameSize([0x89, 0x50, 0x4E, 0x47], out _, out _)); // PNG
        Assert.False(JpegHeader.TryReadFrameSize([0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x02], out _, out _)); // SOF'suz SOS
        var lossless = (byte[])good.Clone();
        lossless[3] = 0xC3;
        Assert.False(JpegHeader.TryReadFrameSize(lossless, out _, out _));
        var arithmetic = (byte[])good.Clone();
        arithmetic[3] = 0xC9;
        Assert.False(JpegHeader.TryReadFrameSize(arithmetic, out _, out _));
        var zeroHeight = RawEncoder.Header(10, 0);
        Assert.False(JpegHeader.TryReadFrameSize(zeroHeight, out _, out _));
        byte[] badLen = [0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xFF, 0x00];
        Assert.False(JpegHeader.TryReadFrameSize(badLen, out _, out _));
    }

    [Fact]
    public void Tiles_with_jpeg_size_different_from_rect_are_a_protocol_violation()
    {
        var rect = new PixelRect(0, 0, 64, 64);
        Messages.ValidateJpegTiles(new TileUpdate(1, 100, 100, [(rect, RawEncoder.Header(64, 64))]));
        // 64×64 karo içinde 60000×60000 bildiren başlık: kod çözücüye asla gitmemeli.
        Assert.Throws<ProtocolException>(() =>
            Messages.ValidateJpegTiles(new TileUpdate(1, 100, 100, [(rect, RawEncoder.Header(60000, 60000))])));
        Assert.Throws<ProtocolException>(() =>
            Messages.ValidateJpegTiles(new TileUpdate(1, 100, 100, [(rect, [1, 2, 3])])));
    }

    [Fact]
    public void Spki_check_accepts_only_exact_p256()
    {
        using var good = SoftwareDeviceIdentity.CreateEphemeral();
        Assert.NotNull(Spki.Sha256IfP256(good.Certificate));
        foreach (var name in new[] { "brainpoolP256r1", "secp256k1", "nistP384" })
        {
            CertIdentity odd;
            try { odd = CertIdentity.SelfSigned(ECCurve.CreateFromFriendlyName(name)); }
            catch (Exception e) when (e is PlatformNotSupportedException or CryptographicException) { continue; }
            using (odd)
                Assert.Null(Spki.Sha256IfP256(odd.Certificate));
        }
        using var rsa = RSA.Create(2048);
        using var rsaCert = new CertificateRequest("CN=rsa", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Null(Spki.Sha256IfP256(rsaCert));
    }

    [Fact]
    public async Task Host_rejects_non_p256_client_even_if_tls_would_negotiate()
    {
        using var host = SoftwareDeviceIdentity.CreateEphemeral();
        using var p384 = CertIdentity.SelfSigned(ECCurve.NamedCurves.nistP384);
        var ex = await Record.ExceptionAsync(() => HostVersusRawClientAsync(host, p384));
        Assert.NotNull(ex);
    }

    [Fact]
    public async Task Host_requires_a_client_certificate()
    {
        using var host = SoftwareDeviceIdentity.CreateEphemeral();
        var (hs, vs) = await TcpPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ht = SecureChannel.AuthenticateAsHostAsync(hs, host, SecureChannel.CreateServerContext(host), cts.Token);
        await using var anon = new System.Net.Security.SslStream(vs, false);
        var ct = anon.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
        {
            TargetHost = SecureChannel.TargetHost,
            RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null, // saldırgan rolü
        }, cts.Token);
        var ex = await Record.ExceptionAsync(() => ht);
        var rex = Assert.IsType<RelayException>(ex);
        Assert.Equal("tls", rex.Code);
        try { await ct; } catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException) { }
    }

    [Fact]
    public void Inner_and_outer_tls_options_are_hardened()
    {
        var client = new System.Net.Security.SslClientAuthenticationOptions();
        TlsPolicy.Harden(client);
        Assert.False(client.AllowRenegotiation);
        Assert.False(client.AllowTlsResume);
        Assert.True(client.CertificateChainPolicy!.DisableCertificateDownloads);
        Assert.Equal(X509RevocationMode.NoCheck, client.CertificateChainPolicy.RevocationMode);
        Assert.Equal(X509ChainTrustMode.CustomRootTrust, client.CertificateChainPolicy.TrustMode);

        var server = new System.Net.Security.SslServerAuthenticationOptions();
        TlsPolicy.Harden(server);
        Assert.False(server.AllowRenegotiation);
        Assert.False(server.AllowTlsResume);
        Assert.True(server.CertificateChainPolicy!.DisableCertificateDownloads);
    }

    /// <summary>Host = gerçek kod; viewer = ham SslStream (saldırgan), kendi zincirini çevrimdışı kurar.</summary>
    internal static async Task<(SecureChannelResult Host, Stream Evil)> HostVersusRawClientAsync(
        IDeviceIdentity host, IDeviceIdentity evilClient)
    {
        var (hs, vs) = await TcpPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ht = SecureChannel.AuthenticateAsHostAsync(hs, host, SecureChannel.CreateServerContext(host), cts.Token);
        var evil = new System.Net.Security.SslStream(vs, false);
        var ct = evil.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
        {
            TargetHost = SecureChannel.TargetHost,
            ClientCertificateContext = System.Net.Security.SslStreamCertificateContext.Create(evilClient.Certificate, null, offline: true),
            RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null, // saldırgan rolü: her sunucuyu kabul eder
        }, cts.Token);
        try
        {
            await Task.WhenAll(ht, ct);
        }
        catch
        {
            if (ht.IsCompletedSuccessfully) await ht.Result.Stream.DisposeAsync();
            await evil.DisposeAsync();
            await hs.DisposeAsync();
            throw;
        }
        return (ht.Result, evil);
    }

    internal static async Task<(SecureChannelResult Host, SecureChannelResult Viewer)> HandshakeAsync(
        IDeviceIdentity host, IDeviceIdentity viewer, IKnownHosts known, string targetId = "482913075")
    {
        var (hs, vs) = await TcpPair.CreateAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ctx = SecureChannel.CreateServerContext(host);
        var ht = SecureChannel.AuthenticateAsHostAsync(hs, host, ctx, cts.Token);
        var vt = SecureChannel.AuthenticateAsViewerAsync(vs, viewer, targetId, known, cts.Token);
        try
        {
            await Task.WhenAll(ht, vt);
        }
        catch
        {
            if (ht.IsCompletedSuccessfully) await ht.Result.Stream.DisposeAsync();
            if (vt.IsCompletedSuccessfully) await vt.Result.Stream.DisposeAsync();
            await hs.DisposeAsync();
            await vs.DisposeAsync();
            throw;
        }
        return (ht.Result, vt.Result);
    }
}

/// <summary>Bağlantı gelip gelmediğini sayan yerel TCP dinleyici.</summary>
internal sealed class ConnectionProbe : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Task _loop;
    private int _connections;

    public ConnectionProbe()
    {
        _listener.Start();
        _loop = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var c = await _listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref _connections);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        });
    }

    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/ca.cer";
    public int Connections => Volatile.Read(ref _connections);

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        await _loop;
    }
}

internal static class TcpPair
{
    public static async Task<(Stream A, Stream B)> CreateAsync()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var client = new TcpClient();
        var accept = l.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        var server = await accept;
        return (server.GetStream(), client.GetStream());
    }
}

/// <summary>Testler için istenen biçimde sertifika üreten kimlik (saldırgan rolü).</summary>
internal sealed class CertIdentity : IDeviceIdentity, IDisposable
{
    private readonly ECDsa _key;

    private CertIdentity(X509Certificate2 cert, ECDsa key)
    {
        Certificate = cert;
        _key = key;
        SubjectPublicKeyInfo = cert.PublicKey.ExportSubjectPublicKeyInfo();
        SpkiSha256 = SHA256.HashData(SubjectPublicKeyInfo);
    }

    public X509Certificate2 Certificate { get; }
    public byte[] SubjectPublicKeyInfo { get; }
    public byte[] SpkiSha256 { get; }
    public byte[] Sign(ReadOnlySpan<byte> data) =>
        _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    public void Dispose()
    {
        Certificate.Dispose();
        _key.Dispose();
    }

    /// <summary>Başka bir "CA" tarafından imzalanmış, AIA (caIssuers) uzantısı saldırganın URL'sini gösteren P-256 sertifikası.</summary>
    public static CertIdentity WithAia(string url)
    {
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caReq = new CertificateRequest("CN=Evil CA", caKey, HashAlgorithmName.SHA256);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var now = DateTimeOffset.UtcNow;
        using var ca = caReq.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=Leaf", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [url]));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var pub = req.Create(ca, now.AddDays(-1), now.AddMonths(6), [1, 2, 3, 4]);
        using var withKey = pub.CopyWithPrivateKey(key);
        // SChannel/OpenSSL ile kullanılabilir anahtar kümesi için PKCS#12 üzerinden yükle.
        var pfx = withKey.Export(X509ContentType.Pkcs12);
        var cert = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.DefaultKeySet);
        return new CertIdentity(cert, key);
    }

    /// <summary>Kendinden imzalı, verilen eğride sertifika.</summary>
    public static CertIdentity SelfSigned(ECCurve curve)
    {
        var key = ECDsa.Create(curve);
        var req = new CertificateRequest("CN=Odd", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var withKey = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var pfx = withKey.Export(X509ContentType.Pkcs12);
        var cert = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.DefaultKeySet);
        return new CertIdentity(cert, key);
    }
}
