using System.Security.Cryptography;
using System.Text;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Service;

/// <summary>
/// S4-2: katılımsız erişim denetimi (YOL-HARITASI §5.3). Kurallar:
/// <list type="bullet">
/// <item>Varsayılan KAPALI; açık olsa bile şifre ayarlanmamışsa erişim yok.</item>
/// <item>İki koşul birden: viewer SPKI'si izin listesinde VE şifre doğru. Viewer'a hangisinin tutmadığı söylenmez
///   (her retten aynı neden kodu: <c>unattended_denied</c>).</item>
/// <item>S4-4 (kilitleme DoS'u): izin listesinde OLMAYAN cihaz PBKDF2 çalıştırılmadan hemen reddedilir ve ortak sayaca/
///   kilide dokunmaz (diske de yazmaz) — yabancı bir cihaz sahibin katılımsız erişimini kilitleyemez. Bu cihazların
///   denemeleri bellekte, cihaz başına sınırlı bir tabloda (en fazla <see cref="MaxTrackedDevices"/>, LRU) sayılır.
///   Zamanlama farkı yalnızca cihazın kendi anahtarının listede olmadığını söyler; başkasının üyeliğini öğrenmek için
///   o cihazın özel anahtarı gerekir (SPKI iç TLS'te kanıtlanır).</item>
/// <item>Şifre: PBKDF2-SHA256, 600.000 tekrar, 16 bayt rastgele salt, 32 bayt çıktı; karşılaştırma sabit zamanlı.</item>
/// <item>Kilitleme (yalnızca izinli cihazların yanlış şifreleri): ilk 3 yanlıştan sonra bekleme her denemede ikiye katlanır
///   (1, 2, 4 … sn); 10 yanlışta 1 saat kilit. Sayaç dosyada tutulur, yeniden başlatma sıfırlamaz. Bekleme/kilit sırasında
///   şifre denetlenmez.</item>
/// <item>Şifre asla loglanmaz ve saklanmaz (yalnızca özeti).</item>
/// </list>
/// </summary>
public sealed class UnattendedAccess : IUnattendedAccess
{
    public const int Iterations = 600_000;
    public const int SaltBytes = 16;
    public const int HashBytes = 32;
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = Protocol.ProtocolLimits.MaxUnattendedPasswordChars;
    /// <summary>Bu kadar yanlıştan sonra bekleme başlar.</summary>
    public const int FreeAttempts = 3;
    /// <summary>Bu kadar art arda yanlışta 1 saat kilit.</summary>
    public const int LockAfterFailures = 10;
    public static readonly TimeSpan LockDuration = TimeSpan.FromHours(1);
    /// <summary>Cihaz başına başarısız deneme tablosunun üst sınırı (LRU; S4-4).</summary>
    public const int MaxTrackedDevices = 1024;

    /// <summary>Katılımsız oturumun izinleri: görüntüleme + kontrol + pano. Dosya aktarımı servis modunda yok (SYSTEM adına yazılmaz).</summary>
    public static readonly Permissions GrantedPermissions = new(View: true, Control: true, Clipboard: true, FileTransfer: false);

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly ServiceConfigStore _store;
    private readonly TimeProvider _time;
    private readonly DeviceFailureTable _devices = new(MaxTrackedDevices);

    public UnattendedAccess(ServiceConfigStore store, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Kabul edilen en düşük tekrar sayısı (testler düşürebilir; dosyada daha düşük değer = ayarlanmamış).</summary>
    internal static int MinIterations { get; set; } = Iterations;

    /// <summary>Durum değişti (izin listesi/kilit): servis durum dosyasını yeniler.</summary>
    public event Action? Changed;

    public UnattendedDecision Authenticate(byte[] viewerSpkiSha256, string password)
    {
        ArgumentNullException.ThrowIfNull(viewerSpkiSha256);
        ArgumentNullException.ThrowIfNull(password);
        bool changed = false;
        var decision = _store.Update(config =>
        {
            var u = config.Unattended;
            var now = _time.GetUtcNow();
            if (!u.Enabled || u.Password is null || !IsWellFormed(u.Password))
                return (false, Decision(UnattendedOutcome.Disabled, "disabled"));

            // S4-4: izin listesinde olmayan cihaz → PBKDF2 yok, ortak sayaç/kilit yok, diske yazma yok.
            if (!IsAllowed(u.AllowedDevices, viewerSpkiSha256))
            {
                int n = _devices.RecordFailure(viewerSpkiSha256);
                return (false, Decision(UnattendedOutcome.Denied, n > LockAfterFailures ? "device_not_allowed;repeated" : "device_not_allowed"));
            }

            var lk = u.Lockout;
            if (lk.LockedUntil is { } until)
            {
                if (now < until)
                    return (false, Decision(UnattendedOutcome.LockedOut, "locked"));
                // Kilit süresi doldu: sayaç sıfırdan başlar (saatte en fazla ~10 deneme).
                lk.LockedUntil = null;
                lk.Failures = 0;
                lk.LastFailure = null;
                changed = true;
            }
            if (RetryAfter(lk, now) > TimeSpan.Zero)
                return (changed, Decision(UnattendedOutcome.LockedOut, "backoff"));

            if (VerifyPassword(password, u.Password))
            {
                _devices.Forget(viewerSpkiSha256);
                if (lk.Failures != 0 || lk.LastFailure is not null)
                {
                    lk.Failures = 0;
                    lk.LastFailure = null;
                    changed = true;
                }
                return (changed, new UnattendedDecision(UnattendedOutcome.Granted, GrantedPermissions, "ok"));
            }

            // Yalnızca izinli bir cihazın yanlış şifresi ortak (kalıcı) sayacı artırır.
            _devices.RecordFailure(viewerSpkiSha256);
            lk.Failures++;
            lk.LastFailure = now;
            if (lk.Failures >= LockAfterFailures)
                lk.LockedUntil = now + LockDuration;
            changed = true;
            // Ayrıntı yalnızca yerel denetim logu içindir (şifre içermez); viewer yalnızca "unattended_denied" görür.
            string detail = "bad_password";
            if (lk.LockedUntil is not null)
                detail += ";locked";
            return (true, Decision(UnattendedOutcome.Denied, detail));
        });
        if (changed)
            RaiseChanged();
        return decision;
    }

    /// <summary>
    /// S6-3: cihaz katılımsız izin listesinde mi (domain erişiminde "bilinen cihaz da gerekli" ilkesi için). Ayar dosyası
    /// okunamazsa false.
    /// </summary>
    public bool IsKnownDevice(byte[] viewerSpkiSha256)
    {
        ArgumentNullException.ThrowIfNull(viewerSpkiSha256);
        try { return IsAllowed(_store.Read().Unattended.AllowedDevices, viewerSpkiSha256); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return false; }
    }

    public void AllowDevice(byte[] viewerSpkiSha256, string displayName)
    {
        ArgumentNullException.ThrowIfNull(viewerSpkiSha256);
        if (viewerSpkiSha256.Length != 32)
            throw new ArgumentException("SPKI SHA-256 32 bayt olmalı.", nameof(viewerSpkiSha256));
        bool added = _store.Update(c => AddAllowed(c, Hex.Lower(viewerSpkiSha256), displayName, _time.GetUtcNow()));
        if (added)
            RaiseChanged();
    }

    /// <summary>İzin listesine ekler (zaten varsa adı günceller). Liste doluysa <see cref="InvalidOperationException"/>.</summary>
    public static (bool Write, bool Added) AddAllowed(ServiceConfig config, string spkiHex, string? name, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!ServiceConfigJson.IsSpkiHex(spkiHex))
            throw new ArgumentException("Parmak izi 64 onaltılık karakter olmalı.", nameof(spkiHex));
        spkiHex = spkiHex.ToLowerInvariant();
        string clean = Protocol.TextSanitizer.DisplayName(name ?? "");
        var list = config.Unattended.AllowedDevices;
        var existing = list.FirstOrDefault(d => d.Spki == spkiHex);
        if (existing is not null)
        {
            existing.Name = clean;
            return (true, false);
        }
        if (list.Count >= ServiceConfigJson.MaxAllowedDevices)
            throw new InvalidOperationException("İzin listesi dolu.");
        list.Add(new AllowedDevice { Spki = spkiHex, Name = clean, Added = now });
        return (true, true);
    }

    /// <summary>Yeni şifre kuralı: 12–256 karakter, baştaki/sondaki boşluk yok. Uygunsa null, değilse Türkçe hata.</summary>
    public static string? ValidateNewPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            return $"Şifre en az {MinPasswordLength} karakter olmalı.";
        if (password.Length > MaxPasswordLength)
            return $"Şifre en fazla {MaxPasswordLength} karakter olabilir.";
        if (password.Trim().Length != password.Length)
            return "Şifre boşlukla başlayamaz veya bitemez.";
        try { StrictUtf8.GetByteCount(password); }
        catch (EncoderFallbackException) { return "Şifre geçersiz karakter içeriyor."; }
        return null;
    }

    /// <summary>PBKDF2-SHA256 özeti üretir (16 bayt rastgele salt). Şifre kurala uymuyorsa <see cref="ArgumentException"/>.</summary>
    public static PasswordHashRecord HashPassword(string password) => HashPassword(password, Iterations);

    internal static PasswordHashRecord HashPassword(string password, int iterations)
    {
        if (ValidateNewPassword(password) is { } error)
            throw new ArgumentException(error, nameof(password));
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Derive(password, salt, iterations);
        return new PasswordHashRecord
        {
            Iterations = iterations,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(hash),
        };
    }

    public static bool IsWellFormed(PasswordHashRecord p)
    {
        if (p.Algorithm != "pbkdf2-sha256" || p.Iterations < MinIterations || p.Iterations > 50_000_000)
            return false;
        Span<byte> buf = stackalloc byte[64];
        return Convert.TryFromBase64String(p.Salt ?? "", buf, out int s) && s == SaltBytes
            && Convert.TryFromBase64String(p.Hash ?? "", buf, out int h) && h == HashBytes;
    }

    /// <summary>Bir sonraki denemeye kadar beklenmesi gereken süre (kilit dahil); sıfır = şimdi denenebilir.</summary>
    public static TimeSpan RetryAfter(LockoutState lk, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lk);
        if (lk.LockedUntil is { } until && now < until)
            return until - now;
        if (lk.Failures < FreeAttempts || lk.LastFailure is not { } last)
            return TimeSpan.Zero;
        int exp = Math.Min(lk.Failures - FreeAttempts, 20);
        var next = last + TimeSpan.FromSeconds(1 << exp);
        return next > now ? next - now : TimeSpan.Zero;
    }

    private static bool VerifyPassword(string password, PasswordHashRecord record)
    {
        byte[] salt = Convert.FromBase64String(record.Salt);
        byte[] expected = Convert.FromBase64String(record.Hash);
        byte[] actual;
        try
        {
            actual = Derive(password, salt, record.Iterations);
        }
        catch (EncoderFallbackException)
        {
            // Geçersiz UTF-16 (eşi olmayan vekil): yine de aynı maliyette çalış, sonucu yanlış say.
            actual = Derive("�", salt, record.Iterations);
            CryptographicOperations.FixedTimeEquals(actual, expected);
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] Derive(string password, byte[] salt, int iterations)
    {
        byte[] pw = StrictUtf8.GetBytes(password);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(pw, salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pw);
        }
    }

    private static bool IsAllowed(List<AllowedDevice> list, byte[] spki)
    {
        bool found = false;
        Span<byte> buf = stackalloc byte[32];
        foreach (var d in list)
        {
            if (Convert.FromHexString(d.Spki, buf, out _, out int written) == System.Buffers.OperationStatus.Done && written == 32)
                found |= CryptographicOperations.FixedTimeEquals(buf, spki);
        }
        return found;
    }

    /// <summary>Test/tanılama: bu cihazın bellekteki başarısız deneme sayısı (tabloda yoksa 0).</summary>
    internal int DeviceFailures(byte[] spki) => _devices.Get(spki);

    /// <summary>Test/tanılama: tablodaki cihaz sayısı.</summary>
    internal int TrackedDevices => _devices.Count;

    private static UnattendedDecision Decision(UnattendedOutcome outcome, string detail) => new(outcome, Permissions.None, detail);

    private void RaiseChanged() => Diagnostics.CoreLog.Raise(Changed, nameof(Changed));
}

/// <summary>
/// S4-4: cihaz (SPKI SHA-256) başına başarısız deneme sayacı. Bellekte, sınırlı (LRU): dolunca en uzun süredir
/// görülmeyen cihaz atılır — saldırgan çok sayıda anahtar üreterek belleği büyütemez. İş parçacığı güvenli.
/// </summary>
internal sealed class DeviceFailureTable(int capacity)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, int Count)>> _map = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, int Count)> _lru = new();

    public int Count
    {
        get { lock (_lock) return _map.Count; }
    }

    /// <returns>Bu cihazın güncel başarısız deneme sayısı.</returns>
    public int RecordFailure(byte[] spki)
    {
        string key = Convert.ToHexString(spki);
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                node.Value = (key, node.Value.Count == int.MaxValue ? int.MaxValue : node.Value.Count + 1);
                _lru.AddFirst(node);
                return node.Value.Count;
            }
            if (_map.Count >= capacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }
            _map[key] = _lru.AddFirst((key, 1));
            return 1;
        }
    }

    public int Get(byte[] spki)
    {
        lock (_lock)
            return _map.TryGetValue(Convert.ToHexString(spki), out var n) ? n.Value.Count : 0;
    }

    public void Forget(byte[] spki)
    {
        lock (_lock)
        {
            if (_map.Remove(Convert.ToHexString(spki), out var n))
                _lru.Remove(n);
        }
    }
}
