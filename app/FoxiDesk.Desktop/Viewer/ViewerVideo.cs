using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Decode;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>Faz 7: viewer'ın video desteği (Media Foundation H.264 çözücü). Windows 8 öncesi / MF yoksa yalnızca JPEG.</summary>
internal static class ViewerVideo
{
    public static IVideoDecoderFactory? DecoderFactory =>
        OperatingSystem.IsWindowsVersionAtLeast(8) ? MfVideoDecoderFactory.Shared : null;

    /// <summary>HELLO'da ilan edilecek kodekler. MF yoklaması UI iş parçacığını bekletmesin diye arka planda yapılır.</summary>
    public static async Task<ViewerOptions> OptionsAsync()
    {
        var factory = DecoderFactory;
        if (factory == null) return ViewerOptions.Default;
        try
        {
            var codecs = await Task.Run(() => factory.Codecs).ConfigureAwait(false);
            return new ViewerOptions { Codecs = [.. codecs, VideoCodecs.JpegTiles] };
        }
        catch (Exception ex)
        {
            ViewerLog.Error("Video çözücü yoklanamadı; JPEG kullanılacak", ex);
            return ViewerOptions.Default;
        }
    }
}
