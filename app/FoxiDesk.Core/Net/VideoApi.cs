namespace FoxiDesk.Core.Net;

/// <summary>
/// Faz 7: VIDEO_CONFIG (docs/protocol.md §4). Host bir video akışını başlattığında (ilk kare, çözünürlük/monitör
/// değişimi, kodlayıcının yeniden oluşturulması) gönderilir; ardından ilk VIDEO_FRAME anahtar karedir.
/// </summary>
/// <param name="Codec">Şimdilik yalnızca "h264".</param>
/// <param name="Width">Ekran genişliği (piksel). Çözülen kare bu boyuta kırpılır.</param>
/// <param name="Height">Ekran yüksekliği (piksel).</param>
/// <param name="Profile">"baseline" | "main" | "high".</param>
/// <param name="BitrateBps">Başlangıç bit hızı (bilgi amaçlı; uyarlanabilir kalite sonradan değiştirir).</param>
/// <param name="Hardware">Host donanım kodlayıcı kullanıyor (yalnızca gösterim; eski host göndermezse false).</param>
public sealed record VideoStreamConfig(string Codec, int Width, int Height, string Profile, int BitrateBps, bool Hardware);

/// <summary>Faz 7: VIDEO_FRAME. <see cref="Data"/> Annex-B NAL baytlarıdır (en fazla ~8 MiB).</summary>
public sealed record VideoFrameUpdate(uint FrameNo, bool Keyframe, byte[] Data);

/// <summary>Viewer bağlantı seçenekleri (Faz 7). Varsayılan: yalnızca JPEG karolar (eski davranış).</summary>
public sealed record ViewerOptions
{
    public static readonly ViewerOptions Default = new();

    /// <summary>
    /// Viewer'ın çözebildiği kodekler, tercih sırasıyla (ör. ["h264","jpeg-tiles"]). "jpeg-tiles" listede olmasa da
    /// sona eklenir (yedek her zaman çalışır); bilinmeyen adlar atılır.
    /// </summary>
    public IReadOnlyList<string> Codecs { get; init; } = [Platform.VideoCodecs.JpegTiles];

    /// <summary>
    /// S4-2: katılımsız erişim şifresi (null = normal, onaylı bağlantı). Verilirse HELLO'da <c>caps.unattended</c> ve
    /// ardından iç TLS içinde UNATTENDED_AUTH gönderilir (relay görmez); host onay penceresi açmaz, iki koşul
    /// sağlanmazsa oturum <c>"unattended_denied"</c> ile kapanır. 1–256 karakter. Saklanmaz.
    /// </summary>
    public string? UnattendedPassword { get; init; }

    /// <summary>
    /// S6-3: "Windows hesabımla bağlan" — katılımsız erişimi şifre yerine oturum açmış kullanıcının domain (Kerberos)
    /// kimliğiyle ister (null = kullanılmaz). Verilirse HELLO'da <c>caps.unattended</c> + <c>caps.domainAuth</c>; host
    /// DOMAIN_AUTH_INFO gönderir, belirteçler iç TLS kanal bağıyla üretilir. <see cref="UnattendedPassword"/> ile birlikte
    /// verilemez. Gerçek uygulama: <see cref="NegotiateDomainClient"/>.
    /// </summary>
    public Platform.IDomainAuthClient? DomainAuth { get; init; }
}
