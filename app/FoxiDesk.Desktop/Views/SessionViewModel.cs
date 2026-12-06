using System.Collections.ObjectModel;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

/// <summary>
/// Süren bir host oturumu (bir izleyici): oturum bandındaki satır, kenar çubuğu oturum kartı ve "Bu bilgisayar" sayfası.
/// Karşı tarafın adı yalnızca TextBlock ile gösterilir (W-5).
/// </summary>
public sealed partial class SessionViewModel : ObservableObject
{
    private string _elapsed = "00:00";
    private string? _incomingFile;

    public SessionViewModel(SessionInfo info)
    {
        Info = info;
        // S6-3: domain kimliğiyle doğrulanan kullanıcı (ALAN\kullanıcı) beyan edilen addan önce gelir.
        var name = UiText.PeerNameOrNull(info.DomainUser) ?? UiText.PeerNameOrNull(info.PeerName);
        HasName = name != null;
        PeerName = name ?? "Adını belirtmeyen biri";
        PeerNameInSentence = name ?? "adını belirtmeyen biri";
        Initial = name is { Length: > 0 } ? char.ToUpperInvariant(name[0]).ToString() : "";
        // S5-4: ID, izleyicinin doğrulanmış anahtarından türetilir (ad taklit edilebilir, ID edilemez).
        PeerId = info.PeerId.Length > 0 ? UiText.FormatId(info.PeerId) : "";
        Control = info.Permissions.Control;
        Clipboard = info.Permissions.Clipboard;
        Files = info.Permissions.FileTransfer;
        _fileRead = info.Permissions.FileRead; // S5-2
        Tick(DateTimeOffset.Now);
    }

    public SessionInfo Info { get; }
    public string SessionId => Info.SessionId;
    public string PeerName { get; }
    public string PeerNameInSentence { get; }
    /// <summary>S5-4: "123 456 789" (boş olabilir).</summary>
    public string PeerId { get; }
    public bool HasPeerId => PeerId.Length > 0;
    public bool HasName { get; }
    public string Initial { get; }
    public bool Control { get; }
    public bool Clipboard { get; }
    public bool Files { get; }

    /// <summary>"kontrol ediyor" / "görüntülüyor" (U-9).</summary>
    public string Verb => Control ? "kontrol ediyor" : "görüntülüyor";

    /// <summary>S5-4: yalnızca bu izleyicinin bağlantısını keser (bant satırı).</summary>
    public RelayCommand? DisconnectCommand { get; set; }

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

/// <summary>
/// S5-4: bu bilgisayara bağlı TÜM izleyiciler (PLAN §5 kural 1: bant hepsini listeler). Her satırda o kişinin
/// "Bağlantıyı kes" düğmesi; birden fazla kişi varken "Hepsini kes". UI iş parçacığında kullanılır.
/// </summary>
public sealed class HostSessionsViewModel : ObservableObject
{
    private readonly Action<string> _disconnectOne;
    private string? _incomingFile;

    public HostSessionsViewModel(Action<string> disconnectOne, Action disconnectAll)
    {
        _disconnectOne = disconnectOne;
        DisconnectAllCommand = new RelayCommand(disconnectAll);
    }

    public ObservableCollection<SessionViewModel> Items { get; } = [];

    public int Count => Items.Count;
    public bool Multiple => Items.Count > 1;
    public SessionViewModel? First => Items.Count > 0 ? Items[0] : null;

    /// <summary>"2 kişi bağlı" (tepsi simgesi, ana pencere).</summary>
    public string Summary => Items.Count switch
    {
        0 => "",
        1 => $"{Items[0].PeerName} bağlı",
        _ => $"{Items.Count} kişi bağlı",
    };

    /// <summary>İlk kişiden sonrakiler: "ve 1 kişi daha" (ana pencere kartı); tek kişide null.</summary>
    public string? MoreText => Items.Count > 1 ? $"ve {Items.Count - 1} kişi daha bağlı" : null;

    public RelayCommand DisconnectAllCommand { get; }

    /// <summary>Banttaki geçici dosya bilgisi; null = yok.</summary>
    public string? IncomingFile
    {
        get => _incomingFile;
        set => Set(ref _incomingFile, value);
    }

    public SessionViewModel Add(SessionInfo info)
    {
        var existing = Find(info.SessionId);
        if (existing != null) return existing;
        var vm = new SessionViewModel(info);
        var id = info.SessionId;
        vm.DisconnectCommand = new RelayCommand(() => _disconnectOne(id));
        Items.Add(vm);
        Changed();
        return vm;
    }

    public bool Remove(string sessionId)
    {
        var vm = Find(sessionId);
        if (vm == null) return false;
        Items.Remove(vm);
        Changed();
        return true;
    }

    public void Clear()
    {
        if (Items.Count == 0) return;
        Items.Clear();
        Changed();
    }

    public SessionViewModel? Find(string sessionId) => Items.FirstOrDefault(s => s.SessionId == sessionId);

    public void Tick(DateTimeOffset now)
    {
        foreach (var s in Items) s.Tick(now);
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(Multiple));
        OnPropertyChanged(nameof(First));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(MoreText));
    }
}
