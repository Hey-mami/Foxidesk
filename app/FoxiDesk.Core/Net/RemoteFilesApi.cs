namespace FoxiDesk.Core.Net;

/// <summary>S5-2: göz atma / indirme ret nedenleri (FS_LIST.reason, FS_END.reason). Viewer bunları metne çevirir.</summary>
public static class RemoteFileReasons
{
    /// <summary>Oturumda "Dosya alabilir" izni yok (veya host oturum sırasında kapattı).</summary>
    public const string NoPermission = "no_permission";
    /// <summary>Yol yok, gizli/sistem öğesi veya hariç tutulmuş bir yol (hangisi olduğu söylenmez).</summary>
    public const string NotFound = "not_found";
    /// <summary>Yol kurallara uymuyor (.., :, \, ayrılmış ad, çok uzun…).</summary>
    public const string BadPath = "bad_path";
    /// <summary>Yolda bir bağlantı (symlink/junction) var: izlenmez.</summary>
    public const string Link = "link";
    /// <summary>Klasör beklenirken dosya ya da dosya beklenirken klasör.</summary>
    public const string WrongType = "wrong_type";
    /// <summary>Dosya 4 GiB'tan büyük.</summary>
    public const string TooLarge = "too_large";
    /// <summary>Okuma/yazma hatası (erişim reddedildi, dosya kullanımda, okurken küçüldü, yerel disk dolu…).</summary>
    public const string Io = "io";
    /// <summary>Aynı anda yalnızca bir listeleme ve bir indirme.</summary>
    public const string Busy = "busy";
    /// <summary>İndirme iptal edildi (viewer veya host kullanıcısı).</summary>
    public const string Cancelled = "cancelled";
    /// <summary>Host bu sürümde/kipte (ör. servis modu) dosya göz atmayı desteklemiyor.</summary>
    public const string Unsupported = "unsupported";
    /// <summary>Yalnızca viewer'da: alınan verinin SHA-256'sı host'un bildirdiğiyle uyuşmuyor; dosya silindi.</summary>
    public const string HashMismatch = "hash_mismatch";
    /// <summary>Yalnızca viewer'da: bağlantı koptu.</summary>
    public const string ConnectionLost = "connection_lost";
    /// <summary>Yalnızca viewer'da: host zamanında yanıt vermedi.</summary>
    public const string Timeout = "timeout";
}

/// <summary>S5-2: uzak klasördeki bir öğe. <see cref="Label"/> yalnızca kök listesinde (ör. "Yerel Disk (C:)").</summary>
/// <param name="Name">Güvenli ad (FileNameRules); yol parçası olarak kullanılabilir.</param>
/// <param name="IsLink">Bağlantı (symlink/junction): açılamaz, indirilemez.</param>
public sealed record RemoteEntry(string Name, bool IsDirectory, long Size, DateTimeOffset? Modified, bool IsLink, string? Label);

/// <param name="Path">Listelenen uzak yol ("" = kökler).</param>
/// <param name="Truncated">Öğe sınırı (5000) aşıldı; liste eksik.</param>
public sealed record RemoteListing(string Path, IReadOnlyList<RemoteEntry> Entries, bool Truncated);

/// <summary>S5-2: listeleme başarısız. <see cref="Reason"/>: <see cref="RemoteFileReasons"/> kodu.</summary>
public sealed class RemoteFileException(string reason) : Exception("Uzak dosya işlemi başarısız: " + reason)
{
    public string Reason { get; } = reason;
}
