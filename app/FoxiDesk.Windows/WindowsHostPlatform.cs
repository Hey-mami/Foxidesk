using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Capture;
using FoxiDesk.Windows.Clipboard;
using FoxiDesk.Windows.Imaging;
using FoxiDesk.Windows.Input;

namespace FoxiDesk.Windows;

/// <summary>Host oturumu için Windows platform hizmetleri. Onay penceresi arayüzden (<see cref="IConsentPrompt"/>) verilir.</summary>
public sealed class WindowsHostPlatform : IHostPlatform, IDisposable
{
    private readonly Lazy<WinClipboard> _clipboard = new(() => new WinClipboard(), LazyThreadSafetyMode.ExecutionAndPublication);

    public WindowsHostPlatform(IConsentPrompt consent, string localName)
    {
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentException.ThrowIfNullOrWhiteSpace(localName);
        Consent = consent;
        LocalName = localName;
    }

    public string LocalName { get; }
    public IImageEncoder Encoder { get; } = new GdiJpegEncoder();
    public IInputInjector Input { get; } = new SendInputInjector();
    public IClipboard Clipboard => _clipboard.Value;
    public IConsentPrompt Consent { get; }

    public IScreenCapturer CreateCapturer() => ScreenCapturerFactory.Create();

    public void Dispose()
    {
        Input.ReleaseAll();
        if (_clipboard.IsValueCreated) _clipboard.Value.Dispose();
    }
}
