using System.Globalization;
using System.Text;
using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>Ölçüm panelinin bir satırı (etiket + değer).</summary>
public sealed record MetricRow(string Label, string Value);

/// <summary>
/// S7 (P1): bir saniyelik ölçüm özeti — viewer'ın kendi ölçümleri + host'un son VIDEO_STATS'ı. Yalnızca sayılar.
/// </summary>
internal sealed record MetricsSnapshot(
    double ElapsedSeconds,
    VideoStats? Host,
    double? RttMs,
    double QueueAvgMs,
    double DecodeAvgMs,
    double DecodeMaxMs,
    double RenderAvgMs,
    int FramesShown,
    int FramesArrived,
    int Dropped,
    long ReceivedBps,
    bool? DecoderHardware,
    string Codec)
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public const string CsvHeader =
        "sure_sn,kodlama_ort_ms,kodlama_max_ms,rtt_ms,kuyruk_ms,cozme_ort_ms,cozme_max_ms,cizim_ort_ms," +
        "fps_gosterilen,fps_gelen,fps_gonderilen,alinan_kbit,gonderilen_kbit,hedef_kbit,dusen_viewer,atlanan_host," +
        "ucusta_max,pencere,anahtar,kare_bayt,kodlayici_donanim,cozucu_donanim,kodek";

    /// <summary>Panel satırları (Türkçe).</summary>
    public IReadOnlyList<MetricRow> Rows()
    {
        var h = Host;
        var rows = new List<MetricRow>
        {
            new("Kodlayıcı", h is null ? "Bilinmiyor (eski sürüm)" : !h.Video ? "JPEG karolar" : h.HardwareEncoder ? "H.264 · donanım" : "H.264 · yazılım"),
            new("Kodlama (karşı taraf)", h is null || h.EncodeAvgUs == 0 && h.EncodeMaxUs == 0 ? "—"
                : $"{Ms(h.EncodeAvgUs / 1000.0)} ort · {Ms(h.EncodeMaxUs / 1000.0)} en çok"),
            new("Ağ (gidiş-dönüş)", (RttMs is double r ? Ms(r) : "Ölçülüyor…") + (h is { RttMs: >= 0 } ? $" · taban {h.RttMs} ms" : "")),
            new("Bekleme (çözme öncesi)", Ms(QueueAvgMs)),
            new("Çözme", $"{Ms(DecodeAvgMs)} ort · {Ms(DecodeMaxMs)} en çok" + (DecoderHardware is bool hw ? (hw ? " · donanım" : " · yazılım") : "")),
            new("Çizim", Ms(RenderAvgMs)),
            new("Kare hızı", $"{FramesShown} gösterilen · {(h is null ? "—" : h.Fps.ToString(Tr))} gönderilen"),
            new("Veri hızı", Mbit(ReceivedBps) + (h is null ? "" : $" · hedef {Mbit(h.TargetBitrateBps)}")),
            new("Düşen kare", $"{Dropped} viewer · {(h is null ? "—" : h.Skipped.ToString(Tr))} bekleyen (host)"),
            new("Uçuştaki kare", h is null ? "—" : $"en çok {h.InFlightMax} / pencere {h.Window}"),
            new("Anahtar kare", h is null ? "—" : h.Keyframes.ToString(Tr)),
        };
        return rows;
    }

    /// <summary>CSV satırı (yalnızca sayılar; ondalık ayırıcı nokta).</summary>
    public string CsvLine()
    {
        var h = Host;
        var inv = CultureInfo.InvariantCulture;
        string F(double v) => v.ToString("0.###", inv);
        string I(long v) => v.ToString(inv);
        var sb = new StringBuilder();
        sb.Append(F(ElapsedSeconds)).Append(',')
          .Append(h is null ? "" : F(h.EncodeAvgUs / 1000.0)).Append(',')
          .Append(h is null ? "" : F(h.EncodeMaxUs / 1000.0)).Append(',')
          .Append(RttMs is double r ? F(r) : "").Append(',')
          .Append(F(QueueAvgMs)).Append(',')
          .Append(F(DecodeAvgMs)).Append(',')
          .Append(F(DecodeMaxMs)).Append(',')
          .Append(F(RenderAvgMs)).Append(',')
          .Append(I(FramesShown)).Append(',')
          .Append(I(FramesArrived)).Append(',')
          .Append(h is null ? "" : I(h.Fps)).Append(',')
          .Append(I(ReceivedBps / 1000)).Append(',')
          .Append(h is null ? "" : I(h.SentBitrateBps / 1000)).Append(',')
          .Append(h is null ? "" : I(h.TargetBitrateBps / 1000)).Append(',')
          .Append(I(Dropped)).Append(',')
          .Append(h is null ? "" : I(h.Skipped)).Append(',')
          .Append(h is null ? "" : I(h.InFlightMax)).Append(',')
          .Append(h is null ? "" : I(h.Window)).Append(',')
          .Append(h is null ? "" : I(h.Keyframes)).Append(',')
          .Append(h is null ? "" : I(h.AvgFrameBytes)).Append(',')
          .Append(h is null ? "" : h.HardwareEncoder ? "1" : "0").Append(',')
          .Append(DecoderHardware is bool d ? (d ? "1" : "0") : "").Append(',')
          .Append(Codec == "h264" ? "h264" : "jpeg");
        return sb.ToString();
    }

    private static string Ms(double ms) => ms.ToString(ms < 10 ? "0.0" : "0", Tr) + " ms";

    private static string Mbit(long bps) => (bps / 1_000_000.0).ToString("0.0", Tr) + " Mbit/sn";
}

/// <summary>
/// S7 (P1): viewer tarafı ölçüm toplayıcı (Ctrl+Shift+D paneli). Ağ, çözme ve UI iş parçacıklarından çağrılır (kilitli).
/// Yalnızca süreler ve sayaçlar tutulur — ekran içeriği yok.
/// </summary>
internal sealed class ViewerMetrics
{
    private readonly Lock _lock = new();
    private TimeSpan _windowStart = TimeSpan.MinValue;
    private int _arrived, _decoded, _rendered, _dropped;
    private double _queueSum, _decodeSum, _decodeMax, _renderSum;
    private long _bytes;
    private VideoStats? _host;

    /// <summary>Ağdan bir görüntü karesi geldi.</summary>
    public void OnArrived(int bytes)
    {
        lock (_lock)
        {
            _arrived++;
            _bytes += Math.Max(0, bytes);
        }
    }

    /// <summary>Bir video karesi çözüldü (<paramref name="queueMs"/>: gelişten çözme başlangıcına bekleme).</summary>
    public void OnDecoded(double queueMs, double decodeMs)
    {
        lock (_lock)
        {
            _decoded++;
            _queueSum += Math.Max(0, queueMs);
            _decodeSum += Math.Max(0, decodeMs);
            _decodeMax = Math.Max(_decodeMax, decodeMs);
        }
    }

    /// <summary>Bir kare ekrana uygulandı (UI kopyası; <paramref name="renderMs"/>: çözmeden bitmap'e kadar).</summary>
    public void OnRendered(double renderMs)
    {
        lock (_lock)
        {
            _rendered++;
            _renderSum += Math.Max(0, renderMs);
        }
    }

    /// <summary>Çözülen bir kare çizilmeden yenisiyle değiştirildi (eski kare atlandı).</summary>
    public void OnDropped()
    {
        lock (_lock) _dropped++;
    }

    public void OnHostStats(VideoStats stats)
    {
        lock (_lock) _host = stats;
    }

    /// <summary>Son çağrıdan bu yana özet; sayaçlar sıfırlanır (host ölçümü korunur).</summary>
    public MetricsSnapshot Take(TimeSpan now, TimeSpan? rtt, bool? decoderHardware, string codec)
    {
        lock (_lock)
        {
            double span = _windowStart == TimeSpan.MinValue ? 1 : Math.Max(0.001, (now - _windowStart).TotalSeconds);
            var snap = new MetricsSnapshot(
                now.TotalSeconds,
                _host,
                rtt?.TotalMilliseconds,
                _decoded == 0 ? 0 : _queueSum / _decoded,
                _decoded == 0 ? 0 : _decodeSum / _decoded,
                _decodeMax,
                _rendered == 0 ? 0 : _renderSum / _rendered,
                (int)Math.Round(_rendered / span),
                (int)Math.Round(_arrived / span),
                _dropped,
                (long)(_bytes * 8 / span),
                decoderHardware,
                codec);
            _windowStart = now;
            _arrived = _decoded = _rendered = _dropped = 0;
            _queueSum = _decodeSum = _decodeMax = _renderSum = 0;
            _bytes = 0;
            return snap;
        }
    }
}
