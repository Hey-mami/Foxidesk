using System.Collections.ObjectModel;
using System.Globalization;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

/// <summary>S5-3: oturum araçlarının ana penceredeki eylemleri (IMainActions'a dokunmamak için ayrı arayüz).</summary>
public interface ISessionToolsActions
{
    /// <summary>"Uyandır": kayıtlı MAC'e Wake-on-LAN paketi gönderir.</summary>
    void WakeRecent(RecentItem item);
    /// <summary>Oturum geçmişini diskten yeniden okur.</summary>
    void RefreshHistory();
    void ExportHistory();
    void ClearHistory();
}

/// <summary>"Oturum geçmişi" sayfasında bir satır (yalnızca meta veri).</summary>
public sealed class SessionHistoryItem
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public SessionHistoryItem(SessionRecord r)
    {
        ArgumentNullException.ThrowIfNull(r);
        Record = r;
        Incoming = r.Direction == SessionDirection.Incoming;
        var name = UiText.PeerNameOrNull(r.PeerName);
        Title = name ?? (Incoming ? "Adını paylaşmayan biri" : UiText.FormatId(r.PeerId));
        DirectionText = Incoming ? "Bu bilgisayara bağlandı" : "Siz bağlandınız";
        When = r.Start.ToLocalTime().ToString("d MMM yyyy HH:mm", Tr);
        DurationText = FormatDuration(r.Duration);
        FeaturesText = r.Features.Count == 0 ? "—" : string.Join(", ", r.Features.Select(SessionFeatures.Label));
        Subtitle = $"{DirectionText} · {When} · {DurationText}";
    }

    public SessionRecord Record { get; }
    public bool Incoming { get; }
    public string Title { get; }
    public string DirectionText { get; }
    public string When { get; }
    public string DurationText { get; }
    public string FeaturesText { get; }
    public string Subtitle { get; }

    public static string FormatDuration(TimeSpan d)
    {
        if (d.TotalSeconds < 60) return $"{Math.Max(0, (int)d.TotalSeconds)} sn";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} dk";
        return $"{(int)d.TotalHours} sa {d.Minutes} dk";
    }
}

public sealed partial class MainViewModel
{
    private RelayCommand? _wakeRecentCommand, _exportHistoryCommand, _clearHistoryCommand, _refreshHistoryCommand;

    public ISessionToolsActions? ToolsActions { get; set; }

    public RelayCommand WakeRecentCommand => _wakeRecentCommand ??= new RelayCommand(p =>
    {
        if (p is RecentItem r && r.CanWake) ToolsActions?.WakeRecent(r);
    });

    public RelayCommand ExportHistoryCommand => _exportHistoryCommand ??= new RelayCommand(() => ToolsActions?.ExportHistory(), () => HasHistory);
    public RelayCommand ClearHistoryCommand => _clearHistoryCommand ??= new RelayCommand(() => ToolsActions?.ClearHistory(), () => HasHistory);
    public RelayCommand RefreshHistoryCommand => _refreshHistoryCommand ??= new RelayCommand(() => ToolsActions?.RefreshHistory());

    public ObservableCollection<SessionHistoryItem> History { get; } = [];

    public bool HasHistory => History.Count > 0;

    public void SetHistory(IEnumerable<SessionRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        History.Clear();
        foreach (var r in records) History.Add(new SessionHistoryItem(r));
        OnPropertyChanged(nameof(HasHistory));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
}
