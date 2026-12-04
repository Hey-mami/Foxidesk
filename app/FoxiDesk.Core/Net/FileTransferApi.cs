namespace FoxiDesk.Core.Net;

/// <summary>
/// S3-2 dosya aktarımı sonuç kodları: host'un FILE_RESULT nedenleri (docs/protocol.md §4.2) ve viewer'ın yerel kodları.
/// Arayüz kullanıcıya bu koda göre metin gösterir.
/// </summary>
public static class FileTransferReasons
{
    /// <summary>Host kabul etmedi (ör. platform dosya almıyor).</summary>
    public const string Rejected = "rejected";
    /// <summary>Alınan verinin SHA-256'sı teklifle uyuşmuyor; kısmi dosya silindi.</summary>
    public const string HashMismatch = "hash_mismatch";
    /// <summary>Dosya 4 GiB sınırından büyük.</summary>
    public const string TooLarge = "too_large";
    /// <summary>Host'ta disk/G-Ç hatası (veya viewer'da dosya okunamadı).</summary>
    public const string Io = "io";
    /// <summary>Aktarım iptal edildi; kısmi dosya silindi.</summary>
    public const string Cancelled = "cancelled";
    /// <summary>Oturumda dosya aktarımı izni yok.</summary>
    public const string NoPermission = "no_permission";
    /// <summary>Dosya adı güvenli değil (yol, "..", ":", ayrılmış ad, denetim/bidi karakteri…).</summary>
    public const string BadName = "bad_name";
    /// <summary>Oturumda zaten etkin bir aktarım var (v1: oturum başına en fazla 1).</summary>
    public const string Busy = "busy";
    /// <summary>Yalnızca viewer'da: bağlantı aktarım bitmeden kapandı.</summary>
    public const string ConnectionLost = "connection_lost";
}

/// <summary>Gönderim ilerlemesi. <paramref name="Sent"/> gönderilen, <paramref name="Acknowledged"/> host'un onayladığı bayt.</summary>
public sealed record FileTransferProgress(string Name, long Sent, long Acknowledged, long Total);

/// <summary>Gönderim sonucu. <paramref name="Reason"/> başarıda null, aksi hâlde <see cref="FileTransferReasons"/> kodu.</summary>
public sealed record FileTransferResult(string Name, long Size, bool Ok, string? Reason)
{
    /// <summary>S5-2 (indirme): kaydedilen dosyanın tam yolu (başarıda). Gönderimde null.</summary>
    public string? SavedPath { get; init; }

    public static FileTransferResult Fail(string name, long size, string reason) => new(name, size, false, reason);
}
