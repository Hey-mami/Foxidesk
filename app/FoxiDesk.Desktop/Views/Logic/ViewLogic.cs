using FoxiDesk.Core.Net;
using FoxiDesk.Core.Protocol;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views.Logic;

/// <summary>
/// ID alanının saf mantığı (§4.2; <see cref="Controls.IdInput"/> bunu kullanır, testler dispatcher'sız çağırır):
/// yazarken 3-3-3 gruplama + imleç koruma, yapıştırmada boşluk/tire/nokta temizliği.
/// </summary>
public static class IdInputLogic
{
    /// <summary>Yapıştırılan metni temizler: ID biçimleri ("482-913-075", "482.913.075") rakamlara iner; IPv4 korunur.</summary>
    public static string CleanPaste(string text, bool allowIp)
    {
        text = text.Trim();
        // S6-4: yerel ağda bilgisayar/DNS adı (ör. MUHASEBE-PC03, pc03.corp.example) olduğu gibi kalır.
        if (allowIp && text.Any(char.IsAsciiLetter) && HostNames.IsValidDnsName(text)) return text;
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        var idLike = text.All(c => char.IsAsciiDigit(c) || c is ' ' or '-' or '.' or ' ')
                     && (!text.Contains('.', StringComparison.Ordinal) || text.Split('.').Length <= 3);
        if (idLike) return digits;
        if (allowIp) return new string(text.Where(c => char.IsAsciiDigit(c) || c is '.' or ':').ToArray());
        return digits;
    }

    /// <summary>
    /// Yazılan metni 3'lü gruplar ve imleci aynı rakamın arkasında tutar. IPv4 (nokta/iki nokta içeren) biçimlenmez.
    /// Değişiklik yoksa null.
    /// </summary>
    public static (string Text, int Caret)? Reformat(string text, int caret)
    {
        if (text.Contains('.', StringComparison.Ordinal) || text.Contains(':', StringComparison.Ordinal)) return null;
        if (text.Any(c => char.IsAsciiLetter(c) || c == '-')) return null; // S6-4: ad yazılıyor, gruplanmaz
        caret = Math.Clamp(caret, 0, text.Length);
        var digitsBefore = text[..caret].Count(char.IsAsciiDigit);
        var formatted = UiText.GroupDigits(text);
        if (formatted == text) return null;
        var pos = 0;
        var seen = 0;
        while (pos < formatted.Length && seen < digitsBefore)
        {
            if (char.IsAsciiDigit(formatted[pos])) seen++;
            pos++;
        }
        return (formatted, pos);
    }
}

/// <summary>
/// "Bu ağdaki cihazlar" listesi (§4.9): yalnızca ID + IP + son görülme (W-6). <see cref="FadeAfter"/> sn duyuru yoksa
/// satır soluk, <see cref="ExpireAfter"/> sn'de listeden düşer; sıralama ID'ye göre (liste her saniye yenilenirken zıplamaz).
/// </summary>
public static class LanDeviceList
{
    public static readonly TimeSpan FadeAfter = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan ExpireAfter = TimeSpan.FromSeconds(30);

    public static List<LanDeviceItem> Build(IEnumerable<LanDevice> devices, DateTimeOffset now, string? ownId = null)
    {
        var live = devices.Where(d => d.Id != ownId && now - d.LastSeen < ExpireAfter).ToList();
        return live
            .OrderBy(d => d.Id, StringComparer.Ordinal)
            .Select(d =>
            {
                var age = now - d.LastSeen;
                // S6-4: ad doğrulanmaz; aynı ad iki cihazda → uyarı (ID ile seçilmeli).
                return new LanDeviceItem(d.Id, d.Endpoint, UiText.Ago(age), age > FadeAfter, d.Name, LanNames.IsDuplicated(live, d));
            })
            .ToList();
    }
}

/// <summary>
/// Art arda ret sayacı (§8 kural 6, YOL-HARITASI §4.3): 3 ret → 10 dk boyunca yeni istekler otomatik reddedilir.
/// Kabul sayacı sıfırlar. Arayüzde bekleme süresini kaldıran bir yol YOKTUR. İş parçacığı güvenli.
/// </summary>
public sealed class ConsentRejectTracker
{
    public const int MaxConsecutiveRejects = 3;
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private int _consecutive;
    private DateTime _until = DateTime.MinValue;

    /// <summary>Bekleme bitişi (UTC); geçmişteyse bekleme yok.</summary>
    public DateTime CooldownUntilUtc
    {
        get
        {
            lock (_gate) return _until;
        }
    }

    public bool IsCoolingDown(DateTime utcNow)
    {
        lock (_gate) return utcNow < _until;
    }

    /// <summary>Kararı kaydeder; bu kayıtla bekleme başladıysa true.</summary>
    public bool Record(bool accepted, DateTime utcNow)
    {
        lock (_gate)
        {
            if (accepted)
            {
                _consecutive = 0;
                return false;
            }
            if (++_consecutive < MaxConsecutiveRejects) return false;
            _consecutive = 0;
            _until = utcNow + Cooldown;
            return true;
        }
    }
}

/// <summary>
/// "Ortak ağ" ipucu (S3-12, design.md "Yerel ağ — ağ yok / ağ değişti"): yerel ağ modunda bağlı ağ Windows'ta "Ortak"
/// olarak işaretliyse keşif çoğunlukla engellenir. Bağlı ağlardan biri Özel/Etki alanı ise keşif o ağda çalışır: ipucu yok.
/// Profil okunamadıysa (null) ipucu gizlenir.
/// </summary>
public static class PublicNetworkHint
{
    public const string Text = "Bu ağ 'Ortak' olarak işaretli. Diğer bilgisayarlar sizi bulamayabilir. Ev veya iş ağıysa Windows'ta 'Özel' yapın.";

    public static bool ShouldShow(bool lanMode, bool hasNetwork, IReadOnlyCollection<NetworkCategory>? connected) =>
        lanMode && hasNetwork && connected is { Count: > 0 }
        && connected.Contains(NetworkCategory.Public)
        && !connected.Any(c => c is NetworkCategory.Private or NetworkCategory.DomainAuthenticated);
}
