using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FoxiDesk.Core;
using FoxiDesk.Core.Update;

namespace FoxiDesk.Tests;

/// <summary>S3-3: imzalı güncelleme manifest'i. Anahtarlar test anında üretilir (geliştirme anahtarı kullanılmaz).</summary>
public sealed class UpdateTests : IDisposable
{
    private const string Base = "https://updates.example.test/fd/";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fd-upd-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeHttp _http = new();
    private readonly MemoryState _state = new();

    public UpdateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _key.Dispose();
        _http.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    // ───────────── yardımcılar ─────────────

    private static string Manifest(string version = "0.2.0", string? minVersion = "0.1.0", string channel = "stable",
        string? product = null, string url = "https://dl.example.test/FoxiDesk.App.exe", long size = 3,
        string sha = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
    {
        var min = minVersion is null ? "" : $"\"minVersion\":\"{minVersion}\",";
        return $"{{\"schema\":1,\"product\":{JsonSerializer.Serialize(product ?? Brand.ProductName)},\"channel\":\"{channel}\"," +
               $"\"version\":\"{version}\",{min}\"released\":\"2026-12-01T10:00:00Z\",\"notes\":\"Yenilikler\\nsatır 2\"," +
               $"\"files\":[{{\"name\":\"FoxiDesk.App.exe\",\"url\":\"{url}\",\"size\":{size},\"sha256\":\"{sha}\"}}]}}";
    }

    private static string KeyIdOf(ECDsa k) => UpdateChecker.KeyId(k.ExportSubjectPublicKeyInfo());

    private static byte[] Sig(ECDsa k, byte[] data, string? keyId = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["keyId"] = keyId ?? KeyIdOf(k),
            ["sig"] = Convert.ToBase64String(k.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)),
        });

    private void Publish(string manifest, string channel = "stable", ECDsa? signer = null)
    {
        var raw = Encoding.UTF8.GetBytes(manifest);
        _http.Set($"{Base}{channel}/manifest.json", raw);
        _http.Set($"{Base}{channel}/manifest.json.sig", Sig(signer ?? _key, raw));
    }

    private UpdateChecker Checker(string current = "0.1.0", string channel = "stable", string baseUrl = Base,
        IReadOnlyList<string>? keys = null, bool allowHttp = false) =>
        new(_http.Client, new UpdateCheckerOptions
        {
            BaseUri = new Uri(baseUrl),
            Channel = channel,
            CurrentVersion = SemVer.Parse(current),
            TrustedKeys = keys ?? [Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())],
            AllowHttpForTesting = allowHttp,
        }, _state);

    private async Task<string> Rejected(UpdateChecker c)
    {
        var e = await Assert.ThrowsAsync<UpdateException>(() => c.CheckAsync(CancellationToken.None));
        return e.Code;
    }

    // ───────────── manifest + imza ─────────────

    [Fact]
    public async Task Valid_manifest_is_accepted()
    {
        Publish(Manifest());
        var r = await Checker().CheckAsync(CancellationToken.None);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, r.Status);
        Assert.False(r.Mandatory);
        Assert.Equal("0.2.0", r.Manifest.Version.ToString());
        Assert.Equal("Yenilikler\nsatır 2", r.Manifest.Notes);
        var f = Assert.Single(r.Manifest.Files);
        Assert.Equal("FoxiDesk.App.exe", f.Name);
        Assert.Equal(3, f.Size);
        Assert.Equal("0.2.0", _state.GetHighestSeen("stable"));
    }

    [Fact]
    public async Task Tampered_byte_is_rejected()
    {
        var raw = Encoding.UTF8.GetBytes(Manifest());
        var sig = Sig(_key, raw);
        for (var i = 0; i < raw.Length; i += 7)
        {
            var t = (byte[])raw.Clone();
            t[i] ^= 0x01;
            _http.Set($"{Base}stable/manifest.json", t);
            _http.Set($"{Base}stable/manifest.json.sig", sig);
            Assert.Equal(UpdateErrorCodes.BadSignature, await Rejected(Checker()));
        }
        Assert.Null(_state.GetHighestSeen("stable"));
    }

    [Fact]
    public async Task Unknown_key_is_rejected()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Publish(Manifest(), signer: other);
        Assert.Equal(UpdateErrorCodes.UnknownKey, await Rejected(Checker()));

        // Başka anahtarla atılıp güvenilen keyId'yle etiketlenmiş imza da geçmez.
        var raw = Encoding.UTF8.GetBytes(Manifest());
        _http.Set($"{Base}stable/manifest.json.sig", Sig(other, raw, KeyIdOf(_key)));
        Assert.Equal(UpdateErrorCodes.BadSignature, await Rejected(Checker()));
    }

    [Fact]
    public async Task Key_rotation_accepts_any_listed_key()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Publish(Manifest(), signer: next);
        var keys = new[] { _key, next }.Select(k => Convert.ToBase64String(k.ExportSubjectPublicKeyInfo())).ToArray();
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, (await Checker(keys: keys).CheckAsync(CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Wrong_curve_and_garbage_signatures_are_rejected()
    {
        // Güvenilen listede P-384 anahtar olsa bile kabul edilmez.
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Publish(Manifest(), signer: p384);
        Assert.Equal(UpdateErrorCodes.UnknownKey,
            await Rejected(Checker(keys: [Convert.ToBase64String(p384.ExportSubjectPublicKeyInfo())])));

        var id = KeyIdOf(_key);
        string[] garbage =
        [
            "not json",
            "{}",
            $"{{\"keyId\":\"{id}\"}}",
            $"{{\"keyId\":\"{id}\",\"sig\":\"!!!\"}}",
            $"{{\"keyId\":\"{id}\",\"sig\":\"AAAA\"}}",
            $"{{\"keyId\":\"{id}\",\"sig\":\"{Convert.ToBase64String(new byte[64])}\"}}",
            $"{{\"keyId\":\"{id}\",\"sig\":\"{Convert.ToBase64String(new byte[500])}\"}}",
        ];
        Publish(Manifest());
        foreach (var g in garbage)
        {
            _http.Set($"{Base}stable/manifest.json.sig", Encoding.UTF8.GetBytes(g));
            Assert.Equal(UpdateErrorCodes.BadSignature, await Rejected(Checker()));
        }
    }

    [Fact]
    public async Task Oversize_manifest_and_signature_are_rejected()
    {
        var big = Manifest().Replace("\"notes\":\"", "\"notes\":\"" + new string('x', UpdateChecker.MaxManifestBytes), StringComparison.Ordinal);
        Publish(big);
        Assert.Equal(UpdateErrorCodes.TooLarge, await Rejected(Checker()));
        _http.ChunkedOnly = true; // Content-Length olmadan da akış sınırı uygulanır
        Assert.Equal(UpdateErrorCodes.TooLarge, await Rejected(Checker()));
        _http.ChunkedOnly = false;

        Publish(Manifest());
        _http.Set($"{Base}stable/manifest.json.sig", new byte[UpdateChecker.MaxSignatureBytes + 1]);
        Assert.Equal(UpdateErrorCodes.TooLarge, await Rejected(Checker()));
    }

    [Fact]
    public async Task Http_urls_are_rejected()
    {
        var e = Assert.Throws<UpdateException>(() => Checker(baseUrl: "http://updates.example.test/fd/"));
        Assert.Equal(UpdateErrorCodes.Insecure, e.Code);

        // Manifest içindeki dosya adresi de https olmalı (imza geçerli olsa bile).
        Publish(Manifest(url: "http://dl.example.test/FoxiDesk.App.exe"));
        Assert.Equal(UpdateErrorCodes.BadManifest, await Rejected(Checker()));

        // https → http yönlendirmesi.
        Publish(Manifest());
        _http.RedirectTo = new Uri("http://evil.example.test/manifest.json");
        Assert.Equal(UpdateErrorCodes.Insecure, await Rejected(Checker()));
    }

    [Fact]
    public async Task Product_and_channel_mismatch_are_rejected()
    {
        Publish(Manifest(product: "OtherDesk"));
        Assert.Equal(UpdateErrorCodes.Product, await Rejected(Checker()));

        // Beta manifest'i stable yoluna konmuş.
        Publish(Manifest(channel: "beta"));
        Assert.Equal(UpdateErrorCodes.Channel, await Rejected(Checker()));

        Publish(Manifest(channel: "beta", version: "0.3.0-beta.1"), channel: "beta");
        var r = await Checker(channel: "beta").CheckAsync(CancellationToken.None);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, r.Status);
    }

    [Fact]
    public async Task Malformed_manifest_fields_are_rejected()
    {
        string[] bad =
        [
            Manifest(version: "v0.2"),
            Manifest(minVersion: "0.3.0"), // minVersion > version
            Manifest(sha: "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"),
            Manifest(size: 0),
            Manifest().Replace("FoxiDesk.App.exe\"", "..\\\\evil.exe\"", StringComparison.Ordinal),
            Manifest().Replace("\"schema\":1", "\"schema\":2", StringComparison.Ordinal),
            Manifest().Replace("\"files\":[", "\"files\":[null,", StringComparison.Ordinal),
            "[]",
        ];
        foreach (var m in bad)
        {
            Publish(m);
            Assert.Equal(UpdateErrorCodes.BadManifest, await Rejected(Checker()));
        }
    }

    // ───────────── sürüm kararları ─────────────

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.3.0")]
    [InlineData("1.0.0")]
    public async Task Older_or_equal_version_is_not_offered(string current)
    {
        Publish(Manifest(version: "0.2.0"));
        var r = await Checker(current: current).CheckAsync(CancellationToken.None);
        Assert.Equal(UpdateCheckStatus.UpToDate, r.Status);
    }

    [Fact]
    public async Task Replayed_older_manifest_after_newer_is_ignored()
    {
        var oldRaw = Encoding.UTF8.GetBytes(Manifest(version: "0.2.0"));
        var oldSig = Sig(_key, oldRaw);

        Publish(Manifest(version: "0.3.0"));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, (await Checker().CheckAsync(CancellationToken.None)).Status);
        Assert.Equal("0.3.0", _state.GetHighestSeen("stable"));

        // Saldırgan (ya da bayat bir ayna) eski ama geçerli imzalı manifest'i sunuyor.
        _http.Set($"{Base}stable/manifest.json", oldRaw);
        _http.Set($"{Base}stable/manifest.json.sig", oldSig);
        var r = await Checker().CheckAsync(CancellationToken.None);
        Assert.Equal(UpdateCheckStatus.ReplayIgnored, r.Status);
        Assert.Equal("0.3.0", _state.GetHighestSeen("stable"));

        // Aynı (en yüksek) manifest'in tekrar gelmesi normaldir.
        Publish(Manifest(version: "0.3.0"));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, (await Checker().CheckAsync(CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Replay_state_persists_in_file_store()
    {
        var path = Path.Combine(_dir, "update-state.json");
        var store = new FileUpdateStateStore(path);
        Assert.Null(store.GetHighestSeen("stable"));
        store.SetHighestSeen("stable", "0.3.0");
        store.SetHighestSeen("beta", "0.4.0-beta.1");
        var again = new FileUpdateStateStore(path);
        Assert.Equal("0.3.0", again.GetHighestSeen("stable"));
        Assert.Equal("0.4.0-beta.1", again.GetHighestSeen("beta"));

        File.WriteAllText(path, "{bozuk");
        Assert.Null(new FileUpdateStateStore(path).GetHighestSeen("stable"));
    }

    [Theory]
    [InlineData("0.1.0", "0.2.0", true)]
    [InlineData("0.2.0-beta.1", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.2.5", "0.2.0", false)]
    public async Task MinVersion_marks_update_mandatory(string current, string min, bool mandatory)
    {
        Publish(Manifest(version: "0.3.0", minVersion: min));
        var r = await Checker(current: current).CheckAsync(CancellationToken.None);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, r.Status);
        Assert.Equal(mandatory, r.Mandatory);
    }

    [Fact]
    public async Task Missing_minVersion_is_not_mandatory()
    {
        Publish(Manifest(minVersion: null));
        var r = await Checker().CheckAsync(CancellationToken.None);
        Assert.False(r.Mandatory);
        Assert.Null(r.Manifest.MinVersion);
    }

    // ───────────── SemVer ─────────────

    [Theory]
    [InlineData("1.0.0", "2.0.0", -1)]
    [InlineData("2.0.0", "2.1.0", -1)]
    [InlineData("2.1.0", "2.1.1", -1)]
    [InlineData("1.9.0", "1.10.0", -1)]
    [InlineData("1.0.0-alpha", "1.0.0", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-alpha.beta", "1.0.0-beta", -1)]
    [InlineData("1.0.0-beta", "1.0.0-beta.2", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11", -1)]
    [InlineData("1.0.0-beta.11", "1.0.0-rc.1", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("1.0.0-2", "1.0.0-10", -1)]
    [InlineData("1.0.0-99999999999999999999", "1.0.0-100000000000000000000", -1)]
    [InlineData("1.0.0-Z", "1.0.0-a", -1)]
    [InlineData("1.0.0+build.1", "1.0.0+build.2", 0)]
    [InlineData("1.0.0-rc.1+x", "1.0.0-rc.1", 0)]
    [InlineData("0.2.0", "0.2.0", 0)]
    public void SemVer_compare(string a, string b, int expected)
    {
        var va = SemVer.Parse(a);
        var vb = SemVer.Parse(b);
        Assert.Equal(expected, Math.Sign(va.CompareTo(vb)));
        Assert.Equal(-expected, Math.Sign(vb.CompareTo(va)));
        Assert.Equal(expected == 0, va == vb);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.0")]
    [InlineData("1.0.0.0")]
    [InlineData("v1.0.0")]
    [InlineData("01.0.0")]
    [InlineData("1.00.0")]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0-01")]
    [InlineData("1.0.0-a..b")]
    [InlineData("1.0.0+")]
    [InlineData("1.0.0-a_b")]
    [InlineData(" 1.0.0")]
    [InlineData("1.0.0 ")]
    [InlineData("-1.0.0")]
    [InlineData("1234567890.0.0")]
    public void SemVer_rejects_invalid(string s) => Assert.False(SemVer.TryParse(s, out _));

    [Fact]
    public void SemVer_accepts_build_metadata_and_formats()
    {
        Assert.True(SemVer.TryParse("0.2.0-beta.1+abc.0123", out var v));
        Assert.Equal("0.2.0-beta.1", v.ToString());
        Assert.Equal("abc.0123", v.Build);
        Assert.True(v.IsPrerelease);
        Assert.True(SemVer.TryParse("1.0.0-0a", out _));
    }

    // ───────────── indirme ─────────────

    private static UpdateFile FileFor(byte[] content, long? size = null, string? sha = null) =>
        new("FoxiDesk.App.exe", new Uri("https://dl.example.test/FoxiDesk.App.exe"), size ?? content.Length,
            sha ?? Convert.ToHexStringLower(SHA256.HashData(content)));

    [Fact]
    public async Task Download_verifies_hash_and_size()
    {
        var content = RandomNumberGenerator.GetBytes(200_000);
        _http.Set("https://dl.example.test/FoxiDesk.App.exe", content);
        var dest = Path.Combine(_dir, "ok.exe");
        await Checker().DownloadAsync(FileFor(content), dest, CancellationToken.None);
        Assert.Equal(content, File.ReadAllBytes(dest));
        Assert.False(File.Exists(dest + ".partial"));
    }

    [Fact]
    public async Task Download_hash_mismatch_deletes_file()
    {
        var content = RandomNumberGenerator.GetBytes(10_000);
        _http.Set("https://dl.example.test/FoxiDesk.App.exe", content);
        var dest = Path.Combine(_dir, "bad.exe");
        var e = await Assert.ThrowsAsync<UpdateException>(() =>
            Checker().DownloadAsync(FileFor(content, sha: new string('0', 64)), dest, CancellationToken.None));
        Assert.Equal(UpdateErrorCodes.HashMismatch, e.Code);
        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".partial"));
    }

    [Fact]
    public async Task Download_is_capped_at_manifest_size()
    {
        var content = RandomNumberGenerator.GetBytes(300_000);
        _http.Set("https://dl.example.test/FoxiDesk.App.exe", content);
        var dest = Path.Combine(_dir, "big.exe");

        foreach (var chunked in new[] { false, true })
        {
            _http.ChunkedOnly = chunked;
            _http.BytesServed = 0;
            // Manifest 1000 bayt diyor, sunucu 300 KB gönderiyor: sınırda durulur, dosya silinir.
            var e = await Assert.ThrowsAsync<UpdateException>(() =>
                Checker().DownloadAsync(FileFor(content, size: 1000), dest, CancellationToken.None));
            Assert.Equal(UpdateErrorCodes.SizeMismatch, e.Code);
            Assert.False(File.Exists(dest));
            Assert.False(File.Exists(dest + ".partial"));
            if (chunked) Assert.True(_http.BytesServed < 200_000, $"sınırdan sonra okunmaya devam edildi: {_http.BytesServed}");
        }

        // Eksik gelen dosya da reddedilir.
        _http.ChunkedOnly = true;
        var short_ = await Assert.ThrowsAsync<UpdateException>(() =>
            Checker().DownloadAsync(FileFor(content, size: content.Length + 1), dest, CancellationToken.None));
        Assert.Equal(UpdateErrorCodes.SizeMismatch, short_.Code);
        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task Download_rejects_http_url()
    {
        var f = new UpdateFile("a.exe", new Uri("http://dl.example.test/a.exe"), 3, new string('0', 64));
        var e = await Assert.ThrowsAsync<UpdateException>(() => Checker().DownloadAsync(f, Path.Combine(_dir, "a.exe"), CancellationToken.None));
        Assert.Equal(UpdateErrorCodes.Insecure, e.Code);
    }

    [Fact]
    public void Embedded_keys_are_p256_spki()
    {
        Assert.NotEmpty(UpdateKeys.Trusted);
        foreach (var b64 in UpdateKeys.Trusted)
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(b64), out _);
            Assert.Equal("1.2.840.10045.3.1.7", ec.ExportParameters(false).Curve.Oid.Value);
        }
    }

    // ───────────── sahte HTTP ─────────────

    private sealed class MemoryState : IUpdateStateStore
    {
        private readonly Dictionary<string, string> _d = [];
        public string? GetHighestSeen(string channel) => _d.GetValueOrDefault(channel);
        public void SetHighestSeen(string channel, string version) => _d[channel] = version;
    }

    private sealed class FakeHttp : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _routes = new(StringComparer.Ordinal);
        public HttpClient Client { get; }
        public bool ChunkedOnly { get; set; }
        public Uri? RedirectTo { get; set; }
        public long BytesServed;

        public FakeHttp() => Client = new HttpClient(this, disposeHandler: false);

        public void Set(string url, byte[] body) => _routes[url] = body;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (RedirectTo is { } to)
                request.RequestUri = to; // gerçek yönlendirmeden sonra RequestMessage.RequestUri son adresi gösterir
            var resp = _routes.TryGetValue(request.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = ChunkedOnly ? new ChunkedContent(body, this) : new ByteArrayContent(body),
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            resp.RequestMessage = request;
            return Task.FromResult(resp);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Client.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Content-Length bildirmeyen, 4 KB'lık parçalarla akan içerik.</summary>
    private sealed class ChunkedContent(byte[] body, FakeHttp owner) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (var i = 0; i < body.Length; i += 4096)
            {
                var n = Math.Min(4096, body.Length - i);
                await stream.WriteAsync(body.AsMemory(i, n));
                Interlocked.Add(ref owner.BytesServed, n);
            }
        }

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new TrickleStream(body, owner));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class TrickleStream(byte[] body, FakeHttp owner) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(count, 4096), body.Length - _pos);
            Array.Copy(body, _pos, buffer, offset, n);
            _pos += n;
            Interlocked.Add(ref owner.BytesServed, n);
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
