namespace FoxiDesk.Core.Platform;

// ─────────────────────────────────────────────────────────────────────────────
// SÖZLEŞME (Faz 7, S4-1): video kodlama/çözme. Core platformdan bağımsız kalır; Media Foundation uygulamaları
// FoxiDesk.Windows/Encode ve /Decode altındadır. Değiştirmeden önce iki tarafı da güncelle.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>HELLO <c>caps.codecs</c> içindeki kodek adları (docs/protocol.md §4).</summary>
public static class VideoCodecs
{
    /// <summary>H.264 (Annex-B) — VIDEO_CONFIG + VIDEO_FRAME.</summary>
    public const string H264 = "h264";
    /// <summary>64×64 karo farkı + JPEG — TILES. Her iki tarafta da her zaman desteklenir (yedek).</summary>
    public const string JpegTiles = "jpeg-tiles";
}

/// <summary>Kodlayıcı başlangıç ayarları. Genişlik/yükseklik ekran boyutudur; tek sayılar kodlayıcı içinde çifte yuvarlanır.</summary>
/// <param name="BitrateBps">Ortalama bit hızı (CBR), bit/sn.</param>
/// <param name="Fps">Hedef kare hızı tavanı (zaman damgaları ve GOP hesabı için). Kodlayıcı kendi tavanına kırpabilir
/// (S7 P7: donanım 60, yazılım 30).</param>
/// <param name="GopSeconds">Anahtar kare aralığı (saniye). S7 (P4): varsayılan 600 sn ≈ "sonsuz": anahtar kare yalnızca
/// akış başında ve istek üzerine (KEYFRAME_REQ / monitör değişimi) üretilir. Kodlayıcı reddederse daha kısa değer dener.</param>
public sealed record VideoEncoderSettings(int Width, int Height, int BitrateBps, int Fps, double GopSeconds = 600.0);

/// <summary>Kodlanmış bir kare: Annex-B NAL baytları (başlangıç kodlarıyla; anahtar karede SPS/PPS dahil).</summary>
public sealed record EncodedVideo(byte[] AnnexB, bool Keyframe);

/// <summary>Kodlayıcı oluşturulamadı veya çalışırken bozuldu. Host JPEG karolara düşer.</summary>
public sealed class VideoCodecException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Tek bir video akışının kodlayıcısı. Tüm çağrılar aynı (oturumun yakalama) iş parçacığından, sırayla yapılır.
/// Hata durumunda <see cref="VideoCodecException"/> fırlatır.
/// <para>S7 (P7): iki aşamalı kullanım — <see cref="Stage"/> paylaşılan ekran tamponu kilitliyken kareyi kodlayıcının
/// kendi tamponuna (artımlı) hazırlar; <see cref="EncodeStaged"/> kilit dışında kodlar (yavaş kodlama yakalamayı ve
/// diğer izleyicileri bekletmez). <see cref="Encode"/> ikisinin tam kare kısayoludur.</para>
/// </summary>
public interface IVideoEncoder : IDisposable
{
    /// <summary>Kodek adı (<see cref="VideoCodecs"/>).</summary>
    string Codec { get; }
    /// <summary>Donanım kodlayıcı mı (yalnızca ölçüm/gösterim için).</summary>
    bool IsHardware { get; }
    /// <summary>"baseline" | "main" | "high".</summary>
    string Profile { get; }
    int Width { get; }
    int Height { get; }
    /// <summary>Şu anki bit hızı (bit/sn).</summary>
    int BitrateBps { get; }
    /// <summary>Bit hızını çalışırken değiştirir (uyarlanabilir kalite). Desteklenmiyorsa sessizce yok sayabilir.</summary>
    void SetBitrate(int bitrateBps);
    /// <summary>
    /// BGRA (<see cref="Width"/>×<see cref="Height"/>, satır aralığı <paramref name="stride"/>) kareyi kodlar.
    /// Kodlayıcı bu girdi için (henüz) çıktı vermezse null döner.
    /// </summary>
    EncodedVideo? Encode(ReadOnlySpan<byte> bgra, int stride, bool forceKeyframe);
    /// <summary>
    /// S7 (P7): BGRA kareyi kodlayıcının kalıcı girdi tamponuna hazırlar. <paramref name="dirty"/> null ise tüm kare;
    /// aksi hâlde yalnızca son <see cref="Stage"/>'den beri değişen bölgeler dönüştürülür (ilk çağrıda her zaman tüm kare).
    /// Kaynak tampon yalnızca bu çağrı süresince okunur.
    /// </summary>
    void Stage(ReadOnlySpan<byte> bgra, int stride, IReadOnlyList<PixelRect>? dirty);
    /// <summary>S7 (P7): son hazırlanan kareyi kodlar (kaynak tampon kilidi gerekmez). Çıktı henüz yoksa null.</summary>
    EncodedVideo? EncodeStaged(bool forceKeyframe);
}

public interface IVideoEncoderFactory
{
    /// <summary>Bu makinede kullanılabilen kodekler (tercih sırasıyla). Boş olabilir.</summary>
    IReadOnlyList<string> Codecs { get; }
    /// <exception cref="VideoCodecException">Kodlayıcı oluşturulamadı.</exception>
    IVideoEncoder Create(string codec, VideoEncoderSettings settings);
}

/// <summary>
/// Çözülmüş kare: BGRA32 (alfa önemsiz), boyut VIDEO_CONFIG'teki ekran boyutudur. S7 (P6): <c>Bgra</c> tamponu
/// çözücüye aittir ve yeniden kullanılabilir — yalnızca bir sonraki <see cref="IVideoDecoder.Decode"/> (veya Dispose)
/// çağrısına kadar geçerlidir; saklamak isteyen kopyalar.
/// </summary>
public sealed record DecodedVideo(int Width, int Height, int Stride, byte[] Bgra);

/// <summary>Viewer tarafı çözücü. Çağrılar tek bir (çözme) iş parçacığından, sırayla yapılır (UI iş parçacığı değil).</summary>
public interface IVideoDecoder : IDisposable
{
    /// <summary>
    /// Annex-B kareyi çözer; çıktı henüz yoksa null. Bozuk veri/çözücü hatasında <see cref="VideoCodecException"/>.
    /// Dönen tampon bir sonraki çağrıya kadar geçerlidir (bkz. <see cref="DecodedVideo"/>).
    /// </summary>
    DecodedVideo? Decode(ReadOnlySpan<byte> annexB, bool keyframe);
    /// <summary>Donanım çözücü mü (yalnızca gösterim için).</summary>
    bool IsHardware { get; }
}

public interface IVideoDecoderFactory
{
    /// <summary>Bu makinede çözülebilen kodekler (tercih sırasıyla). Boş olabilir.</summary>
    IReadOnlyList<string> Codecs { get; }
    /// <exception cref="VideoCodecException">Çözücü oluşturulamadı.</exception>
    IVideoDecoder Create(string codec, int width, int height);
}
