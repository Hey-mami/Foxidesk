using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Capture;
using FoxiDesk.Windows.Clipboard;
using FoxiDesk.Windows.Files;
using FoxiDesk.Windows.Imaging;
using FoxiDesk.Windows.Input;

namespace FoxiDesk.Windows;

/// <summary>Host oturumu için Windows platform hizmetleri. Onay penceresi arayüzden (<see cref="IConsentPrompt"/>) verilir.</summary>
public sealed class WindowsHostPlatform : IHostPlatform, IDisposable
{
    private readonly Lazy<WinClipboard> _clipboard = new(() => new WinClipboard(), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <param name="localName">
    /// Karşı tarafa HELLO'da (onaydan önce) gönderilen ad. Boş olabilir (W-6: varsayılan boş, ad paylaşılmaz);
    /// Core boş adı "?" olarak gönderir.
    /// </param>
    public WindowsHostPlatform(IConsentPrompt consent, string localName)
    {
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentNullException.ThrowIfNull(localName);
        Consent = consent;
        LocalName = localName;
    }

    public string LocalName { get; }
    public IImageEncoder Encoder { get; } = new GdiJpegEncoder();
    public IInputInjector Input { get; } = new SendInputInjector();
    public IClipboard Clipboard => _clipboard.Value;
    public IConsentPrompt Consent { get; }
    /// <summary>Gelen dosyalar: İndirilenler\&lt;Ürün&gt; (S3-2). Arayüz <see cref="DownloadsFileReceiver.FileSaved"/>'e abone olur.</summary>
    public DownloadsFileReceiver Downloads { get; } = new();
    public IFileReceiver? Files => Downloads;

    public IScreenCapturer CreateCapturer() => ScreenCapturerFactory.Create();

    public void Dispose()
    {
        Input.ReleaseAll();
        if (_clipboard.IsValueCreated) _clipboard.Value.Dispose();
    }
}
