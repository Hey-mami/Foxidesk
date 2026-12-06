using System.IO;
using System.Windows.Input;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>
/// S7 (P1): Ctrl+Shift+D ölçüm paneli — kodlama/ağ/çözme/çizim süreleri, kare hızı, veri hızı, düşen kareler, kodlayıcı.
/// Host ölçümleri VIDEO_STATS'tan (yalnızca sayılar) gelir. İsteğe bağlı CSV kaydı yalnızca sayıları yazar
/// (%AppData%\Ürün\olcumler\); ekran içeriği, ad veya ID yazılmaz.
/// </summary>
public sealed partial class ViewerViewModel
{
    internal readonly ViewerMetrics Metrics = new();
    private string? _csvPath;

    private bool _showMetrics;
    /// <summary>Ölçüm paneli açık mı (Ctrl+Shift+D).</summary>
    public bool ShowMetrics
    {
        get => _showMetrics;
        set
        {
            if (!Set(ref _showMetrics, value)) return;
            if (value) UpdateMetrics();
        }
    }

    private IReadOnlyList<MetricRow> _metricRows = [];
    public IReadOnlyList<MetricRow> MetricRows { get => _metricRows; private set => Set(ref _metricRows, value); }

    private string _metricsCsvText = "CSV kaydı kapalı";
    public string MetricsCsvText { get => _metricsCsvText; private set => Set(ref _metricsCsvText, value); }

    private string _metricsCsvButton = "CSV kaydını başlat";
    public string MetricsCsvButton { get => _metricsCsvButton; private set => Set(ref _metricsCsvButton, value); }

    public const string MetricsTip = "Ölçüm paneli (Ctrl+Shift+D)";

    private ICommand? _toggleMetricsCommand, _toggleCsvCommand;
    public ICommand ToggleMetricsCommand => _toggleMetricsCommand ??= new RelayCommand(ToggleMetrics);
    public ICommand ToggleCsvCommand => _toggleCsvCommand ??= new RelayCommand(ToggleCsv);

    /// <summary>Ctrl+Shift+D: paneli aç/kapat.</summary>
    internal void ToggleMetrics() => ShowMetrics = !ShowMetrics;

    private void AttachMetrics(ViewerSession s) => s.VideoStatsReceived += Metrics.OnHostStats;

    /// <summary>Saniyede bir (kalite zamanlayıcısı): özet al, panel açıksa göster, CSV açıksa yaz.</summary>
    private void UpdateMetrics()
    {
        if (_sampleMetrics) return;
        var session = _current?.Session;
        var snap = Metrics.Take(_clock.Elapsed, session?.RoundTripTime, _current?.Video?.DecoderAvailable == true ? _current.Video.DecoderIsHardware : null,
                                session?.Codec ?? "jpeg-tiles");
        if (_showMetrics) MetricRows = snap.Rows();
        if (_csvPath is { } path)
        {
            try { File.AppendAllText(path, snap.CsvLine() + Environment.NewLine); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ViewerLog.Error("Ölçüm CSV'si yazılamadı", e);
                StopCsv("CSV yazılamadı");
            }
        }
    }

    private void ToggleCsv()
    {
        if (_csvPath != null)
        {
            StopCsv("CSV kaydı durdu: " + Path.GetFileName(_csvPath));
            return;
        }
        if (_sampleMetrics) return;
        try
        {
            var dir = Path.Combine(AppPaths.DataDir, "olcumler");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"olcum-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            File.WriteAllText(path, MetricsSnapshot.CsvHeader + Environment.NewLine);
            _csvPath = path;
            MetricsCsvText = "Kaydediliyor: " + Path.GetFileName(path);
            MetricsCsvButton = "CSV kaydını durdur";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ViewerLog.Error("Ölçüm CSV'si açılamadı", e);
            MetricsCsvText = "CSV dosyası açılamadı";
        }
    }

    private void StopCsv(string text)
    {
        _csvPath = null;
        MetricsCsvText = text;
        MetricsCsvButton = "CSV kaydını başlat";
    }

    private bool _sampleMetrics;

    /// <summary>Ekran görüntüsü örneği: panel açık, örnek sayılarla (ağ yok).</summary>
    internal void ApplyMetricsSample()
    {
        _sampleMetrics = true;
        var host = new VideoStats(true, true, 60, 4200, 8900, 6_400_000, 8_000_000, 2, 0, 5, 4, 31, 13_300);
        MetricRows = new MetricsSnapshot(12, host, 38, 0.6, 3.4, 7.9, 1.8, 58, 60, 1, 6_250_000, false, "h264").Rows();
        MetricsCsvText = "Kaydediliyor: olcum-20261206-101500.csv";
        MetricsCsvButton = "CSV kaydını durdur";
        _showMetrics = true;
        OnPropertyChanged(nameof(ShowMetrics));
    }
}
