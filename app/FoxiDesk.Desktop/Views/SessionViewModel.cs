using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

/// <summary>
/// Süren host oturumu: oturum bandı (her monitör), kenar çubuğu oturum kartı ve "Bu bilgisayar" sayfası aynı nesneyi gösterir.
/// Karşı tarafın adı yalnızca TextBlock ile gösterilir (W-5).
/// </summary>
public sealed partial class SessionViewModel : ObservableObject
{
    private string _elapsed = "00:00";
    private string? _incomingFile;

    public SessionViewModel(SessionInfo info)
    {
        Info = info;
        var name = UiText.PeerNameOrNull(info.PeerName);
        HasName = name != null;
        PeerName = name ?? "Adını belirtmeyen biri";
        PeerNameInSentence = name ?? "adını belirtmeyen biri";
        Initial = name is { Length: > 0 } ? char.ToUpperInvariant(name[0]).ToString() : "";
        Control = info.Permissions.Control;
        Clipboard = info.Permissions.Clipboard;
        Files = info.Permissions.FileTransfer;
        _fileRead = info.Permissions.FileRead; // S5-2
        Tick(DateTimeOffset.Now);
    }

    public SessionInfo Info { get; }
    public string PeerName { get; }
    public string PeerNameInSentence { get; }
    public bool HasName { get; }
    public string Initial { get; }
    public bool Control { get; }
    public bool Clipboard { get; }
    public bool Files { get; }

    /// <summary>"kontrol ediyor" / "görüntülüyor" (U-9).</summary>
    public string Verb => Control ? "kontrol ediyor" : "görüntülüyor";

    public string Elapsed
    {
        get => _elapsed;
        private set => Set(ref _elapsed, value);
    }

    /// <summary>Banttaki geçici dosya bilgisi ("Dosya alındı: rapor.xlsx"); null = yok.</summary>
    public string? IncomingFile
    {
        get => _incomingFile;
        set => Set(ref _incomingFile, value);
    }

    public void Tick(DateTimeOffset now)
    {
        var t = now - Info.StartedAt;
        Elapsed = UiText.FormatDuration(t < TimeSpan.Zero ? TimeSpan.Zero : t);
    }
}
