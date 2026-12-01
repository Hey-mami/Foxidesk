using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// SÖZLEŞME (Ajan A ↔ Ajan B): Ana pencere bir viewer oturumu başlatmak istediğinde bunu doldurur ve
/// <c>new Viewer.ViewerWindow(request).Show()</c> çağırır. Bağlantı yöntemi (relay / yerel ağ) Connect içinde gizlidir.
/// </summary>
/// <param name="TargetLabel">Pencere başlığında ilk anda gösterilecek hedef (ID veya IP).</param>
/// <param name="Connect">ViewerConnector.ConnectAsync / ConnectLanAsync çağrısı; HostKeyChangedException, RelayException, LanIdMismatchException fırlatabilir.</param>
/// <param name="TrustNewKeyAndRetry">Kimlik değişti uyarısında kullanıcı "güven" derse çağrılır (IKnownHosts.Trust), sonra yeniden bağlanılır.</param>
/// <param name="ClipboardFactory">Viewer'ın yerel panosu (pano anahtarı açılınca oluşturulur).</param>
public sealed record ViewerRequest(
    string TargetLabel,
    Func<CancellationToken, Task<ViewerSession>> Connect,
    Action<string, byte[]> TrustNewKeyAndRetry,
    Func<FoxiDesk.Core.Platform.IClipboard> ClipboardFactory);
