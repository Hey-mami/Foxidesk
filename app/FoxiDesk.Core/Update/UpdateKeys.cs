namespace FoxiDesk.Core.Update;

/// <summary>
/// Güncelleme manifest'ini imzalamaya yetkili açık anahtarlar (SPKI DER, base64). Anahtar kimliği (keyId)
/// SHA-256(SPKI)'nin ilk 8 baytıdır ve çalışma anında hesaplanır.
/// <para>
/// Anahtar döndürme: yeni anahtar listeye eklenir, bir sürüm boyunca ikisi birlikte kabul edilir, sonra eski
/// çıkarılır. Bir anahtar sızarsa listeden çıkaran bir sürüm yayınlanır (docs/release.md).
/// </para>
/// <para>
/// ÖZEL ANAHTARLAR REPOYA, CI'A VE SUNUCULARA GİRMEZ (PLAN.md §5 kural 8).
/// </para>
/// </summary>
public static class UpdateKeys
{
    /// <summary>
    /// GELİŞTİRME anahtarı (keyId 6ad8f00239837cd6) — YALNIZCA geliştirme/test sunucuları içindir.
    /// Özel anahtarı geliştiricinin makinesinde repo dışında durur (~/.foxidesk/dev-update-key.pem).
    /// İlk genel sürümden ÖNCE çevrimdışı üretilen üretim anahtarıyla DEĞİŞTİRİLMELİ ve bu satır silinmelidir.
    /// </summary>
    internal const string Development =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEbOM01TUR5rn7st05cdGB7by+iC6KZ3vdzmzvdawDzwQMUHzTtTzcB+2E+43QVKFBLgyEj6KWnKHlFZNCrFPiCw==";

    /// <summary>Uygulamanın kabul ettiği anahtarlar.</summary>
    public static IReadOnlyList<string> Trusted { get; } = [Development];
}
