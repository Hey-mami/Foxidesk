using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Windows.Input;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>Viewer penceresinin durumu (design §5.5).</summary>
public enum ViewerState
{
    Connecting,
    AwaitingConsent,
    Connected,
    Ended,
}

/// <summary>Durum şeridi (dosya gönderimi) türü.</summary>
public enum FileStripKind
{
    Hidden,
    Progress,
    Success,
    Error,
}

/// <summary>Monitör listesindeki öğe. Metin yalnızca sayı/boyut içerir (karşı tarafın monitör adı gösterilmez).</summary>
public sealed record MonitorItem(int Index, string Text);

/// <summary>Pencerenin ViewModel'den istediği görünüm işlemleri (uzak yüzey, iletişim kutuları).</summary>
internal interface IViewerView
{
    /// <summary>Ağ iş parçacığından çağrılır; UI uygulamasını bekler (geri basınç).</summary>
    void ApplyTiles(TileUpdate update);
    /// <summary>
    /// S7 (P6): UI iş parçacığında; video posta kutusundaki en son kareyi (birikmiş değişen bölgeleriyle) yüzeye çizer.
    /// Çizildiyse true; <paramref name="latency"/> = çözme bitişinden çizime geçen süre.
    /// </summary>
    bool DrawVideo(LatestFrameBuffer frames, out TimeSpan latency);
    void SetRemoteCursor(CursorState state);
    void SetInputEnabled(bool on);
    void SetKeyboardMode(ViewerKeyboardMode mode);
    void SetFitToWindow(bool fit);
    void ReleaseAllInput();
    void FocusRemote();
    Task<bool> AskTrustNewKeyAsync(HostKeyChangedException ex);
    void ToggleFullscreen();
    string? ChooseFile();
    void CloseWindow();
}

/// <summary>
/// Viewer oturumunun yönetimi (WinForms <c>ViewerForm</c>'un aktarımı). Ağ işlemleri arka planda, arayüz güncellemeleri
/// dağıtıcı (Dispatcher) üzerinden. Giden girdi mesajları deneme başına tek bir kuyruktan sırayla gönderilir
/// (UI iş parçacığı hiçbir zaman ağ için beklemez). "Yeniden bağlan" her seferinde yeni bir deneme (kuyruk + iptal) açar.
/// </summary>
public sealed partial class ViewerViewModel : ObservableObject
{
    private readonly ViewerRequest? _request;
    private readonly Dispatcher _dispatcher;
    private readonly FrameRateCounter _fps = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _qualityTimer;
    private readonly DispatcherTimer _fileDismissTimer;
    private IViewerView? _view;

    private volatile Attempt? _current;
    private string _targetId;
    private Permissions? _permissions;
    private volatile IClipboard? _clipboard;
    /// <summary>
    /// Teknisyenin "Panoyu paylaş" anahtarı (W-1). Her oturumda KAPALI başlar; host'un pano izni tek başına yetmez.
    /// Kapalıyken yerel pano okunmaz/gönderilmez ve uzaktan gelen metin yerel panoya yazılmaz.
    /// </summary>
    private volatile bool _shareClipboard;
    private bool _closing;
    private bool _updatingMonitors;
    private bool _hasImage;
    private string? _lastFilePath;

    internal ViewerViewModel(ViewerRequest? request, Dispatcher dispatcher, bool isLan, ViewerKeyboardMode keyboardMode)
    {
        _request = request;
        _dispatcher = dispatcher;
        IsLan = isLan;
        _keyboardMode = keyboardMode;
        _targetId = request?.TargetLabel ?? "";
        _qualityTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _qualityTimer.Tick += (_, _) => UpdateQuality();
        _fileDismissTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
        _fileDismissTimer.Tick += (_, _) =>
        {
            _fileDismissTimer.Stop();
            if (FileStrip == FileStripKind.Success) FileStrip = FileStripKind.Hidden;
        };

        CancelCommand = new RelayCommand(Cancel, () => State is ViewerState.Connecting or ViewerState.AwaitingConsent);
        ReconnectCommand = new RelayCommand(Reconnect, () => State == ViewerState.Ended && CanReconnect && _request != null);
        CloseCommand = new RelayCommand(() => _view?.CloseWindow());
        RefreshCommand = new RelayCommand(() =>
        {
            Enqueue(s => s.RequestRefreshAsync());
            Enqueue(s => s.RequestKeyframeAsync()); // video akışında: yeni anahtar kare (JPEG'de etkisiz)
            _view?.FocusRemote();
        }, () => IsConnected);
        ToggleScaleCommand = new RelayCommand(() => FitToWindow = !FitToWindow);
        FullscreenCommand = new RelayCommand(() => _view?.ToggleFullscreen());
        ChooseFileCommand = new RelayCommand(OpenFileManager, () => CanOpenFiles); // S5-2: dosya yöneticisi
        CancelFileCommand = new RelayCommand(() => _current?.Session?.CancelFile(), () => IsSendingFile);
        RetryFileCommand = new RelayCommand(() => { if (_lastFilePath != null) StartSendFile(_lastFilePath); }, () => FileCanRetry && CanSendFiles && !IsSendingFile);
        DismissFileCommand = new RelayCommand(() => FileStrip = FileStripKind.Hidden);
        TogglePinCommand = new RelayCommand(() => ToolbarPinned = !ToolbarPinned);
        // S4-2: Ctrl+Alt+Del yalnızca host destekliyorsa (servis modu + ilke) ve kontrol izni varken.
        SasCommand = new RelayCommand(() => { _history?.Use(FoxiDesk.Core.Diagnostics.SessionFeatures.Sas); Enqueue(s => s.SendSasAsync()); _view?.FocusRemote(); }, () => CanSendSas);
        InitCollab(); // S5-1
        InitTools(); // S5-3

        ConnectingText = $"{ViewerText.FormatTarget(_targetId)} cihazına bağlanılıyor…";
        UpdateTitle();
    }

    internal void AttachView(IViewerView view) => _view = view;

    /// <summary>Faz 7: H.264 çözücü fabrikası (test sahte çözücü verebilir). null = yalnızca JPEG karolar.</summary>
    internal IVideoDecoderFactory? VideoDecoders { get; set; } = ViewerVideo.DecoderFactory;

    /// <summary>Onay alınınca: (hedef ID, karşı tarafın adı; ad paylaşılmadıysa boş).</summary>
    public event Action<string, string>? Connected;

    /// <summary>Teknisyen klavye modunu değiştirince (ayarlara kaydetmek için).</summary>
    public event Action<ViewerKeyboardMode>? KeyboardModeChanged;

    public bool IsLan { get; internal set; }

    // ───────────────────────────── Bağlanabilir özellikler ─────────────────────────────

    private ViewerState _state;
    public ViewerState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsConnecting));
            OnPropertyChanged(nameof(IsAwaitingConsent));
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(IsEnded));
            OnPropertyChanged(nameof(ShowCard));
            OnPropertyChanged(nameof(ShowSecurityChip));
            OnPropertyChanged(nameof(ShowQuality));
            OnPropertyChanged(nameof(DisconnectText));
            OnPropertyChanged(nameof(ShowDisconnect));
            OnPropertyChanged(nameof(ShowWaitingImage));
            OnPropertyChanged(nameof(ShowViewOnly));
            UpdatePermissionTexts();
            UpdateHeader();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsConnecting => State == ViewerState.Connecting;
    public bool IsAwaitingConsent => State == ViewerState.AwaitingConsent;
    public bool IsConnected => State == ViewerState.Connected;
    public bool IsEnded => State == ViewerState.Ended;
    public bool ShowCard => State != ViewerState.Connected;

    private string _windowTitle = "";
    public string WindowTitle { get => _windowTitle; private set => Set(ref _windowTitle, value); }

    private string _peerTitle = "";
    /// <summary>Karşı tarafın adı (yoksa ID). Karşı taraf metni: yalnızca TextBlock'ta (W-5).</summary>
    public string PeerTitle { get => _peerTitle; private set => Set(ref _peerTitle, value); }

    private string _peerSubtitle = "";
    public string PeerSubtitle { get => _peerSubtitle; private set => Set(ref _peerSubtitle, value); }

    private string _connectingText = "";
    public string ConnectingText { get => _connectingText; private set => Set(ref _connectingText, value); }

    private string _securityCode = "";
    public string SecurityCode
    {
        get => _securityCode;
        private set
        {
            if (Set(ref _securityCode, value)) OnPropertyChanged(nameof(ShowSecurityChip));
        }
    }

    public bool ShowSecurityChip => SecurityCode.Length > 0 && State is ViewerState.AwaitingConsent or ViewerState.Connected;

    public const string SecurityCodeTip = "Güvenlik kodu. Karşı tarafın onay penceresindeki kodla aynı olmalı.";

    private string _qualityText = "";
    public string QualityText { get => _qualityText; private set => Set(ref _qualityText, value); }

    private int _qualityLevel;
    /// <summary>0 = bilinmiyor, 1 = zayıf, 2 = orta, 3 = iyi.</summary>
    public int QualityLevel { get => _qualityLevel; private set => Set(ref _qualityLevel, value); }

    private string _qualityTip = "";
    public string QualityTip { get => _qualityTip; private set => Set(ref _qualityTip, value); }

    public bool ShowQuality => IsConnected;

    private string _qualityTitle = "";
    public string QualityTitle { get => _qualityTitle; private set => Set(ref _qualityTitle, value); }

    public string PathText => IsLan ? "Doğrudan (yerel ağ)" : "Sunucu üzerinden";

    private string _latencyText = "Ölçülüyor…";
    /// <summary>Faz 7: gidiş-dönüş süresi (PING/PONG), ör. "38 ms".</summary>
    public string LatencyText { get => _latencyText; private set => Set(ref _latencyText, value); }

    private string _codecText = "JPEG";
    /// <summary>Faz 7: görüntü kodeği, ör. "H.264 (donanım)".</summary>
    public string CodecText { get => _codecText; private set => Set(ref _codecText, value); }

    private TimeSpan? _sampleRtt;
    private string? _sampleCodec;
    private bool _sampleCodecHw;

    private string _permissionsText = "";
    public string PermissionsText { get => _permissionsText; private set => Set(ref _permissionsText, value); }

    /// <summary>Seçili monitörün ipucu.</summary>
    public string MonitorTip => SelectedMonitor >= 0 && SelectedMonitor < Monitors.Count ? Monitors[SelectedMonitor].Text : "Monitör seç";

    public bool ShowViewOnly => IsConnected && _permissions is { Control: false };

    public ObservableCollection<MonitorItem> Monitors { get; } = [];

    public bool ShowMonitors => Monitors.Count > 1;

    private int _selectedMonitor = -1;
    public int SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (!Set(ref _selectedMonitor, value)) return;
            OnPropertyChanged(nameof(MonitorTip));
            if (_updatingMonitors || value < 0) return;
            var idx = value;
            Enqueue(s => s.SelectMonitorAsync(idx));
            _view?.FocusRemote();
        }
    }

    private bool _fitToWindow = true;
    public bool FitToWindow
    {
        get => _fitToWindow;
        set
        {
            if (!Set(ref _fitToWindow, value)) return;
            OnPropertyChanged(nameof(ScaleText));
            OnPropertyChanged(nameof(OneToOne));
            _view?.SetFitToWindow(value);
            _view?.FocusRemote();
        }
    }

    /// <summary>Segmentli denetimin "1:1" bölümü.</summary>
    public bool OneToOne
    {
        get => !FitToWindow;
        set { if (value) FitToWindow = false; }
    }

    public string ScaleText => FitToWindow ? "Sığdır" : "1:1";
    public const string ScaleTip = "Sığdır / gerçek boyut (1:1)";

    private ViewerKeyboardMode _keyboardMode;
    public ViewerKeyboardMode KeyboardMode => _keyboardMode;

    /// <summary>0 = Fiziksel, 1 = Metin (açılır liste).</summary>
    public int KeyboardModeIndex
    {
        get => _keyboardMode == ViewerKeyboardMode.Text ? 1 : 0;
        set
        {
            var mode = value == 1 ? ViewerKeyboardMode.Text : ViewerKeyboardMode.Physical;
            if (mode == _keyboardMode) return;
            _view?.ReleaseAllInput();
            _keyboardMode = mode;
            _view?.SetKeyboardMode(mode);
            OnPropertyChanged();
            OnPropertyChanged(nameof(KeyboardMode));
            KeyboardModeChanged?.Invoke(mode);
            _view?.FocusRemote();
        }
    }

    public bool CanChangeKeyboard => IsConnected && _permissions?.Control == true;

    private string _keyboardTip = "";
    public string KeyboardTip { get => _keyboardTip; private set => Set(ref _keyboardTip, value); }

    private bool _clipboardShared;
    /// <summary>"Panoyu paylaş" anahtarı; her oturumda kapalı başlar (W-1).</summary>
    public bool ClipboardShared
    {
        get => _clipboardShared;
        set
        {
            if (value && !CanShareClipboard) value = false;
            if (!Set(ref _clipboardShared, value)) return;
            SetClipboardSharing(value);
            UpdatePermissionTexts();
            _view?.FocusRemote();
        }
    }

    public bool CanShareClipboard => IsConnected && _permissions?.Clipboard == true;

    private string _clipboardTip = "";
    public string ClipboardTip { get => _clipboardTip; private set => Set(ref _clipboardTip, value); }

    public bool CanSendFiles => IsConnected && _current?.Session != null && _permissions?.FileTransfer == true;

    private string _fileTip = "";
    public string FileTip { get => _fileTip; private set => Set(ref _fileTip, value); }

    public const string CadTip = "Ctrl+Alt+Del yalnızca servis modunda gönderilebilir.";

    /// <summary>S4-2: Ctrl+Alt+Del gönder (SAS_REQ).</summary>
    public RelayCommand SasCommand { get; }

    /// <summary>S4-2: host HELLO'da <c>caps.sas</c> bildirdi ve kontrol izni var.</summary>
    public bool CanSendSas => IsConnected && _permissions?.Control == true && _current?.Session?.HostSupportsSas == true;

    /// <summary>Düğme ipucu: neden pasif olduğunu söyler.</summary>
    public string SasTip => CanSendSas ? "Ctrl+Alt+Del gönder"
        : _current?.Session?.HostSupportsSas == true ? "Ctrl+Alt+Del için kontrol izni gerekir."
        : CadTip + " Karşı bilgisayarda servis kurulu ve \"Uzaktan Ctrl+Alt+Del\" ilkesi açık olmalı.";
    public const string RefreshTip = "Ekranı yeniden iste";
    public const string FullscreenTip = "Tam ekran (F11)";

    public bool ShowDisconnect => IsConnected || IsAwaitingConsent;

    public string DisconnectText => IsConnected || IsAwaitingConsent ? "Bağlantıyı kes" : "Kapat";

    private bool _waitingImage = true;
    public bool ShowWaitingImage => IsConnected && _waitingImage;

    // Durum kartı (bağlanılıyor / onay / bitti-hata)
    private string _cardTitle = "";
    public string CardTitle { get => _cardTitle; private set => Set(ref _cardTitle, value); }

    private string _cardBody = "";
    public string CardBody { get => _cardBody; private set => Set(ref _cardBody, value); }

    private string _cardCode = "";
    /// <summary>"Hata kodu: offline" (boş = gösterme).</summary>
    public string CardCode { get => _cardCode; private set => Set(ref _cardCode, value); }

    private string _cardHint = "";
    public string CardHint { get => _cardHint; private set => Set(ref _cardHint, value); }

    private bool _cardIsError;
    public bool CardIsError { get => _cardIsError; private set => Set(ref _cardIsError, value); }

    private bool _canReconnect;
    public bool CanReconnect
    {
        get => _canReconnect;
        private set
        {
            if (!Set(ref _canReconnect, value)) return;
            OnPropertyChanged(nameof(ShowReconnectPrimary));
            OnPropertyChanged(nameof(ShowReconnectSecondary));
        }
    }

    private bool _reconnectSecondary;
    public bool ReconnectSecondary
    {
        get => _reconnectSecondary;
        private set
        {
            if (!Set(ref _reconnectSecondary, value)) return;
            OnPropertyChanged(nameof(ShowReconnectPrimary));
            OnPropertyChanged(nameof(ShowReconnectSecondary));
        }
    }

    public bool ShowReconnectPrimary => CanReconnect && !ReconnectSecondary;
    public bool ShowReconnectSecondary => CanReconnect && ReconnectSecondary;

    // Dosya durum şeridi
    private FileStripKind _fileStrip;
    public FileStripKind FileStrip
    {
        get => _fileStrip;
        private set
        {
            if (!Set(ref _fileStrip, value)) return;
            OnPropertyChanged(nameof(IsFileStripVisible));
            OnPropertyChanged(nameof(IsFileProgress));
            OnPropertyChanged(nameof(IsFileSuccess));
            OnPropertyChanged(nameof(IsFileError));
            if (value == FileStripKind.Success) { _fileDismissTimer.Stop(); _fileDismissTimer.Start(); }
        }
    }

    public bool IsFileStripVisible => FileStrip != FileStripKind.Hidden;
    public bool IsFileProgress => FileStrip == FileStripKind.Progress;
    public bool IsFileSuccess => FileStrip == FileStripKind.Success;
    public bool IsFileError => FileStrip == FileStripKind.Error;

    private string _fileText = "";
    public string FileText { get => _fileText; private set => Set(ref _fileText, value); }

    private string _fileDetail = "";
    public string FileDetail { get => _fileDetail; private set => Set(ref _fileDetail, value); }

    private double _fileProgress;
    /// <summary>0..1.</summary>
    public double FileProgress { get => _fileProgress; private set => Set(ref _fileProgress, value); }

    private bool _fileCanRetry;
    public bool FileCanRetry { get => _fileCanRetry; private set => Set(ref _fileCanRetry, value); }

    private bool _isSendingFile;
    public bool IsSendingFile
    {
        get => _isSendingFile;
        private set
        {
            if (Set(ref _isSendingFile, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    // Sürükle-bırak çerçevesi
    private bool _dropVisible;
    public bool DropVisible { get => _dropVisible; private set => Set(ref _dropVisible, value); }

    private bool _dropOk;
    public bool DropOk { get => _dropOk; private set => Set(ref _dropOk, value); }

    private string _dropTitle = "";
    public string DropTitle { get => _dropTitle; private set => Set(ref _dropTitle, value); }

    private string _dropDetail = "";
    public string DropDetail { get => _dropDetail; private set => Set(ref _dropDetail, value); }

    // Tam ekran
    private bool _isFullscreen;
    public bool IsFullscreen { get => _isFullscreen; internal set => Set(ref _isFullscreen, value); }

    private bool _toolbarPinned;
    public bool ToolbarPinned { get => _toolbarPinned; set => Set(ref _toolbarPinned, value); }

    public ICommand CancelCommand { get; }
    public ICommand ReconnectCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ToggleScaleCommand { get; }
    public ICommand FullscreenCommand { get; }
    public ICommand ChooseFileCommand { get; }
    public ICommand CancelFileCommand { get; }
    public ICommand RetryFileCommand { get; }
    public ICommand DismissFileCommand { get; }
    public ICommand TogglePinCommand { get; }

    // ───────────────────────────── Bağlantı ─────────────────────────────

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Cts, gönderme döngüsü (SendLoopAsync) veya Fail tarafından serbest bırakılır.")]
    private sealed class Attempt
    {
        public readonly CancellationTokenSource Cts = new();
        public readonly Channel<Func<ViewerSession, ValueTask>> Outbox =
            Channel.CreateUnbounded<Func<ViewerSession, ValueTask>>(new UnboundedChannelOptions { SingleReader = true });
        public volatile ViewerSession? Session;
        public volatile bool Ended;
        public volatile bool UserCancelled;
        /// <summary>Faz 7: video çözme + hibrit kompozisyon (S7 P6: çözme iş parçacığında kullanılır).</summary>
        public VideoPresenter? Video;
    }

    /// <summary>Pencere gösterilince çağrılır.</summary>
    internal async Task StartAsync()
    {
        if (_request == null) return;
        var a = new Attempt();
        _current = a;
        try
        {
            await ConnectAsync(a);
        }
        catch (Exception ex)
        {
            ViewerLog.Error("Viewer bağlantısı beklenmedik hata", ex);
            Fail(a, "Beklenmeyen hata", ViewerText.Unexpected, "error", canRetry: true);
        }
    }

    private void ResetForAttempt()
    {
        _permissions = null;
        _waitingImage = !_hasImage;
        SecurityCode = "";
        CardCode = "";
        CardHint = "";
        CardIsError = false;
        CanReconnect = false;
        ReconnectSecondary = false;
        _updatingMonitors = true;
        Monitors.Clear();
        _selectedMonitor = -1;
        OnPropertyChanged(nameof(SelectedMonitor));
        OnPropertyChanged(nameof(ShowMonitors));
        _updatingMonitors = false;
        ClipboardShared = false;
    }

    private async Task ConnectAsync(Attempt a)
    {
        var request = _request!;
        while (!_closing && a == _current)
        {
            ResetForAttempt();
            ConnectingText = $"{ViewerText.FormatTarget(_targetId)} cihazına bağlanılıyor…";
            CardTitle = ConnectingText;
            CardBody = "Genellikle birkaç saniye sürer.";
            State = ViewerState.Connecting;
            ViewerSession session;
            try
            {
                session = await request.Connect(a.Cts.Token);
            }
            catch (HostKeyChangedException ex)
            {
                ViewerLog.Info("Bağlantı durdu: hedef cihazın kimlik anahtarı kayıtlı olandan farklı.");
                if (_closing || a != _current || _view == null) return;
                var trust = await _view.AskTrustNewKeyAsync(ex);
                if (_closing || a != _current) return;
                if (trust)
                {
                    try
                    {
                        request.TrustNewKeyAndRetry(ex.TargetId, Convert.FromHexString(ex.ActualHex));
                        ViewerLog.Info("Kullanıcı değişen cihaz anahtarına güvendi.");
                        continue;
                    }
                    catch (Exception tex)
                    {
                        ViewerLog.Error("Yeni anahtar kaydedilemedi", tex);
                        Fail(a, "Anahtar kaydedilemedi", ViewerText.TrustSaveFailed, "key_save", canRetry: false);
                        return;
                    }
                }
                Fail(a, "Cihazın kimliği değişti", ViewerText.KeyChangedCancelled, "key_changed", canRetry: true);
                return;
            }
            catch (LanIdMismatchException ex)
            {
                ViewerLog.Info($"Bağlantı durdu: yerel ağ ID uyuşmazlığı (aranan {ex.ExpectedId}, karşı cihaz {ex.ActualId}).");
                Fail(a, "Güvenlik uyarısı", ViewerText.LanIdMismatch(ex.ExpectedId, ex.ActualId), "lan_id_mismatch", canRetry: false);
                return;
            }
            catch (RelayException ex)
            {
                // Kod (temizlenmiş, [a-z0-9_]) ve Core'un sabit mesajı; içerik yok.
                ViewerLog.Info($"Bağlantı kurulamadı: kod={ex.Code}, {ex.Message}");
                Fail(a, ViewerText.ErrorTitle(ex.Code, IsLan), IsLan ? ViewerText.LanMessage(ex.Code) : ViewerText.RelayMessage(ex.Code),
                     ex.Code, ViewerText.CanRetry(ex.Code));
                return;
            }
            catch (OperationCanceledException)
            {
                if (!_closing && a.UserCancelled) Fail(a, "Bağlantı iptal edildi", ViewerText.UserCancelled, null, canRetry: true, error: false);
                return;
            }
            catch (Exception ex)
            {
                ViewerLog.Error("Bağlanılamadı", ex);
                Fail(a, "Bağlanılamadı", ViewerText.GenericConnectFailed, "error", canRetry: true);
                return;
            }

            if (_closing || a != _current || a.UserCancelled)
            {
                await SafeDisposeAsync(session);
                if (!_closing && a.UserCancelled) Fail(a, "Bağlantı iptal edildi", ViewerText.UserCancelled, null, canRetry: true, error: false);
                return;
            }
            Attach(a, session);
            return;
        }
    }

    private void Post(Attempt a, Action action)
    {
        try
        {
            _dispatcher.InvokeAsync(() =>
            {
                if (a == _current) action();
            });
        }
        catch (Exception e) when (e is InvalidOperationException or TaskCanceledException)
        {
            // Pencere kapanıyor.
        }
    }

    /// <summary>
    /// S7 (P6): çözme iş parçacığından; UI'da en son karenin çizimini planlar (beklemez). Planlanmış bir çizim varken
    /// yeni kareler yalnızca posta kutusunu günceller — UI yavaşsa ara kareler atlanır.
    /// </summary>
    private void ScheduleVideoDraw(Attempt a, LatestFrameBuffer frames)
    {
        try
        {
            _dispatcher.InvokeAsync(() =>
            {
                if (a != _current || a.Ended || _view is not { } view)
                {
                    frames.CancelSchedule();
                    return;
                }
                if (view.DrawVideo(frames, out var latency))
                    Metrics.OnRendered(latency.TotalMilliseconds);
            }, DispatcherPriority.Render);
        }
        catch (Exception e) when (e is InvalidOperationException or TaskCanceledException)
        {
            frames.CancelSchedule(); // pencere kapanıyor
        }
    }

    private void Attach(Attempt a, ViewerSession s)
    {
        a.Session = s;
        _targetId = s.TargetId; // yerel ağda IP ile bağlanıldıysa: anahtardan türetilen ID
        s.ConsentReceived += r => Post(a, () => OnConsent(a, r));
        // Hata avı 2: hangi bilgisayar hesabına Windows bileti verildiği bağlanırken görünür.
        s.DomainAuthStarted += target => Post(a, () =>
        {
            if (a.Ended || State != ViewerState.AwaitingConsent) return;
            CardTitle = ViewerText.DomainAuthInProgress(target);
        });
        s.ScreenInfoReceived += (mons, active) => Post(a, () => OnScreenInfo(a, mons, active));
        var video = new VideoPresenter(VideoDecoders);
        a.Video = video;
        // S7 (P6): ağ okuma → çözme iş parçacığı → (yalnızca en son kare) UI. Ağ iş parçacığı UI'ı/çözücüyü beklemez.
        var pipeline = new VideoPipeline(video, new LatestFrameBuffer(), Metrics,
            requestKeyframe: () => a.Outbox.Writer.TryWrite(x => x.RequestKeyframeAsync()),
            scheduleDraw: frames => ScheduleVideoDraw(a, frames),
            onError: ex => ViewerLog.Error("Video çözme hattında hata", ex));
        s.TilesReceived += u =>
        {
            // Ağ iş parçacığı: karolar çözme iş parçacığında, önceki video karelerinden SONRA çözülüp uygulanır (sıra korunur)
            // ve beklenir (JPEG akışında ACK = geri basınç). Eski deneme/biten oturum karoları atılır.
            if (a != _current || a.Ended) return;
            pipeline.Run(() =>
            {
                if (a != _current || a.Ended) return;
                long t0 = Stopwatch.GetTimestamp();
                Metrics.OnArrived(u.Tiles.Sum(t => t.Jpeg.Length));
                _view?.ApplyTiles(u);
                Metrics.OnRendered(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                video.MarkSharp(u); // hibrit: video üzerindeki net karolar
            }, TimeSpan.FromSeconds(5));
        };
        s.VideoConfigReceived += c => pipeline.Post(() =>
        {
            // Sırayla: önceki akışın kareleri eski çözücüyle bitirilir, sonra çözücü yeniden oluşturulur.
            if (!video.OnConfig(c))
                ViewerLog.Info("H.264 çözücü oluşturulamadı; görüntü yalnızca durgun anlarda (karolarla) güncellenir.");
            Post(a, UpdateQuality);
        });
        s.VideoFrameReceived += f =>
        {
            // Ağ iş parçacığı: yalnızca sıraya koy (çözme ve çizim beklenmez).
            if (a != _current || a.Ended) return;
            Metrics.OnArrived(f.Data.Length);
            pipeline.EnqueueFrame(f);
        };
        s.CursorReceived += c => Post(a, () => { if (!a.Ended) _view?.SetRemoteCursor(c); });
        s.ClipboardReceived += OnRemoteClipboard;
        s.Closed += reason => Post(a, () => OnEnded(a, reason));
        AttachCollab(a, s); // S5-1
        AttachFiles(a, s); // S5-2
        AttachTools(a, s); // S5-3
        AttachMetrics(s); // S7

        SecurityCode = s.SecurityCode;
        CardTitle = "Karşı tarafın onayı bekleniyor";
        CardBody = "Telefonda karşı tarafa ekranındaki kodu okutun. Aynı değilse bağlantıyı kesin.";
        State = ViewerState.AwaitingConsent;
        UpdateTitle();

        var run = Task.Run(() => s.RunAsync(a.Cts.Token));
        _ = Task.Run(() => SendLoopAsync(a, s, run));
        _ = run.ContinueWith(t =>
        {
            pipeline.Dispose(); // okuma döngüsü bitti: çözme iş parçacığı durur
            video.Dispose(); // çözücü artık kullanılmaz
            if (t.IsFaulted) ViewerLog.Error("Viewer okuma döngüsü hata ile bitti", t.Exception?.GetBaseException());
            Post(a, () => OnEnded(a, t.IsFaulted ? "error" : "closed"));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void OnConsent(Attempt a, ConsentResult r)
    {
        if (a.Ended || a.Session == null) return;
        if (!r.Accepted)
        {
            var why = a.Session.DomainAuthRequested ? "domain_denied" : a.Session.UnattendedRequested ? "unattended_denied" : "rejected";
            Fail(a, ViewerText.EndTitle(why), ViewerText.EndReason(why), null, canRetry: true, error: false, rejected: true);
            return;
        }
        _permissions = r.Permissions;
        OnPropertyChanged(nameof(SasTip));
        // Ad yoksa (host adını paylaşmıyor, W-6) "son bağlantılar"a boş ad kaydedilir.
        Connected?.Invoke(_targetId, ViewerText.PeerNameOrNull(a.Session.PeerName) ?? "");
        _waitingImage = !_hasImage;
        State = ViewerState.Connected;
        OnToolsConnected(a); // S5-3
        _view?.SetInputEnabled(r.Permissions.Control);
        OnCollabConsent(a); // S5-1
        // Pano otomatik BAŞLAMAZ: host izin verse de teknisyen "Panoyu paylaş"ı açmalı (W-1).
        _qualityTimer.Start();
        UpdateQuality();
        _view?.FocusRemote();
    }

    private void OnScreenInfo(Attempt a, IReadOnlyList<MonitorInfo> monitors, int active)
    {
        if (a.Ended) return;
        _updatingMonitors = true;
        try
        {
            Monitors.Clear();
            foreach (var m in monitors.Take(16))
            {
                var w = Math.Clamp(m.Width, 0, 99999);
                var h = Math.Clamp(m.Height, 0, 99999);
                Monitors.Add(new MonitorItem(m.Index, $"Monitör {Math.Clamp(m.Index, 0, 99) + 1} ({w}×{h}){(m.Primary ? " · birincil" : "")}"));
            }
            SelectedMonitor = active >= 0 && active < Monitors.Count ? active : -1;
            OnPropertyChanged(nameof(ShowMonitors));
        }
        finally
        {
            _updatingMonitors = false;
        }
    }

    /// <summary>Yüzey bir karo güncellemesini uyguladı (UI iş parçacığı).</summary>
    internal void OnFrameApplied()
    {
        _hasImage = true;
        _fps.AddFrame(_clock.Elapsed);
        if (_waitingImage)
        {
            _waitingImage = false;
            OnPropertyChanged(nameof(ShowWaitingImage));
        }
    }

    private void UpdateQuality()
    {
        var fps = _fps.FramesPerSecond(_clock.Elapsed);
        var session = _current?.Session;
        var rtt = session?.RoundTripTime ?? _sampleRtt;
        LatencyText = ViewerText.FormatLatency(rtt);
        CodecText = ViewerText.CodecLabel(session?.Codec ?? _sampleCodec, session?.VideoConfig?.Hardware ?? _sampleCodecHw);
        QualityText = rtt is { } r ? $"{ViewerText.FormatLatency(r)} · {fps} kare/sn" : $"{fps} kare/sn";
        QualityLevel = ViewerText.QualityLevel(fps, rtt);
        var perms = new List<string> { "ekran" };
        if (_permissions?.Control == true) perms.Add("kontrol");
        if (_permissions?.Clipboard == true) perms.Add("pano");
        if (_permissions?.FileTransfer == true) perms.Add("dosya");
        var permText = string.Join(", ", perms);
        PermissionsText = char.ToUpperInvariant(permText[0]) + permText[1..];
        QualityTitle = "Bağlantı kalitesi: " + (QualityLevel switch { 3 => "İyi", 2 => "Orta", 1 => "Zayıf", _ => "Ekran değişmiyor" });
        QualityTip =
            $"Gecikme: {LatencyText}\n" +
            $"Kare hızı: {fps} kare/sn (ekran değişmezken düşük olması normaldir)\n" +
            $"Görüntü: {CodecText}\n" +
            $"Bağlantı yolu: {PathText}\n" +
            "Şifreleme: Uçtan uca (TLS 1.3)\n" +
            $"İzinler: {PermissionsText}";
        UpdateToolStats(fps); // S5-3
        UpdateMetrics(); // S7: Ctrl+Shift+D paneli / CSV
    }

    /// <summary>Karşı tarafın adı; ad yoksa (boş/"?") hedef ID.</summary>
    internal string PeerLabel => ViewerText.PeerNameOrNull(_current?.Session?.PeerName) ?? ViewerText.FormatTarget(_targetId);

    private void UpdateTitle()
    {
        var name = ViewerText.PeerNameOrNull(_current?.Session?.PeerName);
        var id = ViewerText.FormatTarget(_targetId);
        WindowTitle = name == null ? $"{id} – {ViewerText.Product}" : $"{name} ({id}) – {ViewerText.Product}";
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        var name = ViewerText.PeerNameOrNull(_current?.Session?.PeerName);
        var id = ViewerText.FormatTarget(_targetId);
        PeerTitle = name ?? id;
        PeerSubtitle = State switch
        {
            ViewerState.Connecting => "Bağlanılıyor…",
            ViewerState.AwaitingConsent => "Onay bekleniyor",
            ViewerState.Ended => "Bağlı değil",
            _ => name == null ? "Bağlı" : id,
        };
    }

    private void UpdatePermissionTexts()
    {
        var p = _permissions;
        KeyboardTip = CanChangeKeyboard
            ? "Klavye modu: Fiziksel = tuş konumu (aynı düzen), Metin = karakter (farklı düzenler)"
            : p is { Control: false } ? "Karşı taraf kontrol izni vermedi." : "Bağlı değil.";
        ClipboardTip = CanShareClipboard
            ? "Açıkken kopyaladığınız metin karşı tarafa gider, karşı tarafın kopyaladığı metin panonuza yazılır. Parola kopyalamadan önce kapatın."
            : p is { Clipboard: false } ? "Karşı taraf pano izni vermedi." : "Bağlı değil.";
        FileTip = FilesTipFor(p); // S5-2
        if (!CanShareClipboard && _clipboardShared) ClipboardShared = false; // anahtar "açık" görünüp çalışmıyor olmasın
        OnPropertyChanged(nameof(CanChangeKeyboard));
        OnPropertyChanged(nameof(CanShareClipboard));
        OnPropertyChanged(nameof(CanSendFiles));
        OnPropertyChanged(nameof(CanOpenFiles));
        OnPropertyChanged(nameof(ShowViewOnly));
    }

    private void OnEnded(Attempt a, string reason)
    {
        if (a.Ended) return;
        if (TryStartRestartWait(a)) return; // S5-3
        FinishHistory(reason);
        var rejected = reason == "rejected";
        Fail(a, ViewerText.EndTitle(reason), ViewerText.EndReason(reason), null, canRetry: true, error: reason is "error" or "protocol", rejected: rejected);
    }

    private void Fail(Attempt a, string title, string body, string? code, bool canRetry, bool error = true, bool rejected = false)
    {
        if (a.Ended) return;
        a.Ended = true;
        _view?.SetInputEnabled(false);
        a.Outbox.Writer.TryComplete();
        StopClipboard();
        a.Session?.CancelFile(); // oturum kapandıysa gönderim "connection_lost" ile biter
        if (a.Session == null)
        {
            try { a.Cts.Dispose(); }
            catch (ObjectDisposedException) { }
        }
        _qualityTimer.Stop();
        _permissions = null;
        DropVisible = false;
        CardTitle = title;
        CardBody = body;
        CardCode = code == null ? "" : $"Hata kodu: {code}";
        CardIsError = error;
        CardHint = rejected ? ViewerText.RejectedHint : "";
        CanReconnect = canRetry && _request != null && !_closing;
        ReconnectSecondary = rejected;
        State = ViewerState.Ended;
        UpdateTitle();
        EndCollab(); // S5-1
    }

    private void Cancel()
    {
        var a = _current;
        if (a == null || a.Ended) return;
        a.UserCancelled = true;
        if (a.Session == null)
        {
            try { a.Cts.Cancel(); }
            catch (ObjectDisposedException) { }
            return;
        }
        // Onay beklenirken iptal: oturumu kapat (CLOSE "user").
        Fail(a, "Bağlantı iptal edildi", ViewerText.UserCancelled, null, canRetry: true, error: false);
    }

    private void Reconnect()
    {
        if (_closing || _request == null || State != ViewerState.Ended) return;
        var a = new Attempt();
        _current = a;
        _ = RunAttemptAsync(a);
    }

    private async Task RunAttemptAsync(Attempt a)
    {
        try
        {
            await ConnectAsync(a);
        }
        catch (Exception ex)
        {
            ViewerLog.Error("Viewer yeniden bağlanma beklenmedik hata", ex);
            Fail(a, "Beklenmeyen hata", ViewerText.Unexpected, "error", canRetry: true);
        }
    }

    // ───────────────────────────── Giden kuyruk ─────────────────────────────

    internal void Enqueue(Func<ViewerSession, ValueTask> op)
    {
        var a = _current;
        if (a?.Session == null) return;
        a.Outbox.Writer.TryWrite(op);
    }

    internal void SendKey(ushort scan, bool up, bool ext) => Enqueue(s => s.SendKeyAsync(scan, up, ext));
    internal void SendText(string text) => Enqueue(s => s.SendTextAsync(text));
    internal void SendMouse(MouseInput m) => Enqueue(s => s.SendMouseAsync(m));
    internal void SendReleaseAll() => Enqueue(s => s.ReleaseAllAsync());

    private static async Task SendLoopAsync(Attempt a, ViewerSession s, Task run)
    {
        try
        {
            await foreach (var op in a.Outbox.Reader.ReadAllAsync())
            {
                try
                {
                    await op(s);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    break; // bağlantı kapandı; okuma döngüsü kapanışı bildirecek
                }
            }
        }
        finally
        {
            // Kapanış: bırakma mesajlarından SONRA CLOSE gönder.
            await SafeDisposeAsync(s);
            try
            {
                await a.Cts.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
            }
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(10));
                a.Cts.Dispose();
            }
            catch (Exception)
            {
                // Okuma döngüsü hatası ContinueWith'te loglandı; zaman aşımında Cts açık kalır (nadir, zararsız).
            }
        }
    }

    private static async Task SafeDisposeAsync(ViewerSession s)
    {
        try
        {
            await s.DisposeAsync();
        }
        catch (Exception ex)
        {
            ViewerLog.Error("Viewer oturumu kapatılırken hata", ex);
        }
    }

    // ───────────────────────────── Pano (W-1) ─────────────────────────────

    private void SetClipboardSharing(bool on)
    {
        if (on && IsConnected && _permissions?.Clipboard == true)
        {
            _shareClipboard = true;
            StartClipboard();
        }
        else
        {
            StopClipboard();
        }
    }

    private void StartClipboard()
    {
        if (_clipboard != null || !_shareClipboard || _request == null) return;
        try
        {
            var cb = _request.ClipboardFactory();
            cb.TextChanged += t =>
            {
                if (_shareClipboard) Enqueue(s => s.SendClipboardAsync(t));
            };
            _clipboard = cb;
        }
        catch (Exception ex)
        {
            ViewerLog.Error("Pano izleyicisi başlatılamadı", ex);
            _shareClipboard = false;
            _dispatcher.InvokeAsync(() => ClipboardShared = false);
        }
    }

    private void OnRemoteClipboard(string text)
    {
        // Ağ iş parçacığı. İzin yoksa (host zaten göndermemeli) veya teknisyen paylaşımı açmadıysa yok say (W-1).
        if (_permissions?.Clipboard != true || !_shareClipboard) return;
        _clipboard?.SetText(text);
    }

    private void StopClipboard()
    {
        _shareClipboard = false;
        var cb = _clipboard;
        _clipboard = null;
        (cb as IDisposable)?.Dispose();
        if (_clipboardShared)
        {
            _clipboardShared = false;
            OnPropertyChanged(nameof(ClipboardShared));
        }
    }

    // ───────────────────────────── Dosya gönderme (S3-2) ─────────────────────────────

    private void ChooseAndSendFile()
    {
        var path = _view?.ChooseFile();
        if (path != null) StartSendFile(path);
        _view?.FocusRemote();
    }

    /// <summary>Sürükleme pencereye girince/üzerinde (çerçeve metni). Dönen değer: bırakılabilir mi.</summary>
    internal bool OnDragOver(IReadOnlyList<string>? paths)
    {
        if (!IsConnected) return false;
        var v = EvaluateMultiDrop(paths) ?? Evaluate(paths);
        DropOk = v.Ok;
        DropTitle = v.Title;
        DropDetail = v.Detail;
        DropVisible = true;
        return v.Ok;
    }

    internal void OnDragLeave() => DropVisible = false;

    internal void OnDrop(IReadOnlyList<string>? paths)
    {
        DropVisible = false;
        if (!IsConnected || DropToFileManager(paths)) return;
        var v = Evaluate(paths);
        if (v.Ok && v.Path != null) StartSendFile(v.Path);
        else if (CanSendFiles) ShowFileError(v.Detail, retry: false);
        _view?.FocusRemote();
    }

    private FileDropVerdict Evaluate(IReadOnlyList<string>? paths) =>
        FileDropCheck.Evaluate(paths, CanSendFiles, IsSendingFile, PeerLabel, Directory.Exists, p =>
        {
            try { return new FileInfo(p).Length; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return -1; }
        });

    private void StartSendFile(string path)
    {
        var session = _current?.Session;
        if (session == null || !CanSendFiles) return;
        if (IsSendingFile)
        {
            ShowFileError(ViewerText.FileMessage(FileTransferReasons.Busy, ""), retry: false);
            return;
        }
        if (Directory.Exists(path))
        {
            ShowFileError(ViewerText.FileFolder, retry: false);
            return;
        }

        _lastFilePath = path;
        IsSendingFile = true;
        var name = Path.GetFileName(path);
        FileText = $"Hazırlanıyor: {name}";
        FileDetail = "";
        FileProgress = 0;
        FileCanRetry = false;
        FileStrip = FileStripKind.Progress;

        long lastUi = 0;
        var started = Stopwatch.StartNew();
        var progress = new InlineProgress(p =>
        {
            // Her 64 KiB'ta bir rapor gelir; arayüz en fazla ~10 kez/sn güncellenir.
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref lastUi) < 100 && p.Sent < p.Total) return;
            Interlocked.Exchange(ref lastUi, now);
            var elapsed = started.Elapsed.TotalSeconds;
            _dispatcher.InvokeAsync(() => OnFileProgress(p, elapsed));
        });
        _ = Task.Run(async () =>
        {
            FileTransferResult r;
            try
            {
                r = await session.SendFileAsync(path, progress, CancellationToken.None);
            }
            catch (Exception ex)
            {
                ViewerLog.Error("Dosya gönderimi beklenmedik hata", ex);
                r = FileTransferResult.Fail(name, 0, FileTransferReasons.Io);
            }
            // Yalnızca sonuç kodu loglanır; dosya adı/içerik değil.
            ViewerLog.Info($"Dosya gönderimi bitti: {(r.Ok ? "ok" : r.Reason)}, boyut={r.Size}");
            _ = _dispatcher.InvokeAsync(() => OnFileFinished(r));
        });
    }

    private void OnFileProgress(FileTransferProgress p, double elapsedSeconds)
    {
        if (!IsSendingFile) return;
        FileProgress = p.Total == 0 ? 1 : Math.Clamp(p.Sent / (double)p.Total, 0, 1);
        if (p.Sent == 0)
        {
            FileText = $"Hazırlanıyor: {p.Name}";
            FileDetail = "";
            return;
        }
        FileText = $"Gönderiliyor: {p.Name}";
        var rate = elapsedSeconds > 0.5 ? p.Sent / elapsedSeconds : 0;
        var eta = rate > 0 ? ViewerText.FormatEta((p.Total - p.Sent) / rate) : "";
        FileDetail = $"{ViewerText.FormatBytes(p.Sent)} / {ViewerText.FormatBytes(p.Total)}{(eta.Length > 0 ? " · " + eta : "")}";
    }

    private void OnFileFinished(FileTransferResult r)
    {
        IsSendingFile = false;
        if (r.Ok)
        {
            FileText = ViewerText.FileMessage(null, r.Name);
            FileDetail = "";
            FileCanRetry = false;
            FileStrip = FileStripKind.Success;
        }
        else
        {
            ShowFileError(ViewerText.FileMessage(r.Reason, r.Name), ViewerText.FileRetryable(r.Reason));
        }
    }

    private void ShowFileError(string text, bool retry)
    {
        FileText = text;
        FileDetail = "";
        FileCanRetry = retry;
        FileStrip = FileStripKind.Error;
    }

    /// <summary>Raporu hemen (gönderen iş parçacığında) işler; arayüze aktarma çağıranda.</summary>
    private sealed class InlineProgress(Action<FileTransferProgress> report) : IProgress<FileTransferProgress>
    {
        public void Report(FileTransferProgress value) => report(value);
    }

    // ───────────────────────────── Kapanış ─────────────────────────────

    /// <summary>Pencere kapanırken (Closing, iptal edilmediyse).</summary>
    internal void OnClosing()
    {
        if (_closing) return;
        _closing = true;
        CloseTools(); // S5-3
        var a = _current;
        _view?.ReleaseAllInput();      // tuş bırakmaları kuyruğa girer
        _view?.SetInputEnabled(false);
        _qualityTimer.Stop();
        _fileDismissTimer.Stop();
        StopClipboard();
        CloseFileManager(); // S5-2
        if (a == null) return;
        a.Outbox.Writer.TryComplete(); // gönderici kuyruğu boşaltıp CLOSE gönderir, sonra iptal eder
        a.Session?.CancelFile();
        if (a.Session == null && !a.Ended)
        {
            try { a.Cts.Cancel(); } // hâlâ bağlanıyorsa bağlantıyı iptal et
            catch (ObjectDisposedException) { }
        }
    }

    // ───────────────────────────── Örnek kip (ekran görüntüleri) ─────────────────────────────

    /// <summary>Ağ olmadan sahte verilerle bir durum gösterir (bkz. <see cref="ViewerWindow.CreateSample"/>).</summary>
    internal void ApplySample(string state)
    {
        const string peer = "Ayşe Demir — Muhasebe";
        _targetId = "482913075";
        _sampleName = state is "viewonly" ? "Depo bilgisayarı" : peer;
        ConnectingText = $"{ViewerText.FormatTarget(_targetId)} cihazına bağlanılıyor…";
        switch (state)
        {
            case "connecting":
                _sampleName = null;
                CardTitle = ConnectingText;
                CardBody = "Genellikle birkaç saniye sürer.";
                State = ViewerState.Connecting;
                break;
            case "consent":
                SecurityCode = "482 913";
                CardTitle = "Karşı tarafın onayı bekleniyor";
                CardBody = "Telefonda karşı tarafa ekranındaki kodu okutun. Aynı değilse bağlantıyı kesin.";
                State = ViewerState.AwaitingConsent;
                break;
            case "error":
                _sampleName = null;
                CardTitle = ViewerText.ErrorTitle("offline", false);
                CardBody = ViewerText.RelayMessage("offline");
                CardCode = "Hata kodu: offline";
                CardIsError = true;
                CanReconnect = true;
                State = ViewerState.Ended;
                break;
            default:
                SecurityCode = state == "viewonly" ? "315 088" : "482 913";
                _permissions = state == "viewonly"
                    ? new Permissions(true, false, false, false)
                    : new Permissions(true, true, true, true);
                _waitingImage = false;
                _hasImage = true;
                _updatingMonitors = true;
                Monitors.Add(new MonitorItem(0, "Monitör 1 (1920×1080) · birincil"));
                Monitors.Add(new MonitorItem(1, "Monitör 2 (1280×1024)"));
                _selectedMonitor = 0;
                _updatingMonitors = false;
                OnPropertyChanged(nameof(ShowMonitors));
                OnPropertyChanged(nameof(SelectedMonitor));
                State = ViewerState.Connected;
                if (state != "viewonly")
                {
                    _clipboardShared = true; // maket 6a: teknisyen açmış
                    OnPropertyChanged(nameof(ClipboardShared));
                }
                for (var i = 0; i < 24; i++) _fps.AddFrame(_clock.Elapsed);
                _sampleRtt = TimeSpan.FromMilliseconds(38);
                _sampleCodec = "h264";
                _sampleCodecHw = true;
                ApplyToolsSample(); // S5-3
                UpdateQuality();
                if (state == "filedrop")
                {
                    DropOk = true;
                    DropTitle = "Bırakın — Muhasebe_Kasım_düzeltilmiş.xlsx gönderilecek";
                    DropDetail = $"{peer} – İndirilenler klasörüne · {ViewerText.FormatBytes(29_045_555)}";
                    DropVisible = true;
                }
                else if (state == "filexfer")
                {
                    IsSendingFile = true;
                    FileText = "Gönderiliyor: Muhasebe_Kasım_düzeltilmiş.xlsx";
                    FileProgress = 0.45;
                    FileDetail = $"{ViewerText.FormatBytes(13_107_200)} / {ViewerText.FormatBytes(29_045_555)} · {ViewerText.FormatEta(20)}";
                    FileStrip = FileStripKind.Progress;
                }
                break;
        }
        UpdatePermissionTexts();
        UpdateSampleTitle();
        ApplyCollabSample(state); // S5-1
    }

    private string? _sampleName;

    private void UpdateSampleTitle()
    {
        var id = ViewerText.FormatTarget(_targetId);
        WindowTitle = _sampleName == null ? $"{id} – {ViewerText.Product}" : $"{_sampleName} ({id}) – {ViewerText.Product}";
        PeerTitle = _sampleName ?? id;
        PeerSubtitle = State switch
        {
            ViewerState.Connecting => "Bağlanılıyor…",
            ViewerState.AwaitingConsent => "Onay bekleniyor",
            ViewerState.Ended => "Bağlı değil",
            _ => id,
        };
    }
}
