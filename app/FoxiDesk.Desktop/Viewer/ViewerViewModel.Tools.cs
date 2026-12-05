using System.Globalization;
using System.Windows.Input;
using FoxiDesk.Core.Diagnostics;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>S5-3: oturum araçlarının pencereden istediği işlemler (IViewerView'a dokunmamak için ayrı arayüz).</summary>
internal interface IViewerToolsView
{
    /// <summary>"Sistem kısayollarını gönder" açılınca/kapanınca alt düzey klavye kancasını kurar/kaldırır.</summary>
    void SetSystemKeyCapture(bool on);

    /// <summary>Uzak görüntüyü kullanıcının seçtiği yere PNG olarak kaydeder. null: vazgeçildi; hata: istisna.</summary>
    string? SaveScreenshot(string defaultFileName);

    /// <summary>Uzak sistem bilgisini (kopyala düğmeli) bir pencerede gösterir.</summary>
    void ShowSystemInfo(RemoteSystemInfo info, string peerLabel);

    /// <summary>Teknisyene "yeniden başlatılsın mı?" sorar (varsayılan Hayır).</summary>
    bool ConfirmRestart(string peerLabel);
}

public sealed partial class ViewerViewModel
{
    /// <summary>Yeniden başlatmadan sonra ilk denemeye kadar bekleme (bilgisayar kapanırken bağlanmaya çalışılmasın).</summary>
    internal TimeSpan RestartFirstDelay { get; set; } = TimeSpan.FromSeconds(15);
    internal TimeSpan RestartRetryDelay { get; set; } = TimeSpan.FromSeconds(5);
    internal TimeSpan RestartGiveUp { get; set; } = TimeSpan.FromMinutes(10);
    internal TimeSpan RestartAttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);

    private SessionHistoryRecorder? _history;
    private CancellationTokenSource? _restartWait;
    private long _lastBytes;
    private TimeSpan _lastBytesAt;
    private bool _toolsInitialized;

    /// <summary>Oturum geçmişi deposu (null: yazılmaz — örnek kip, testler).</summary>
    internal SessionHistoryStore? History { get; set; }

    /// <summary>Son oturumun geçmiş kaydı (testler için).</summary>
    internal SessionRecord? LastHistoryRecord { get; private set; }

    /// <summary>Host'un bildirdiği MAC (Wake-on-LAN için "son bağlantılar"a yazılır): (hedef ID, MAC).</summary>
    public event Action<string, string>? HostMacReceived;

    private IViewerToolsView? ToolsView => _view as IViewerToolsView;

    private void InitTools()
    {
        if (_toolsInitialized) return;
        _toolsInitialized = true;
        ShortcutCommand = new RelayCommand(p => { if (p is string id) SendShortcut(id); }, p => p is string id && CanSendShortcut(id));
        ScreenshotCommand = new RelayCommand(SaveScreenshot, () => CanScreenshot);
        SystemInfoCommand = new RelayCommand(() => _ = ShowSystemInfoAsync(), () => CanSystemInfo);
        QualityCommand = new RelayCommand(p => { if (p is QualityPreset q) SetQuality(q); }, _ => CanSetQuality);
        RestartCommand = new RelayCommand(() => _ = RestartAsync(), () => CanRestart);
        CancelRestartWaitCommand = new RelayCommand(CancelRestartWait, () => IsRestartWaiting);
        PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ClipboardShared) when ClipboardShared:
                    _history?.Use(SessionFeatures.Clipboard);
                    break;
                case nameof(IsSendingFile) when IsSendingFile:
                    _history?.Use(SessionFeatures.File);
                    break;
                case nameof(State):
                    OnToolsStateChanged();
                    break;
            }
        };
    }

    // ───────────────────────────── Bağlanabilir özellikler ─────────────────────────────

    public ICommand ShortcutCommand { get; private set; } = null!;
    public ICommand ScreenshotCommand { get; private set; } = null!;
    public ICommand SystemInfoCommand { get; private set; } = null!;
    public ICommand QualityCommand { get; private set; } = null!;
    public ICommand RestartCommand { get; private set; } = null!;
    public ICommand CancelRestartWaitCommand { get; private set; } = null!;

    private HostToolsInfo? _hostTools;
    /// <summary>Host'un bildirdiği araçlar (TOOLS_INFO); eski host veya araçsız host: null.</summary>
    public HostToolsInfo? HostTools
    {
        get => _hostTools;
        private set
        {
            if (!Set(ref _hostTools, value)) return;
            OnPropertyChanged(nameof(RestartTip));
            OnPropertyChanged(nameof(SystemInfoTip));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private bool _captureSystemKeys;
    /// <summary>
    /// "Sistem kısayollarını uzak bilgisayara gönder" (varsayılan KAPALI, her pencerede). Açıkken pencere odaktayken
    /// Win, Alt+Tab, Ctrl+Esc, PrtSc… yerel bilgisayar yerine uzak bilgisayara gider.
    /// </summary>
    public bool CaptureSystemKeys
    {
        get => _captureSystemKeys;
        set
        {
            if (!Set(ref _captureSystemKeys, value)) return;
            ToolsView?.SetSystemKeyCapture(value);
            if (value) _history?.Use(SessionFeatures.Shortcuts);
        }
    }

    /// <summary>Kanca tuşu uzağa gönderebilir mi (bağlı + kontrol izni + anahtar açık).</summary>
    internal bool SystemKeyCaptureActive => _captureSystemKeys && IsConnected && _permissions?.Control == true;

    private QualityPreset _qualityPreset = QualityPreset.Balanced;
    public QualityPreset QualityPreset
    {
        get => _qualityPreset;
        private set
        {
            if (!Set(ref _qualityPreset, value)) return;
            OnPropertyChanged(nameof(PresetText));
        }
    }

    public string PresetText => PresetLabel(_qualityPreset);

    private string _bitrateText = "—";
    /// <summary>Gelen veri hızı (ekran + diğer mesajlar), ör. "2,4 Mbit/sn".</summary>
    public string BitrateText { get => _bitrateText; private set => Set(ref _bitrateText, value); }

    private string _fpsText = "—";
    public string FpsText { get => _fpsText; private set => Set(ref _fpsText, value); }

    private bool _isRestartWaiting;
    /// <summary>Uzak bilgisayar yeniden başlıyor; otomatik yeniden bağlanma bekleniyor.</summary>
    public bool IsRestartWaiting
    {
        get => _isRestartWaiting;
        private set
        {
            if (Set(ref _isRestartWaiting, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    private bool _restartPending;

    public bool CanUseShortcuts => IsConnected && _permissions?.Control == true;
    public bool CanLock => CanUseShortcuts && _hostTools?.CanLock == true;
    public bool CanScreenshot => _hasImage && State is ViewerState.Connected;
    public bool CanSystemInfo => IsConnected && _hostTools?.SystemInfo == true;
    public bool CanSetQuality => IsConnected;
    public bool CanRestart => CanUseShortcuts && _hostTools?.CanRestart == true && !_restartPending;

    public string RestartTip => _hostTools?.CanRestart == true ? "Uzak bilgisayarı yeniden başlatır; açılınca otomatik bağlanılır."
        : _permissions is { Control: false } ? "Karşı taraf kontrol izni vermedi."
        : "Karşı taraf uzaktan yeniden başlatmaya izin vermiyor.";

    public string SystemInfoTip => _hostTools?.SystemInfo == true ? "İşletim sistemi, işlemci, bellek, diskler, ekranlar"
        : "Karşı taraf sistem bilgisi paylaşmıyor.";

    public static string PresetLabel(QualityPreset p) => p switch
    {
        QualityPreset.BestQuality => "En iyi kalite",
        QualityPreset.Fastest => "En hızlı",
        _ => "Dengeli",
    };

    public static string PresetHint(QualityPreset p) => p switch
    {
        QualityPreset.BestQuality => "Net görüntü; daha çok veri kullanır",
        QualityPreset.Fastest => "Yavaş bağlantılar için; görüntü daha bulanık",
        _ => "Bağlantıya göre otomatik",
    };

    public bool CanSendShortcut(string id) => RemoteShortcuts.Find(id) is { } s && s.Kind switch
    {
        ShortcutKind.SecureAttention => CanSendSas,
        ShortcutKind.Lock => CanLock,
        _ => CanUseShortcuts,
    };

    // ───────────────────────────── Oturum olayları ─────────────────────────────

    /// <summary>Attach'tan: oturumun araç olaylarına abone olur.</summary>
    private void AttachTools(Attempt a, ViewerSession s)
    {
        InitTools();
        s.HostToolsReceived += info => Post(a, () => OnHostTools(a, info));
        s.QualityStateReceived += q => Post(a, () => { if (!a.Ended) QualityPreset = q.Preset; });
    }

    private void OnHostTools(Attempt a, HostToolsInfo info)
    {
        if (a.Ended) return;
        HostTools = info;
        if (info.MacAddress is { } mac && MacAddress.TryNormalize(mac, out var normalized))
            HostMacReceived?.Invoke(_targetId, normalized);
    }

    /// <summary>OnConsent'ten (kabul): geçmiş kaydını başlatır; seçili kalite tercihini host'a bildirir.</summary>
    private void OnToolsConnected(Attempt a)
    {
        InitTools();
        _restartPending = false;
        _lastBytes = a.Session?.BytesReceived ?? 0;
        _lastBytesAt = _clock.Elapsed;
        if (_request != null)
        {
            _history = new SessionHistoryRecorder(History, SessionDirection.Outgoing, _targetId,
                ViewerText.PeerNameOrNull(a.Session?.PeerName) ?? "", DateTimeOffset.Now);
            _history.Use(SessionFeatures.View);
            if (_permissions?.Control == true) _history.Use(SessionFeatures.Control);
        }
        if (_qualityPreset != QualityPreset.Balanced)
            Enqueue(s => s.SetQualityAsync(_qualityPreset)); // yeniden bağlanınca tercih korunur
        if (_captureSystemKeys) _history?.Use(SessionFeatures.Shortcuts);
        CommandManager.InvalidateRequerySuggested();
    }

    private void OnToolsStateChanged()
    {
        if (State != ViewerState.Connected)
        {
            HostTools = null;
            BitrateText = "—";
        }
        if (State == ViewerState.Ended)
        {
            var reason = CardIsError ? "error" : "closed";
            FinishHistory(reason);
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private void FinishHistory(string reason)
    {
        var h = _history;
        _history = null;
        if (h?.Finish(DateTimeOffset.Now, reason) is { } r) LastHistoryRecord = r;
    }

    /// <summary>UpdateQuality'den (1 sn): FPS ve gelen veri hızı; kalite ipucuna eklenir.</summary>
    private void UpdateToolStats(int fps)
    {
        FpsText = $"{fps} kare/sn";
        if (_current?.Session is { } s && State == ViewerState.Connected)
        {
            var now = _clock.Elapsed;
            var bytes = s.BytesReceived;
            var dt = (now - _lastBytesAt).TotalSeconds;
            if (dt >= 0.5)
            {
                BitrateText = FormatBitrate((bytes - _lastBytes) * 8 / dt);
                _lastBytes = bytes;
                _lastBytesAt = now;
            }
        }
        QualityTip += $"\nVeri hızı: {BitrateText}\nKalite ayarı: {PresetText}";
    }

    public static string FormatBitrate(double bitsPerSecond)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        if (double.IsNaN(bitsPerSecond) || bitsPerSecond < 0) bitsPerSecond = 0;
        return bitsPerSecond >= 1_000_000
            ? (bitsPerSecond / 1_000_000).ToString("0.0", tr) + " Mbit/sn"
            : Math.Round(bitsPerSecond / 1000).ToString("0", tr) + " kbit/sn";
    }

    // ───────────────────────────── Kısayollar ─────────────────────────────

    internal void SendShortcut(string id)
    {
        if (RemoteShortcuts.Find(id) is not { } shortcut || !CanSendShortcut(id)) return;
        switch (shortcut.Kind)
        {
            case ShortcutKind.SecureAttention:
                _history?.Use(SessionFeatures.Sas);
                Enqueue(s => s.SendSasAsync());
                break;
            case ShortcutKind.Lock:
                _history?.Use(SessionFeatures.Lock);
                Enqueue(s => s.LockAsync());
                break;
            default:
                _history?.Use(SessionFeatures.Shortcuts);
                foreach (var (scan, up, ext) in shortcut.Sequence())
                    SendKey(scan, up, ext);
                break;
        }
        _view?.FocusRemote();
    }

    /// <summary>Klavye kancasından: alınan sistem tuşu uzağa gider.</summary>
    internal void SendSystemKey(ushort scan, bool up, bool extended)
    {
        if (!SystemKeyCaptureActive) return;
        SendKey(scan, up, extended);
    }

    // ───────────────────────────── Ekran görüntüsü ─────────────────────────────

    /// <summary>Önerilen dosya adı: &lt;Ürün&gt;-&lt;ID&gt;-yyyyMMdd-HHmmss.png (yalnızca güvenli karakterler).</summary>
    internal string ScreenshotFileName(DateTime now)
    {
        var id = new string(_targetId.Where(char.IsAsciiLetterOrDigit).Take(32).ToArray());
        var product = new string(ViewerText.Product.Where(char.IsAsciiLetterOrDigit).ToArray());
        if (product.Length == 0) product = "ekran";
        return $"{product}-{(id.Length == 0 ? "uzak" : id)}-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.png";
    }

    private void SaveScreenshot()
    {
        if (!CanScreenshot || ToolsView is not { } view) return;
        try
        {
            var path = view.SaveScreenshot(ScreenshotFileName(DateTime.Now));
            if (path == null) return;
            _history?.Use(SessionFeatures.Screenshot);
            ShowToolNotice("Ekran görüntüsü kaydedildi", System.IO.Path.GetFileName(path), error: false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException
                                       or NotSupportedException or ArgumentException)
        {
            ViewerLog.Error("Ekran görüntüsü kaydedilemedi", ex);
            ShowToolNotice("Ekran görüntüsü kaydedilemedi", "Başka bir klasör seçip yeniden deneyin.", error: true);
        }
        _view?.FocusRemote();
    }

    /// <summary>Durum şeridinde kısa bilgi (dosya gönderimi sürüyorsa onu ezmez).</summary>
    private void ShowToolNotice(string text, string detail, bool error)
    {
        if (IsSendingFile) return;
        FileCanRetry = false;
        FileProgress = 0;
        FileText = text;
        FileDetail = detail;
        FileStrip = error ? FileStripKind.Error : FileStripKind.Success;
    }

    // ───────────────────────────── Kalite ─────────────────────────────

    internal void SetQuality(QualityPreset preset)
    {
        if (!CanSetQuality) return;
        QualityPreset = preset;
        _history?.Use(SessionFeatures.Quality);
        Enqueue(s => s.SetQualityAsync(preset));
        _view?.FocusRemote();
    }

    // ───────────────────────────── Sistem bilgisi ─────────────────────────────

    private bool _sysInfoBusy;

    private async Task ShowSystemInfoAsync()
    {
        var a = _current;
        if (_sysInfoBusy || a?.Session is not { } s || !CanSystemInfo) return;
        _sysInfoBusy = true;
        try
        {
            var info = await s.RequestSystemInfoAsync(TimeSpan.FromSeconds(15), a.Cts.Token);
            if (a != _current || a.Ended) return;
            if (info == null)
            {
                ShowToolNotice("Sistem bilgisi alınamadı", "Birkaç saniye sonra yeniden deneyin.", error: true);
                return;
            }
            _history?.Use(SessionFeatures.SystemInfo);
            ToolsView?.ShowSystemInfo(info, PeerLabel);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or System.IO.IOException)
        {
            // Oturum kapandı.
        }
        finally
        {
            _sysInfoBusy = false;
        }
    }

    // ───────────────────────────── Yeniden başlatma ─────────────────────────────

    private async Task RestartAsync()
    {
        var a = _current;
        if (!CanRestart || a?.Session is not { } s || ToolsView is not { } view) return;
        if (!view.ConfirmRestart(PeerLabel)) { _view?.FocusRemote(); return; }
        if (a != _current || a.Ended) return;
        _restartPending = true;
        CommandManager.InvalidateRequerySuggested();
        _history?.Use(SessionFeatures.Restart);
        ShowToolNotice("Yeniden başlatma istendi", "Karşı tarafın onayı bekleniyor…", error: false);
        RestartResult r;
        try
        {
            r = await s.RequestRestartAsync(TimeSpan.FromSeconds(90), a.Cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or System.IO.IOException)
        {
            return;
        }
        finally
        {
            _restartPending = false;
            CommandManager.InvalidateRequerySuggested();
        }
        if (r.Ok || a != _current || a.Ended) return; // tamam: host oturumu "restart" ile kapatır → OnEnded
        if (FileStrip != FileStripKind.Progress) FileStrip = FileStripKind.Hidden;
        ShowToolNotice("Yeniden başlatılmadı", RestartReasonText(r.Reason), error: true);
    }

    public static string RestartReasonText(string? reason) => reason switch
    {
        RestartReasons.Rejected => "Karşı taraf kabul etmedi.",
        RestartReasons.Timeout => "Karşı taraf yanıt vermedi.",
        RestartReasons.NoPermission => "Bu bağlantıda yeniden başlatma izni yok.",
        RestartReasons.Unavailable => "Karşı bilgisayarda şu an onay verecek kimse yok.",
        RestartReasons.Busy => "Zaten bir yeniden başlatma isteği bekliyor.",
        RestartReasons.ConnectionLost => "Bağlantı koptu.",
        _ => "Bir sorun oluştu.",
    };

    /// <summary>
    /// OnEnded'den: host yeniden başlatmayı kabul ettiyse (RESTART_RESULT ok) oturum kapanınca kart "bekleniyor" gösterir
    /// ve aynı istekle (aynı kimlik doğrulama) belirli aralıklarla yeniden bağlanmayı dener. true: işlendi.
    /// </summary>
    private bool TryStartRestartWait(Attempt a)
    {
        if (_closing || _request == null || a.Session?.RestartAccepted != true) return false;
        FinishHistory(SessionToolReasons.Restart);
        Fail(a, "Yeniden başlatılıyor, bekleniyor…",
            "Uzak bilgisayar yeniden başlıyor. Açıldığında otomatik olarak yeniden bağlanılacak.", null, canRetry: false, error: false);
        IsRestartWaiting = true;
        var cts = new CancellationTokenSource();
        _restartWait = cts;
        _ = RestartReconnectLoopAsync(cts);
        return true;
    }

    private async Task RestartReconnectLoopAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var deadline = _clock.Elapsed + RestartGiveUp;
        try
        {
            await Task.Delay(RestartFirstDelay, ct);
            var tries = 0;
            while (!ct.IsCancellationRequested && !_closing && _clock.Elapsed < deadline)
            {
                tries++;
                CardBody = $"Uzak bilgisayar yeniden başlıyor. Açıldığında otomatik olarak yeniden bağlanılacak. (Deneme {tries})";
                ViewerSession? session = null;
                using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    attempt.CancelAfter(RestartAttemptTimeout);
                    try
                    {
                        session = await _request!.Connect(attempt.Token);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex) when (ex is HostKeyChangedException or LanIdMismatchException)
                    {
                        // Kimlik değişti: otomatik devam etme; normal "Yeniden bağlan" yolu uyarıyı gösterir.
                        ViewerLog.Info("Yeniden başlatma sonrası: cihaz kimliği farklı, otomatik bağlanma durdu.");
                        break;
                    }
                    catch (Exception ex)
                    {
                        ViewerLog.Info($"Yeniden başlatma sonrası bağlanılamadı ({ex.GetType().Name}); yeniden denenecek.");
                    }
                }
                if (session != null)
                {
                    if (ct.IsCancellationRequested || _closing)
                    {
                        await SafeDisposeAsync(session);
                        return;
                    }
                    EndRestartWait();
                    var a = new Attempt();
                    _current = a;
                    ResetForAttempt();
                    Attach(a, session);
                    return;
                }
                await Task.Delay(RestartRetryDelay, ct);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (_restartWait == cts) _restartWait = null;
            cts.Dispose();
        }
        if (_closing) return;
        EndRestartWait();
        CardTitle = "Uzak bilgisayar geri gelmedi";
        CardBody = "Bilgisayar açıldıysa ve uygulama çalışıyorsa \"Yeniden bağlan\"a basın.";
        CanReconnect = true;
    }

    private void EndRestartWait()
    {
        IsRestartWaiting = false;
    }

    private void CancelRestartWait()
    {
        if (_restartWait is { } c)
        {
            try { c.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (!IsRestartWaiting) return;
        EndRestartWait();
        CardTitle = "Otomatik bağlanma durduruldu";
        CardBody = "Hazır olduğunda \"Yeniden bağlan\"a basın.";
        CanReconnect = _request != null && !_closing;
    }

    /// <summary>OnClosing'den.</summary>
    private void CloseTools()
    {
        if (_restartWait is { } c)
        {
            try { c.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (_captureSystemKeys) ToolsView?.SetSystemKeyCapture(false);
        FinishHistory("user");
    }

    /// <summary>Örnek kip: araçlar menüsü ekran görüntüsü için.</summary>
    private void ApplyToolsSample()
    {
        InitTools();
        HostTools = new HostToolsInfo(true, true, true, "00-1A-2B-3C-4D-5E");
        BitrateText = "2,4 Mbit/sn";
        FpsText = "24 kare/sn";
    }
}
