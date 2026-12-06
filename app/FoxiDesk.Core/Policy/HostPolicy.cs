using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Policy;

/// <summary>
/// S6-2: merkezi (kurumsal) ilke kaynağı. Windows'ta <c>HKLM\Software\Policies\&lt;Ürün&gt;</c> (Grup İlkesi / Intune
/// buraya yazar; standart kullanıcı yazamaz). Değer yoksa, türü yanlışsa veya okunamıyorsa <c>null</c> döner
/// ("yapılandırılmamış"). Uygulama bu arayüzü platformdan bağımsız kullanır; testlerde <see cref="MemoryPolicySource"/>.
/// </summary>
public interface IPolicySource
{
    /// <summary>DWORD değer; yoksa null.</summary>
    int? GetInt(string name);

    /// <summary>Metin değer (REG_SZ); yoksa null. Boş metin null sayılır.</summary>
    string? GetString(string name);
}

/// <summary>
/// S6-2: ilke değer adları (kayıt defterinde <c>HKLM\Software\Policies\&lt;Ürün&gt;</c> altında). ADMX
/// (<c>deploy/gpo/</c>) ve <c>docs/kurumsal-dagitim.md</c> ile birebir aynı olmalı. Yeni ilke eklemek için:
/// buraya ad ekle → <see cref="HostPolicy"/>'ye özellik + <see cref="HostPolicy.Read"/>'e satır → ADMX/ADML → belge.
/// </summary>
public static class PolicyNames
{
    /// <summary>1: bu bilgisayara gelen tüm bağlantılar kapalı (yalnızca başka bilgisayara bağlanılabilir).</summary>
    public const string DisableIncoming = "DisableIncoming";

    /// <summary>0: katılımsız erişim yasak. 1: izinli (yerel yönetici yine kendisi açar; ilke kendiliğinden AÇMAZ).</summary>
    public const string AllowUnattended = "AllowUnattended";

    /// <summary>0: "Dosya gönderebilir" (karşı taraf bu bilgisayara dosya bırakır) yasak.</summary>
    public const string AllowFileTransfer = "AllowFileTransfer";

    /// <summary>0: "Dosya alabilir" (karşı taraf bu bilgisayardaki dosyalara göz atıp indirir) yasak.</summary>
    public const string AllowFileRead = "AllowFileRead";

    /// <summary>1–4: aynı anda en fazla kişi (kullanıcı ayarının yerine geçer).</summary>
    public const string MaxViewers = "MaxViewers";

    /// <summary>0: sohbet kapalı.</summary>
    public const string AllowChat = "AllowChat";

    /// <summary>0: ekranda çizim kapalı.</summary>
    public const string AllowAnnotation = "AllowAnnotation";

    /// <summary>0: oturum araçları (sistem bilgisi, kilitle, yeniden başlat, MAC) kapalı.</summary>
    public const string AllowSessionTools = "AllowSessionTools";

    /// <summary>0: uzaktan yeniden başlatma kapalı (onaylı oturumda da).</summary>
    public const string AllowRemoteRestart = "AllowRemoteRestart";

    /// <summary>1: yerel ağ duyurusunda bilgisayar adı yayınlanır (S6-4; varsayılan KAPALI).</summary>
    public const string AllowLanNameBroadcast = "AllowLanNameBroadcast";

    /// <summary>S6-3: 1 = domain grubuyla katılımsız erişim açık, 0 = kapalı (yerel ayarı ezer). Okuyan: <c>ManagedPolicy</c>.</summary>
    public const string DomainAuthEnabled = "DomainAuthEnabled";

    /// <summary>S6-3: izinli grupların SID'leri veya <c>ALAN\Grup</c> adları (REG_MULTI_SZ; ADMX'te liste).</summary>
    public const string DomainAuthGroups = "DomainAuthGroups";

    /// <summary>S6-3: 1 = teknisyen cihazı ayrıca izin listesinde olmalı.</summary>
    public const string DomainAuthRequireKnownDevice = "DomainAuthRequireKnownDevice";

    /// <summary>S6-3: 1 = Kerberos yoksa NTLM'e düşülebilir (varsayılan KAPALI, ADR-009; iki uçta ayrı ayrı açılır).</summary>
    public const string DomainAuthAllowNtlm = "DomainAuthAllowNtlm";

    /// <summary>S6-4: 0 = Windows Olay Günlüğü'ne denetim kaydı yazılmaz (varsayılan açık).</summary>
    public const string EventLogEnabled = "EventLogEnabled";

    /// <summary>Kayıt defteri alt anahtarı (HKLM altında): <c>Software\Policies\&lt;Ürün&gt;</c>.</summary>
    public static string RegistrySubKey => $@"Software\Policies\{Brand.ProductName}";
}

/// <summary>
/// S6-2: merkezi ilkelerin anlık görüntüsü. Her özellik <c>null</c> ise "yapılandırılmamış" demektir ve kullanıcının /
/// yerel yöneticinin ayarı geçerlidir. Değer varsa kullanıcı ayarının ÜSTÜNDEDİR (değiştirilemez; arayüz kilitli
/// gösterir). İlkeler yalnızca kısıtlar: hiçbir ilke onay penceresini atlatmaz, gizli mod açmaz (PLAN.md §5).
/// Host tarafında <see cref="Net.HostAgent.Policy"/> ile her gelen bağlantıda yeniden okunur ve orada uygulanır
/// (arayüz yalnızca bilgilendirir; asıl yaptırım Core'dadır).
/// </summary>
public sealed record HostPolicy
{
    /// <summary>Hiçbir ilke yok (yönetilmeyen bilgisayar).</summary>
    public static HostPolicy None { get; } = new();

    public bool? DisableIncoming { get; init; }
    public bool? AllowUnattended { get; init; }
    public bool? AllowFileTransfer { get; init; }
    public bool? AllowFileRead { get; init; }
    /// <summary>1–<see cref="Net.HostAgent.MaxSessionsLimit"/> aralığına sıkıştırılmış.</summary>
    public int? MaxViewers { get; init; }
    public bool? AllowChat { get; init; }
    public bool? AllowAnnotation { get; init; }
    public bool? AllowSessionTools { get; init; }
    public bool? AllowRemoteRestart { get; init; }
    public bool? AllowLanNameBroadcast { get; init; }

    /// <summary>En az bir ilke tanımlı mı (arayüzde "kurumunuz tarafından yönetiliyor" notu).</summary>
    public bool IsManaged => this != None;

    // ── Etkin kararlar (öncelik: ilke > kullanıcı ayarı > varsayılan) ─────────────────────────

    /// <summary>Gelen bağlantı kabul edilebilir mi.</summary>
    public bool IncomingAllowed => DisableIncoming != true;

    /// <summary>Katılımsız erişim kullanılabilir mi (yine yerel yönetici açmalı; varsayılan kapalı).</summary>
    public bool UnattendedAllowed => AllowUnattended != false;

    public bool FileTransferAllowed => AllowFileTransfer != false;
    public bool FileReadAllowed => AllowFileRead != false;
    public bool ChatAllowed => AllowChat != false;
    public bool AnnotationAllowed => AllowAnnotation != false;
    public bool SessionToolsAllowed => AllowSessionTools != false;

    /// <summary>Yeniden başlatma oturum araçlarının parçasıdır: araçlar kapalıysa o da kapalıdır.</summary>
    public bool RemoteRestartAllowed => AllowRemoteRestart != false && SessionToolsAllowed;

    /// <summary>S6-4: bilgisayar adı yayını yalnızca ilke açıkça izin verirse (varsayılan KAPALI).</summary>
    public bool LanNameBroadcastAllowed => AllowLanNameBroadcast == true;

    /// <summary>Etkin eşzamanlı bağlantı sınırı: ilke varsa o, yoksa kullanıcının seçimi (1–4).</summary>
    public int EffectiveMaxViewers(int userChoice) =>
        MaxViewers ?? Math.Clamp(userChoice, 1, Net.HostAgent.MaxSessionsLimit);

    /// <summary>
    /// Host ajanında yaptırım: ilke bir TAVANDIR (ajanın kendi sınırı daha düşükse — ör. servis modu tek oturum — o kalır).
    /// Uygulama kullanıcı ayarı yerine <see cref="EffectiveMaxViewers"/>'ı ajana verir; burada ilke yine üst sınırdır.
    /// </summary>
    public int CapSessions(int agentMax) => MaxViewers is int m ? Math.Min(agentMax, m) : agentMax;

    /// <summary>Onaydaki (veya katılımsız erişimdeki) izinleri ilkeyle kısıtlar. İlke hiçbir izni GENİŞLETMEZ.</summary>
    public Permissions Restrict(Permissions p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return p with
        {
            FileTransfer = p.FileTransfer && FileTransferAllowed,
            FileRead = p.FileRead && FileReadAllowed,
        };
    }

    /// <summary>
    /// Kaynaktan okur. Kaynak null veya okuma hatası: o değer "yapılandırılmamış" sayılır (hata loglanır, içerik yok).
    /// Mantıksal değerler: 0 = kapalı, diğer her sayı = açık. <see cref="MaxViewers"/> 1–4'e sıkıştırılır (0/negatif: yok).
    /// </summary>
    public static HostPolicy Read(IPolicySource? source)
    {
        if (source is null)
            return None;
        var p = new HostPolicy
        {
            DisableIncoming = Bool(source, PolicyNames.DisableIncoming),
            AllowUnattended = Bool(source, PolicyNames.AllowUnattended),
            AllowFileTransfer = Bool(source, PolicyNames.AllowFileTransfer),
            AllowFileRead = Bool(source, PolicyNames.AllowFileRead),
            MaxViewers = Int(source, PolicyNames.MaxViewers) is int m and > 0 ? Math.Min(m, Net.HostAgent.MaxSessionsLimit) : null,
            AllowChat = Bool(source, PolicyNames.AllowChat),
            AllowAnnotation = Bool(source, PolicyNames.AllowAnnotation),
            AllowSessionTools = Bool(source, PolicyNames.AllowSessionTools),
            AllowRemoteRestart = Bool(source, PolicyNames.AllowRemoteRestart),
            AllowLanNameBroadcast = Bool(source, PolicyNames.AllowLanNameBroadcast),
        };
        return p == None ? None : p;
    }

    private static bool? Bool(IPolicySource s, string name) => Int(s, name) is int v ? v != 0 : null;

    private static int? Int(IPolicySource s, string name)
    {
        try
        {
            return s.GetInt(name);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CoreLog.Warn("policy read failed: " + name, ex);
            return null;
        }
    }

    /// <summary>
    /// Arayüz için: tanımlı ilkelerin Türkçe listesi ("Dosya alabilir: kapalı"). Boş liste = yönetilmiyor.
    /// </summary>
    public IReadOnlyList<string> Describe()
    {
        var list = new List<string>();
        void Add(bool? v, string what, string on = "izinli", string off = "kapalı")
        {
            if (v is bool b)
                list.Add($"{what}: {(b ? on : off)}");
        }
        Add(DisableIncoming, "Bu bilgisayara gelen bağlantılar", on: "kapalı", off: "açık");
        Add(AllowUnattended, "Katılımsız erişim", off: "yasak");
        Add(AllowFileTransfer, "Dosya gönderebilir");
        Add(AllowFileRead, "Dosya alabilir");
        if (MaxViewers is int m)
            list.Add($"Aynı anda en fazla kişi: {m}");
        Add(AllowChat, "Sohbet");
        Add(AllowAnnotation, "Ekranda çizim");
        Add(AllowSessionTools, "Oturum araçları");
        Add(AllowRemoteRestart, "Uzaktan yeniden başlatma");
        Add(AllowLanNameBroadcast, "Bilgisayar adını yerel ağda yayınla", on: "açık");
        return list;
    }
}

/// <summary>Bellek içi ilke kaynağı (testler, ekran görüntüsü modu). Ad büyük/küçük harf duyarsız (kayıt defteri gibi).</summary>
public sealed class MemoryPolicySource : IPolicySource
{
    private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);

    public MemoryPolicySource Set(string name, int value)
    {
        _values[name] = value;
        return this;
    }

    public MemoryPolicySource Set(string name, string value)
    {
        _values[name] = value;
        return this;
    }

    public MemoryPolicySource Remove(string name)
    {
        _values.Remove(name);
        return this;
    }

    public int? GetInt(string name) => _values.TryGetValue(name, out var v) && v is int i ? i : null;

    public string? GetString(string name) => _values.TryGetValue(name, out var v) && v is string { Length: > 0 } s ? s : null;
}
