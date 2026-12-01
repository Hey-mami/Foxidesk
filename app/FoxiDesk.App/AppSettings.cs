using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Update;

namespace FoxiDesk.App;

internal enum KeyboardMode { Physical, Text }

/// <summary>Bağlantı modu: yerel ağ (sunucusuz, docs/protocol.md §5) veya relay sunucusu.</summary>
internal enum ConnectionMode { Lan, Relay }

internal sealed class RecentDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset LastUsed { get; set; }
}

/// <summary>%AppData%\Ürün\settings.json. Sır içermez (relay pini açık anahtarın özetidir).</summary>
internal sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string RelayHost { get; set; } = "";
    /// <summary>Relay'in varsayılan portu (relay `-addr :8443`, docs/KURULUM.md).</summary>
    public int RelayPort { get; set; } = 8443;
    /// <summary>Relay SPKI SHA-256, küçük harf hex (64).</summary>
    public string RelayPin { get; set; } = "";
    /// <summary>Ayar dosyası biçim sürümü (geçişler için). Eski dosyalarda yoktur (0).</summary>
    public int SettingsVersion { get; set; }

    /// <summary>
    /// Karşı tarafa gösterilen ad. Host'ta onaydan ÖNCE (HELLO) gider; bu yüzden varsayılan BOŞTUR (W-6):
    /// ID'yi bilen biri Windows kullanıcı adını öğrenemesin. Boşsa karşı taraf ad yerine ID görür.
    /// </summary>
    public string DisplayName { get; set; } = "";
    public KeyboardMode KeyboardMode { get; set; } = KeyboardMode.Physical;
    /// <summary>Engellenen cihazların SPKI SHA-256 hex listesi (onay penceresi açılmadan reddedilir).</summary>
    public List<string> BlockedFingerprints { get; set; } = [];
    public List<RecentDevice> RecentDevices { get; set; } = [];

    /// <summary>
    /// Güncelleme sunucusu kökü (https). Boşsa güncelleme denetimi kapalıdır (varsayılan). Manifest imzalı olduğundan
    /// adres bir sır değildir; sahte sunucu yalnızca denetimi engelleyebilir, sahte sürüm sunamaz (S3-3).
    /// </summary>
    public string UpdateBaseUrl { get; set; } = "";
    /// <summary>"stable" veya "beta".</summary>
    public string UpdateChannel { get; set; } = UpdateChannels.Stable;

    /// <summary>
    /// Seçilen mod; null (eski dosya / ilk kurulum) ise relay ayarlıysa Relay, değilse Lan (<see cref="Mode"/>).
    /// </summary>
    public ConnectionMode? ConnectionMode { get; set; }

    /// <summary>"Güvenlik duvarı sorarsa İzin ver" ipucu kapatıldı mı (yerel ağ modu, bir kez gösterilir).</summary>
    public bool LanFirewallHintDismissed { get; set; }

    [JsonIgnore]
    public ConnectionMode Mode => ConnectionMode ?? (IsRelayConfigured ? App.ConnectionMode.Relay : App.ConnectionMode.Lan);

    [JsonIgnore]
    public bool IsLanMode => Mode == App.ConnectionMode.Lan;

    [JsonIgnore]
    public bool IsRelayConfigured =>
        !string.IsNullOrWhiteSpace(RelayHost) && RelayPort is > 0 and <= 65535 && IsValidPin(RelayPin);

    public RelayEndpoint ToEndpoint() => new(RelayHost.Trim(), RelayPort, RelayPin.Trim().ToLowerInvariant());

    public static bool IsValidPin(string? pin) =>
        pin != null && pin.Trim().Length == 64 && pin.Trim().All(Uri.IsHexDigit);

    /// <summary>Mutlak https adresi, kullanıcı bilgisi (user:pass@) yok.</summary>
    public static bool IsValidUpdateUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0 && u.Host.Length > 0;

    public bool IsBlocked(string fingerprintHex) =>
        BlockedFingerprints.Any(f => string.Equals(f, fingerprintHex, StringComparison.OrdinalIgnoreCase));

    public void Block(string fingerprintHex)
    {
        if (!IsBlocked(fingerprintHex)) BlockedFingerprints.Add(fingerprintHex.ToLowerInvariant());
    }

    public void TouchRecent(string id, string name)
    {
        RecentDevices.RemoveAll(d => d.Id == id);
        RecentDevices.Insert(0, new RecentDevice { Id = id, Name = name, LastUsed = DateTimeOffset.Now });
        if (RecentDevices.Count > 20) RecentDevices.RemoveRange(20, RecentDevices.Count - 20);
    }

    public static AppSettings Load()
    {
        try
        {
            var path = AppPaths.SettingsFile;
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
                if (s != null)
                {
                    s.BlockedFingerprints ??= [];
                    s.RecentDevices ??= [];
                    s.DisplayName = s.DisplayName?.Trim() ?? "";
                    s.UpdateBaseUrl = s.UpdateBaseUrl?.Trim() ?? "";
                    if (s.UpdateChannel is not (UpdateChannels.Stable or UpdateChannels.Beta)) s.UpdateChannel = UpdateChannels.Stable;
                    if (s.SettingsVersion < CurrentVersion)
                    {
                        // W-6 geçişi: eski sürümler Windows kullanıcı adını varsayılan olarak kaydediyordu; kullanıcı
                        // bilerek seçmediyse paylaşmayı bırak (gerekirse Ayarlar'dan yeniden yazılabilir).
                        if (string.Equals(s.DisplayName, Environment.UserName, StringComparison.Ordinal)) s.DisplayName = "";
                        s.SettingsVersion = CurrentVersion;
                    }
                    return s;
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Error("Ayarlar okunamadı, varsayılanlar kullanılıyor", e);
        }
        return new AppSettings { SettingsVersion = CurrentVersion };
    }

    private const int CurrentVersion = 2;

    public void Save()
    {
        try
        {
            var path = AppPaths.SettingsFile;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Ayarlar kaydedilemedi", e);
        }
    }

    /// <summary>
    /// Hızlı test için komut satırı: <c>--relay host:port --pin &lt;hex&gt; [--name Ad]</c> veya <c>--lan</c> (yerel ağ modu).
    /// Değerler yalnızca bu çalıştırma için geçerlidir (dosyaya yazılmaz). Hata varsa mesaj döner.
    /// </summary>
    public string? ApplyCommandLine(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} için değer eksik.");
            try
            {
                switch (a)
                {
                    case "--relay":
                    {
                        var v = Next();
                        var colon = v.LastIndexOf(':');
                        if (colon <= 0 || !int.TryParse(v[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                            || port is <= 0 or > 65535)
                            return "--relay biçimi: sunucu:port (ör. relay.example.com:8443)";
                        RelayHost = v[..colon].Trim('[', ']');
                        RelayPort = port;
                        ConnectionMode = App.ConnectionMode.Relay;
                        break;
                    }
                    case "--pin":
                    {
                        var v = Next();
                        if (!IsValidPin(v)) return "--pin 64 karakterlik onaltılık (hex) olmalı.";
                        RelayPin = v.Trim().ToLowerInvariant();
                        break;
                    }
                    case "--lan":
                        ConnectionMode = App.ConnectionMode.Lan;
                        break;
                    case "--name":
                        DisplayName = Next().Trim();
                        break;
                    default:
                        return $"Bilinmeyen parametre: {a}";
                }
            }
            catch (ArgumentException e)
            {
                return e.Message;
            }
        }
        return null;
    }
}
