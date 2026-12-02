using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Core.Service;
using FoxiDesk.Core.Session;
using FoxiDesk.Tests.TestSupport;

namespace FoxiDesk.Tests;

/// <summary>S4-2: katılımsız erişim mantığı (PBKDF2, iki koşul, kilitleme, kalıcılık) ve protokol (0x50/0x51, caps).</summary>
public sealed class UnattendedTests : IDisposable
{
    private const string Password = "dogru-sifre-123";
    private readonly string _dir = Directory.CreateTempSubdirectory("foxiua").FullName;
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));

    static UnattendedTests() => TestIterations.Use();

    private string ConfigPath => Path.Combine(_dir, "service.json");

    private ServiceConfigStore Store() => new(ConfigPath);

    /// <summary>Katılımsız erişim açık, şifre ayarlı, <paramref name="allowed"/> izin listesinde.</summary>
    private UnattendedAccess Enabled(byte[]? allowed = null, bool enabled = true)
    {
        var store = Store();
        store.Update(c =>
        {
            c.Unattended.Enabled = enabled;
            c.Unattended.Password = UnattendedAccess.HashPassword(Password, TestIterations.Count);
            if (allowed is not null)
                UnattendedAccess.AddAllowed(c, Hex.Lower(allowed), "Teknisyen", _time.GetUtcNow());
        });
        return new UnattendedAccess(store, _time);
    }

    private static byte[] Spki(byte seed) => SHA256.HashData([seed]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // ── Şifre özeti ──────────────────────────────────────────────────────────
    [Fact]
    public void Production_hash_is_pbkdf2_sha256_600k_with_16_byte_salt()
    {
        var r = UnattendedAccess.HashPassword(Password);
        Assert.Equal("pbkdf2-sha256", r.Algorithm);
        Assert.Equal(600_000, r.Iterations);
        Assert.Equal(600_000, UnattendedAccess.Iterations);
        var salt = Convert.FromBase64String(r.Salt);
        var hash = Convert.FromBase64String(r.Hash);
        Assert.Equal(16, salt.Length);
        Assert.Equal(32, hash.Length);
        // Bağımsız hesap: aynı parametrelerle standart PBKDF2.
        var expected = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Password), salt, 600_000, HashAlgorithmName.SHA256, 32);
        Assert.Equal(expected, hash);
        // Her özet farklı salt kullanır.
        Assert.NotEqual(r.Salt, UnattendedAccess.HashPassword(Password).Salt);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("kisa-sifre1", false)]       // 11 karakter
    [InlineData("on-iki-karak", true)]       // 12 karakter
    [InlineData(" bosluklu-sifre", false)]
    [InlineData("bosluklu-sifre ", false)]
    public void New_password_rules(string pw, bool ok)
    {
        Assert.Equal(ok, UnattendedAccess.ValidateNewPassword(pw) is null);
        if (!ok)
            Assert.Throws<ArgumentException>(() => UnattendedAccess.HashPassword(pw));
    }

    [Fact]
    public void Password_longer_than_256_is_rejected() =>
        Assert.NotNull(UnattendedAccess.ValidateNewPassword(new string('x', 257)));

    [Fact]
    public void Config_never_contains_the_password()
    {
        Enabled(Spki(1));
        string json = File.ReadAllText(ConfigPath);
        Assert.DoesNotContain(Password, json, StringComparison.Ordinal);
        Assert.Contains("pbkdf2-sha256", json, StringComparison.Ordinal);
    }

    // ── Varsayılan kapalı / iki koşul ───────────────────────────────────────
    [Fact]
    public void Default_config_is_disabled()
    {
        var c = new ServiceConfig();
        Assert.False(c.Unattended.Enabled);
        Assert.Null(c.Unattended.Password);
        Assert.Empty(c.Unattended.AllowedDevices);
        var ua = new UnattendedAccess(Store(), _time);
        Assert.Equal(UnattendedOutcome.Disabled, ua.Authenticate(Spki(1), Password).Outcome);
    }

    [Fact]
    public void Enabled_without_password_is_disabled()
    {
        var store = Store();
        store.Update(c => c.Unattended.Enabled = true);
        store.Update(c => UnattendedAccess.AddAllowed(c, Hex.Lower(Spki(1)), "x", _time.GetUtcNow()));
        var ua = new UnattendedAccess(store, _time);
        Assert.Equal(UnattendedOutcome.Disabled, ua.Authenticate(Spki(1), Password).Outcome);
    }

    [Fact]
    public void Password_set_but_switched_off_is_disabled()
    {
        var ua = Enabled(Spki(1), enabled: false);
        Assert.Equal(UnattendedOutcome.Disabled, ua.Authenticate(Spki(1), Password).Outcome);
        Assert.Equal(0, Store().Read().Unattended.Lockout.Failures); // kapalıyken deneme sayılmaz
    }

    [Fact]
    public void Both_factors_are_required()
    {
        var ua = Enabled(Spki(1));
        var ok = ua.Authenticate(Spki(1), Password);
        Assert.Equal(UnattendedOutcome.Granted, ok.Outcome);
        Assert.Equal(new Permissions(true, true, true, false), ok.Permissions);

        var wrongPw = ua.Authenticate(Spki(1), "yanlis-sifre-123");
        Assert.Equal(UnattendedOutcome.Denied, wrongPw.Outcome);
        Assert.Equal(Permissions.None, wrongPw.Permissions);
        Assert.Equal("bad_password", wrongPw.Detail);

        var notAllowed = ua.Authenticate(Spki(2), Password);
        Assert.Equal(UnattendedOutcome.Denied, notAllowed.Outcome);
        Assert.Equal("device_not_allowed", notAllowed.Detail);
        Assert.DoesNotContain(Password, notAllowed.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrong_length_spki_is_denied()
    {
        var ua = Enabled(Spki(1));
        Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(1)[..16], Password).Outcome);
    }

    [Fact]
    public void Password_comparison_is_exact()
    {
        var ua = Enabled(Spki(1));
        Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(1), Password.ToUpperInvariant()).Outcome);
        Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(1), Password + " ").Outcome);
        Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(1), "\uD800lone-surrogate").Outcome);
    }

    // ── Kilitleme ────────────────────────────────────────────────────────────
    [Fact]
    public void Three_free_attempts_then_exponential_backoff()
    {
        var ua = Enabled(Spki(1));
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(1), "yanlis-sifre-000").Outcome);
            _time.Advance(TimeSpan.FromMilliseconds(10));
        }
        // 3 yanlıştan sonra 1 sn bekleme: doğru şifre bile denetlenmez.
        var held = ua.Authenticate(Spki(1), Password);
        Assert.Equal(UnattendedOutcome.LockedOut, held.Outcome);
        Assert.Equal(3, Store().Read().Unattended.Lockout.Failures); // bekleme sırasında deneme sayılmaz

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(1), "yanlis-sifre-000").Outcome); // 4. yanlış → 2 sn
        _time.Advance(TimeSpan.FromSeconds(1.5));
        Assert.Equal(UnattendedOutcome.LockedOut, ua.Authenticate(Spki(1), Password).Outcome);
        _time.Advance(TimeSpan.FromSeconds(0.6));
        Assert.Equal(UnattendedOutcome.Granted, ua.Authenticate(Spki(1), Password).Outcome);
        Assert.Equal(0, Store().Read().Unattended.Lockout.Failures); // başarı sayacı sıfırlar
    }

    [Fact]
    public void Ten_failures_lock_for_one_hour_and_survive_restart()
    {
        var ua = Enabled(Spki(1));
        for (int i = 0; i < 10; i++)
        {
            var lk = Store().Read().Unattended.Lockout;
            _time.Advance(UnattendedAccess.RetryAfter(lk, _time.GetUtcNow()));
            Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(1), "yanlis-sifre-000").Outcome);
        }
        var state = Store().Read().Unattended.Lockout;
        Assert.Equal(10, state.Failures);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromHours(1), state.LockedUntil);

        // Servis yeniden başladı: yeni nesne aynı dosyayı okur; kilit sürer.
        var restarted = new UnattendedAccess(Store(), _time);
        _time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(UnattendedOutcome.LockedOut, restarted.Authenticate(Spki(1), Password).Outcome);
        _time.Advance(TimeSpan.FromMinutes(1.1));
        Assert.Equal(UnattendedOutcome.Granted, restarted.Authenticate(Spki(1), Password).Outcome);
        Assert.Null(Store().Read().Unattended.Lockout.LockedUntil);
    }

    [Fact]
    public void Device_not_on_allowlist_cannot_lock_out_the_owner()
    {
        // S4-4: yabancı cihaz (doğru şifreyi bilse bile) ortak sayacı artırmaz; sahibin cihazı etkilenmez.
        var ua = Enabled(Spki(1));
        byte[] before = File.ReadAllBytes(ConfigPath);
        for (int i = 0; i < 50; i++)
        {
            var d = ua.Authenticate(Spki(2), i % 2 == 0 ? "yanlis-sifre-000" : Password);
            Assert.Equal(UnattendedOutcome.Denied, d.Outcome);
            Assert.StartsWith("device_not_allowed", d.Detail, StringComparison.Ordinal);
        }
        var lk = Store().Read().Unattended.Lockout;
        Assert.Equal(0, lk.Failures);
        Assert.Null(lk.LockedUntil);
        Assert.Null(lk.LastFailure);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath)); // diske yazılmadı
        Assert.Equal(50, ua.DeviceFailures(Spki(2)));
        Assert.Equal("device_not_allowed;repeated", ua.Authenticate(Spki(2), Password).Detail);
        Assert.Equal(UnattendedOutcome.Granted, ua.Authenticate(Spki(1), Password).Outcome);
    }

    [Fact]
    public void Device_not_on_allowlist_is_rejected_without_running_pbkdf2()
    {
        // Gerçek tekrar sayısıyla (600 000): izinli cihazın denemesi PBKDF2 çalıştırır, yabancı cihazınki çalıştırmaz.
        var store = Store();
        store.Update(c =>
        {
            c.Unattended.Enabled = true;
            c.Unattended.Password = UnattendedAccess.HashPassword(Password);
            UnattendedAccess.AddAllowed(c, Hex.Lower(Spki(1)), "T", _time.GetUtcNow());
        });
        var ua = new UnattendedAccess(store, _time);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
            Assert.Equal(UnattendedOutcome.Denied, ua.Authenticate(Spki(2), Password).Outcome);
        var stranger = sw.Elapsed;
        sw.Restart();
        Assert.Equal(UnattendedOutcome.Granted, ua.Authenticate(Spki(1), Password).Outcome);
        var owner = sw.Elapsed;
        Assert.True(stranger < owner, $"10 yabancı deneme {stranger.TotalMilliseconds} ms, 1 izinli deneme {owner.TotalMilliseconds} ms");
    }

    [Fact]
    public void Per_device_failure_table_is_bounded_lru()
    {
        var ua = Enabled(Spki(1));
        for (int i = 0; i < UnattendedAccess.MaxTrackedDevices + 200; i++)
            ua.Authenticate(SHA256.HashData(BitConverter.GetBytes(i)), "x-yanlis-sifre");
        Assert.Equal(UnattendedAccess.MaxTrackedDevices, ua.TrackedDevices);
        Assert.Equal(0, ua.DeviceFailures(SHA256.HashData(BitConverter.GetBytes(0)))); // en eski atıldı
        Assert.Equal(1, ua.DeviceFailures(SHA256.HashData(BitConverter.GetBytes(UnattendedAccess.MaxTrackedDevices + 199))));
        // Allowlisted cihazın yanlış şifresi hem cihaz hem ortak sayaçta; başarı cihaz sayacını siler.
        ua.Authenticate(Spki(1), "yanlis-sifre-000");
        Assert.Equal(1, ua.DeviceFailures(Spki(1)));
        Assert.Equal(1, Store().Read().Unattended.Lockout.Failures);
        Assert.Equal(UnattendedOutcome.Granted, ua.Authenticate(Spki(1), Password).Outcome);
        Assert.Equal(0, ua.DeviceFailures(Spki(1)));
    }

    [Fact]
    public void Retry_after_doubles()
    {
        var now = _time.GetUtcNow();
        Assert.Equal(TimeSpan.Zero, UnattendedAccess.RetryAfter(new LockoutState { Failures = 2, LastFailure = now }, now));
        Assert.Equal(TimeSpan.FromSeconds(1), UnattendedAccess.RetryAfter(new LockoutState { Failures = 3, LastFailure = now }, now));
        Assert.Equal(TimeSpan.FromSeconds(2), UnattendedAccess.RetryAfter(new LockoutState { Failures = 4, LastFailure = now }, now));
        Assert.Equal(TimeSpan.FromSeconds(64), UnattendedAccess.RetryAfter(new LockoutState { Failures = 9, LastFailure = now }, now));
    }

    // ── İzin listesi ve dosya ────────────────────────────────────────────────
    [Fact]
    public void Allow_device_adds_once()
    {
        var ua = Enabled();
        int changed = 0;
        ua.Changed += () => changed++;
        ua.AllowDevice(Spki(3), "Ali‮");
        ua.AllowDevice(Spki(3), "Ali");
        var list = Store().Read().Unattended.AllowedDevices;
        var d = Assert.Single(list);
        Assert.Equal(Hex.Lower(Spki(3)), d.Spki);
        Assert.Equal("Ali", d.Name);
        Assert.Equal(1, changed);
        Assert.Equal(UnattendedOutcome.Granted, ua.Authenticate(Spki(3), Password).Outcome);
    }

    [Fact]
    public void Corrupt_config_fails_closed()
    {
        File.WriteAllText(ConfigPath, "{\"unattended\":{\"enabled\":true,\"allowedDevices\":[{\"spki\":\"zz\"}]}}");
        var ua = new UnattendedAccess(Store(), _time);
        Assert.Throws<InvalidDataException>(() => ua.Authenticate(Spki(1), Password));
        Assert.Throws<InvalidDataException>(() => Store().Update(c => c.Unattended.Enabled = true));
    }

    [Fact]
    public void Weak_or_malformed_stored_hash_fails_closed()
    {
        string weak = "{\"unattended\":{\"enabled\":true,\"password\":{\"algorithm\":\"pbkdf2-sha256\",\"iterations\":10,"
            + "\"salt\":\"" + Convert.ToBase64String(new byte[16]) + "\",\"hash\":\"" + Convert.ToBase64String(new byte[32]) + "\"}}}";
        File.WriteAllText(ConfigPath, weak);
        Assert.Throws<InvalidDataException>(() => Store().Read());
        File.WriteAllText(ConfigPath, weak.Replace("\"iterations\":10", "\"iterations\":600000", StringComparison.Ordinal)
            .Replace("\"salt\":\"", "\"salt\":\"AAAA", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => Store().Read());
    }

    [Fact]
    public void Status_json_never_contains_secrets()
    {
        var s = new ServiceStatus { Id = "123456789", UnattendedEnabled = true, PasswordSet = true, Updated = _time.GetUtcNow() };
        s.AllowedDevices.Add(new AllowedDeviceStatus { Spki = Hex.Lower(Spki(1)), Name = "Ali" });
        var bytes = ServiceConfigJson.SerializeStatus(s);
        var back = ServiceConfigJson.DeserializeStatus(bytes)!;
        Assert.Equal("123456789", back.Id);
        Assert.True(back.IsFresh(_time.GetUtcNow()));
        Assert.False(back.IsFresh(_time.GetUtcNow() + TimeSpan.FromMinutes(1)));
        Assert.Null(ServiceConfigJson.DeserializeStatus("{\"id\":"u8));
        Assert.Null(ServiceConfigJson.DeserializeStatus("{\"id\":\"12\"}"u8)!.Id);
    }

    [Fact]
    public void Store_writes_atomically_and_keeps_relay_settings()
    {
        var store = Store();
        store.Update(c =>
        {
            c.Mode = ServiceConfig.ModeRelay;
            c.RelayHost = "relay.example";
            c.RelayPort = 443;
            c.RelayPin = new string('a', 64);
        });
        var c = store.Read();
        Assert.True(c.IsRelayConfigured);
        Assert.False(c.IsLanMode);
        Assert.False(File.Exists(ConfigPath + ".tmp"));
        Assert.Equal("relay.example", c.ToEndpoint().Host);
    }

    // ── Protokol (0x50/0x51, caps) ───────────────────────────────────────────
    [Fact]
    public void Hello_caps_round_trip_and_stay_absent_when_false()
    {
        var plain = Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleHost));
        Assert.DoesNotContain("sas", Encoding.UTF8.GetString(plain), StringComparison.Ordinal);
        Assert.DoesNotContain("unattended", Encoding.UTF8.GetString(plain), StringComparison.Ordinal);
        var d = Messages.DecodeHello(plain);
        Assert.False(d.Sas);
        Assert.False(d.Unattended);

        var host = Messages.DecodeHello(Messages.EncodeHello(HelloMessage.Create("A", ProtocolLimits.RoleHost) with { Sas = true }));
        Assert.True(host.Sas);
        var viewer = Messages.DecodeHello(Messages.EncodeHello(HelloMessage.Create("V", ProtocolLimits.RoleViewer) with { Unattended = true }));
        Assert.True(viewer.Unattended);
        Assert.Contains("\"sas\":true", Encoding.UTF8.GetString(Messages.EncodeHello(HelloMessage.Create("A", "host") with { Sas = true })),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Hello_caps_with_wrong_type_is_a_protocol_error() =>
        Assert.Throws<ProtocolException>(() =>
            Messages.DecodeHello("{\"v\":1,\"name\":\"a\",\"role\":\"host\",\"caps\":{\"sas\":\"yes\"}}"u8));

    [Fact]
    public void Unattended_auth_round_trip_and_validation()
    {
        Assert.Equal(Password, Messages.DecodeUnattendedAuth(Messages.EncodeUnattendedAuth(Password)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Messages.EncodeUnattendedAuth(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => Messages.EncodeUnattendedAuth(new string('x', 257)));
        Assert.Throws<ProtocolException>(() => Messages.DecodeUnattendedAuth("{}"u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeUnattendedAuth("{\"password\":\"\"}"u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeUnattendedAuth("{\"password\":5}"u8));
        Assert.Throws<ProtocolException>(() => Messages.DecodeUnattendedAuth(Encoding.UTF8.GetBytes(
            "{\"password\":\"" + new string('x', 257) + "\"}")));
        Assert.Throws<ProtocolException>(() => Messages.DecodeUnattendedAuth("not json"u8));
        Assert.Equal(0x50, (int)MessageType.SasRequest);
        Assert.Equal(0x51, (int)MessageType.UnattendedAuth);
    }

    // ── Uçtan uca (sahte relay) ──────────────────────────────────────────────
    private Task<Harness> StartAsync(IConsentPrompt consent, IUnattendedAccess? ua, ISecureAttention? sas = null) =>
        Harness.StartAsync(new Harness(consent, unattended: ua, sas: sas));

    [Fact]
    public async Task Unattended_grant_skips_prompt_but_session_is_announced_and_audited()
    {
        var consent = FakeConsent.Reject();
        var ua = Enabled();
        await using var h = await StartAsync(consent, ua);
        ua.AllowDevice(h.ViewerIdentity.SpkiSha256, "Teknisyen");
        await using var v = await h.ConnectUnattendedAsync(Password);
        Assert.True(v.UnattendedRequested);
        var rec = new ViewerRecorder(v).Start();
        var c = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(c.Accepted);
        Assert.True(c.Permissions.Control);
        Assert.False(c.Permissions.FileTransfer);
        Assert.Empty(consent.Requests); // onay penceresi açılmadı
        await Wait.UntilAsync(() => !h.Started.IsEmpty, "session started");
        Assert.True(h.Started.Single().Unattended); // bant bu bilgiyle gösterilir
        await Wait.UntilAsync(() => !rec.Tiles.IsEmpty, "tiles");
        Assert.Contains("unattended_request", h.Audit.Names);
        Assert.Contains("unattended_ok", h.Audit.Names);
        var accept = h.Audit.Events.First(e => e.Event == "accept");
        Assert.Equal("unattended", accept.Detail);
        Assert.All(h.Audit.Events, e => Assert.DoesNotContain(Password, e.Detail ?? "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("not_allowed")]
    [InlineData("disabled")]
    [InlineData("no_service")]
    public async Task Unattended_denial_never_prompts_and_reports_one_reason(string kind)
    {
        var consent = FakeConsent.Accept(new Permissions(true, true, true));
        IUnattendedAccess? ua = kind == "no_service" ? null : Enabled(enabled: kind != "disabled");
        await using var h = await StartAsync(consent, ua);
        if (ua is not null && kind != "not_allowed")
            ua.AllowDevice(h.ViewerIdentity.SpkiSha256, "T");
        await using var v = await h.ConnectUnattendedAsync(kind == "wrong" ? "yanlis-sifre-999" : Password);
        var rec = new ViewerRecorder(v).Start();
        var c = await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(c.Accepted);
        Assert.Equal("unattended_denied", await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Empty(consent.Requests); // ret durumunda onay penceresine DÜŞÜLMEZ
        Assert.Empty(h.Started);
        Assert.Contains("unattended_fail", h.Audit.Names);
        Assert.Contains("reject", h.Audit.Names);
    }

    [Fact]
    public async Task Attended_session_offers_allowlist_only_in_service_mode_and_adds_on_opt_in()
    {
        var recorder = new RecordingUnattended();
        var consent = new FakeConsent((r, _) => Task.FromResult(new ConsentResult(true, new Permissions(true, false, false), AllowUnattended: true)));
        await using (var h = await StartAsync(consent, recorder))
        {
            await using var v = await h.ConnectAsync();
            var rec = new ViewerRecorder(v).Start();
            Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
            Assert.True(Assert.Single(consent.Requests).OfferUnattendedAllowlist);
            await Wait.UntilAsync(() => !recorder.Allowed.IsEmpty, "allowlist add");
            Assert.Equal(h.ViewerIdentity.SpkiSha256, recorder.Allowed.Single().Spki);
            Assert.Contains("unattended_allow", h.Audit.Names);
        }

        var plain = new FakeConsent((r, _) => Task.FromResult(new ConsentResult(true, new Permissions(true, false, false), AllowUnattended: true)));
        await using (var h = await StartAsync(plain, null))
        {
            await using var v = await h.ConnectAsync();
            var rec = new ViewerRecorder(v).Start();
            Assert.True((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
            Assert.False(Assert.Single(plain.Requests).OfferUnattendedAllowlist);
            Assert.DoesNotContain("unattended_allow", h.Audit.Names);
        }
    }

    [Fact]
    public async Task Rejected_consent_never_adds_to_allowlist()
    {
        var recorder = new RecordingUnattended();
        var consent = new FakeConsent((_, _) => Task.FromResult(new ConsentResult(false, Permissions.None, AllowUnattended: true)));
        await using var h = await StartAsync(consent, recorder);
        await using var v = await h.ConnectAsync();
        var rec = new ViewerRecorder(v).Start();
        Assert.False((await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15))).Accepted);
        await rec.Closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(recorder.Allowed);
    }

    [Fact]
    public async Task Sas_requires_host_capability_and_control_permission()
    {
        var sas = new FakeSas { IsAvailable = true };
        await using (var h = await StartAsync(FakeConsent.Accept(new Permissions(true, true, false)), null, sas))
        {
            await using var v = await h.ConnectAsync();
            Assert.True(v.HostSupportsSas);
            var rec = new ViewerRecorder(v).Start();
            await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await v.SendSasAsync();
            await Wait.UntilAsync(() => sas.Sent == 1, "sas sent");
            await v.SendSasAsync(); // saniyede en fazla bir
            await v.SendKeyAsync(0x2C, false, false);
            await Wait.UntilAsync(() => h.Platform.RecordingInput.Events.Contains("key:44:False:False"), "marker");
            Assert.Equal(1, sas.Sent);
            Assert.Contains("sas", h.Audit.Names);
        }

        var sas2 = new FakeSas { IsAvailable = true };
        await using (var h = await StartAsync(FakeConsent.Accept(new Permissions(true, false, false)), null, sas2))
        {
            await using var v = await h.ConnectAsync();
            var rec = new ViewerRecorder(v).Start();
            await rec.Consent.Task.WaitAsync(TimeSpan.FromSeconds(15));
            v.EnforceLocalPermissions = false; // kötü niyetli viewer: kontrol izni yokken SAS ister
            await v.SendSasAsync();
            await v.RequestRefreshAsync();
            await Task.Delay(300);
            Assert.Equal(0, sas2.Sent);
        }

        await using (var h = await StartAsync(FakeConsent.Accept(new Permissions(true, true, false)), null, new FakeSas { IsAvailable = false }))
        {
            await using var v = await h.ConnectAsync();
            Assert.False(v.HostSupportsSas); // ilke kapalı: düğme pasif kalır
        }
    }

    [Fact]
    public async Task Unattended_auth_without_announcing_it_is_a_protocol_violation()
    {
        using var hostId = SoftwareDeviceIdentity.CreateEphemeral();
        using var viewerId = SoftwareDeviceIdentity.CreateEphemeral();
        var (hc, vc) = await SecurityTests.HandshakeAsync(hostId, viewerId, new MemoryKnownHosts());
        var platform = new FakePlatform(FakeConsent.Never());
        var audit = new MemoryAuditLog();
        await using var hostConn = new PeerConnection(hc.Stream, TestTimings.Fast);
        var session = new HostSession(hostConn, hc, "sid", platform, TestTimings.Fast, audit.Write, false, CancellationToken.None)
        {
            Unattended = Enabled(viewerId.SpkiSha256),
        };
        var run = session.RunAsync();
        await using var v = new PeerConnection(vc.Stream, TestTimings.Fast);
        await v.SendAsync(MessageType.Hello, Messages.EncodeHello(HelloMessage.Create("x", ProtocolLimits.RoleViewer)));
        var hello = await v.ReadWithTimeoutAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(MessageType.Hello, hello.Type);
        await v.SendAsync(MessageType.UnattendedAuth, Messages.EncodeUnattendedAuth(Password));
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(audit.Events, e => e.Event == "reject" || e.Event == "request");
        Assert.DoesNotContain("unattended_ok", audit.Names);
    }

    private sealed class RecordingUnattended : IUnattendedAccess
    {
        public ConcurrentQueue<(byte[] Spki, string Name)> Allowed { get; } = new();
        public UnattendedDecision Authenticate(byte[] viewerSpkiSha256, string password) =>
            new(UnattendedOutcome.Denied, Permissions.None, "denied");
        public void AllowDevice(byte[] viewerSpkiSha256, string displayName) => Allowed.Enqueue((viewerSpkiSha256, displayName));
    }
}

internal sealed class FakeSas : ISecureAttention
{
    private int _sent;
    public bool IsAvailable { get; set; }
    public int Sent => Volatile.Read(ref _sent);
    public void Send() => Interlocked.Increment(ref _sent);
}

internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan d) => _now += d;
}

/// <summary>Testlerde PBKDF2 tekrar sayısını düşürür (üretim değeri ayrı bir testte doğrulanır).</summary>
internal static class TestIterations
{
    public const int Count = 1_000;
    public static void Use() => UnattendedAccess.MinIterations = Count;
}
