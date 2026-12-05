using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Update;

namespace FoxiDesk.Desktop.Services;

public enum KeyboardMode { Physical, Text }

/// <summary>Bağlantı modu: yerel ağ (sunucusuz, docs/protocol.md §5) veya relay sunucusu.</summary>
public enum ConnectionMode { Lan, Relay }

/// <summary>Tema seçimi: Sistem (Windows'u izler) / Açık / Koyu.</summary>
public enum ThemeChoice { System, Light, Dark }

/// <summary>Vurgu rengi (design.md v2 §3.3). Varsayılan <see cref="AppSettings.DefaultAccent"/>.</summary>
public enum AccentChoice { Blue, Indigo, Teal, Graphite, Orange }

public sealed class RecentDevice
{
    public string Id { get; set; } = "";
    /// <summary>Bağlantı sırasında karşı tarafın HELLO'da bildirdiği ad (doğrulanmamış).</summary>
    public string Name { get; set; } = "";
    /// <summary>Kullanıcının verdiği etiket ("Yeniden adlandır"); boşsa <see cref="Name"/>.</summary>
    public string Label { get; set; } = "";
    /// <summary>Yerel ağ kaydı mı (TOFU anahtarı "lan:&lt;id&gt;").</summary>
    public bool Lan { get; set; }
    /// <summary>Yerel ağda son bilinen adres (IPv4[:port]); yeniden bağlanmak için.</summary>
    public string Address { get; set; } = "";
    public DateTimeOffset LastUsed { get; set; }
    /// <summary>S5-3: host'un oturumda bildirdiği MAC ("AA-BB-…"); "Uyandır" (Wake-on-LAN) için. Boş: bilinmiyor.</summary>
    public string Mac { get; set; } = "";
}

/// <summary>
/// %AppData%\Ürün\settings.json — WinForms uygulamasıyla aynı dosya ve aynı anlam (bilinmeyen alanlar iki yönde de yok sayılır).
/// Sır içermez (relay pini açık anahtarın özetidir).
/// </summary>
public sealed class AppSettings
{
    /// <summary>
    /// Ürün sahibinin vurgu rengi kararı TEK satırdır (design.md §11.1): yalnızca bu değeri değiştirin.
    /// </summary>
    public const AccentChoice DefaultAccent = AccentChoice.Indigo;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string RelayHost { get; set; } = "";
    public int RelayPort { get; set; } = 8443;
    public string RelayPin { get; set; } = "";
    public int SettingsVersion { get; set; }

    /// <summary>Karşı tarafa gösterilen ad; host'ta onaydan ÖNCE gider. Varsayılan BOŞ (W-6).</summary>
    public string DisplayName { get; set; } = "";
    public KeyboardMode KeyboardMode { get; set; } = KeyboardMode.Physical;
    /// <summary>S5-4: bu bilgisayara aynı anda bağlanabilecek en fazla kişi (1–4, varsayılan 2). Her biri ayrı onaylanır.</summary>
    public int MaxViewers { get; set; } = FoxiDesk.Core.Net.HostAgent.DefaultMaxSessions;
    public List<string> BlockedFingerprints { get; set; } = [];
    /// <summary>Engelleme tarihleri (parmak izi → zaman); yalnızca Ayarlar > Güvenlik'te gösterilir.</summary>
    public Dictionary<string, DateTimeOffset> BlockedAt { get; set; } = [];
    public List<RecentDevice> RecentDevices { get; set; } = [];

    public string UpdateBaseUrl { get; set; } = "";
    public string UpdateChannel { get; set; } = UpdateChannels.Stable;

    /// <summary>Seçilen mod; null (eski dosya / ilk kurulum) ise relay ayarlıysa Relay, değilse Lan.</summary>
    public ConnectionMode? ConnectionMode { get; set; }

    public bool LanFirewallHintDismissed { get; set; }

    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    /// <summary>null = <see cref="DefaultAccent"/> (kullanıcı seçmediyse ürün kararı değişince yeni varsayılan gelir).</summary>
    public AccentChoice? Accent { get; set; }

    [JsonIgnore]
    public AccentChoice EffectiveAccent => Accent ?? DefaultAccent;

    [JsonIgnore]
    public ConnectionMode Mode => ConnectionMode ?? (IsRelayConfigured ? Services.ConnectionMode.Relay : Services.ConnectionMode.Lan);

    [JsonIgnore]
    public bool IsLanMode => Mode == Services.ConnectionMode.Lan;

    [JsonIgnore]
    public bool IsRelayConfigured =>
        !string.IsNullOrWhiteSpace(RelayHost) && RelayPort is > 0 and <= 65535 && IsValidPin(RelayPin);

    /// <summary>İlk kurulum sihirbazı gösterilsin mi (mod hiç seçilmemiş ve relay ayarlı değil).</summary>
    [JsonIgnore]
    public bool NeedsFirstRun => ConnectionMode is null && !IsRelayConfigured;

    public RelayEndpoint ToEndpoint() => new(RelayHost.Trim(), RelayPort, RelayPin.Trim().ToLowerInvariant());

    public static bool IsValidPin(string? pin) =>
        pin != null && pin.Trim().Length == 64 && pin.Trim().All(Uri.IsHexDigit);

    /// <summary>Pin girişini normalleştirir (boşluk ve ':' atılır, küçük harf).</summary>
    public static string NormalizePin(string pin) =>
        pin.Trim().Replace(" ", "", StringComparison.Ordinal).Replace(":", "", StringComparison.Ordinal).ToLowerInvariant();

    public static bool IsValidRelayHost(string host) =>
        host.Length > 0 && !host.Contains(' ', StringComparison.Ordinal) && Uri.CheckHostName(host) != UriHostNameType.Unknown;

    /// <summary>Mutlak https adresi, kullanıcı bilgisi (user:pass@) yok.</summary>
    public static bool IsValidUpdateUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0 && u.Host.Length > 0;

    public bool IsBlocked(string fingerprintHex) =>
        BlockedFingerprints.Any(f => string.Equals(f, fingerprintHex, StringComparison.OrdinalIgnoreCase));

    public void Block(string fingerprintHex)
    {
        if (IsBlocked(fingerprintHex)) return;
        var fp = fingerprintHex.ToLowerInvariant();
        BlockedFingerprints.Add(fp);
        BlockedAt[fp] = DateTimeOffset.Now;
    }

    public void Unblock(string fingerprintHex)
    {
        BlockedFingerprints.RemoveAll(f => string.Equals(f, fingerprintHex, StringComparison.OrdinalIgnoreCase));
        BlockedAt.Remove(fingerprintHex.ToLowerInvariant());
    }

    public void TouchRecent(string id, string name, bool lan, string address)
    {
        var old = RecentDevices.FirstOrDefault(d => d.Id == id && d.Lan == lan);
        RecentDevices.RemoveAll(d => d.Id == id && d.Lan == lan);
        RecentDevices.Insert(0, new RecentDevice
        {
            Id = id,
            Name = name,
            Label = old?.Label ?? "",
            Lan = lan,
            Address = address.Length > 0 ? address : old?.Address ?? "",
            LastUsed = DateTimeOffset.Now,
            Mac = old?.Mac ?? "",
        });
        if (RecentDevices.Count > 20) RecentDevices.RemoveRange(20, RecentDevices.Count - 20);
    }

    /// <summary>S5-3: kayıtlı cihazın MAC adresini günceller. Geçersiz MAC yok sayılır. true: değişti.</summary>
    public bool SetRecentMac(string id, bool lan, string mac)
    {
        if (!FoxiDesk.Core.Net.MacAddress.TryNormalize(mac, out var normalized)) return false;
        var d = RecentDevices.FirstOrDefault(x => x.Id == id && x.Lan == lan);
        if (d == null || d.Mac == normalized) return false;
        d.Mac = normalized;
        return true;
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
                    s.BlockedAt ??= [];
                    s.RecentDevices ??= [];
                    foreach (var d in s.RecentDevices)
                    {
                        d.Id ??= "";
                        d.Name ??= "";
                        d.Label ??= "";
                        d.Address ??= "";
                    }
                    s.RecentDevices.RemoveAll(d => d.Id.Length == 0);
                    s.DisplayName = s.DisplayName?.Trim() ?? "";
                    s.UpdateBaseUrl = s.UpdateBaseUrl?.Trim() ?? "";
                    if (s.UpdateChannel is not (UpdateChannels.Stable or UpdateChannels.Beta)) s.UpdateChannel = UpdateChannels.Stable;
                    if (!Enum.IsDefined(s.Theme)) s.Theme = ThemeChoice.System;
                    s.MaxViewers = Math.Clamp(s.MaxViewers, 1, FoxiDesk.Core.Net.HostAgent.MaxSessionsLimit);
                    if (s.Accent is { } a && !Enum.IsDefined(a)) s.Accent = null;
                    if (s.SettingsVersion < CurrentVersion)
                    {
                        // W-6 geçişi (WinForms ile aynı): kullanıcı bilerek seçmediyse Windows kullanıcı adını paylaşma.
                        if (string.Equals(s.DisplayName, Environment.UserName, StringComparison.Ordinal)) s.DisplayName = "";
                        s.SettingsVersion = CurrentVersion;
                    }
                    return s;
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Error("Ayarlar okunamadı, varsayılanlar kullanılıyor", e);
        }
        return new AppSettings { SettingsVersion = CurrentVersion };
    }

    private const int CurrentVersion = 2;

    /// <summary>false iken <see cref="Save"/> diske yazmaz (ekran görüntüsü modu).</summary>
    public static bool Persist { get; set; } = true;

    public void Save()
    {
        if (!Persist) return;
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
    /// Komut satırı: <c>--relay host:port --pin &lt;hex&gt; [--name Ad]</c> veya <c>--lan</c>. Yalnızca bu çalıştırma için
    /// (dosyaya yazılmaz — WinForms ile aynı). Hata varsa mesaj döner.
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
                        ConnectionMode = Services.ConnectionMode.Relay;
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
                        ConnectionMode = Services.ConnectionMode.Lan;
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
