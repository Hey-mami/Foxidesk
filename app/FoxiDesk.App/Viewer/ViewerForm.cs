using System.Threading.Channels;
using FoxiDesk.Core.Identity;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Clipboard;

namespace FoxiDesk.App.Viewer;

/// <summary>
/// Uzak ekran penceresi. Ağ işlemleri arka planda; arayüz güncellemeleri BeginInvoke ile.
/// Giden girdi mesajları tek bir kuyruktan sırayla gönderilir (UI iş parçacığı hiçbir zaman ağ için beklemez).
/// </summary>
internal sealed class ViewerForm : Form
{
    private readonly AppSettings _settings;
    private readonly IDeviceIdentity _identity;
    private readonly IKnownHosts _knownHosts;
    /// <summary>Hedef ID; yerel ağda IP ile bağlanırken bağlantı kurulunca türetilen ID ile güncellenir.</summary>
    private string _targetId;
    private readonly CancellationTokenSource _cts = new();
    private readonly Channel<Func<ViewerSession, ValueTask>> _outbox =
        Channel.CreateUnbounded<Func<ViewerSession, ValueTask>>(new UnboundedChannelOptions { SingleReader = true });

    private readonly RemoteView _view;
    private readonly ToolStrip _toolbar;
    private readonly ToolStripComboBox _monitorBox;
    private readonly ToolStripButton _keyboardButton;
    private readonly ToolStripButton _scaleButton;
    private readonly ToolStripButton _refreshButton;
    private readonly ToolStripButton _cadButton;
    private readonly ToolStripButton _clipboardButton;
    private readonly ToolStripButton _fileButton;
    private readonly ToolStripStatusLabel _fileLabel;
    private readonly ToolStripProgressBar _fileProgress;
    private readonly ToolStripStatusLabel _fileCancel;
    private readonly ToolStripButton _disconnectButton;
    private readonly ToolStripStatusLabel _statusLabel;
    private readonly StatusStrip _statusStrip;

    private ViewerSession? _session;
    private Permissions? _permissions;
    private volatile WinClipboard? _clipboard;
    /// <summary>
    /// Teknisyenin "Panoyu paylaş" anahtarı (W-1). Her oturumda KAPALI başlar; host'un pano izni tek başına yetmez.
    /// Kapalıyken yerel pano okunmaz/gönderilmez ve uzaktan gelen metin yerel panoya yazılmaz.
    /// </summary>
    private volatile bool _shareClipboard;
    private bool _ended;
    private bool _closing;
    private bool _gotImage;
    private bool _updatingMonitors;
    private bool _fullscreen;
    private Rectangle _savedBounds;
    private FormWindowState _savedState;

    /// <summary>
    /// Yerel ağ modu: relay yerine bu bağlantı kurucu kullanılır (ör. <see cref="ViewerConnector.ConnectLanAsync(System.Net.IPEndPoint, string?, IDeviceIdentity, string, IKnownHosts, CancellationToken)"/>).
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<CancellationToken, Task<ViewerSession>>? Connector { get; init; }

    /// <summary>"… cihazına bağlanılıyor" metninde ID yerine gösterilecek etiket (ör. IP adresi).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string? TargetLabel { get; init; }

    /// <summary>Onay alınınca: (hedef ID, karşı tarafın adı).</summary>
    public event Action<string, string>? Connected;

    public ViewerForm(AppSettings settings, IDeviceIdentity identity, IKnownHosts knownHosts, string targetId, string? knownName)
    {
        _settings = settings;
        _identity = identity;
        _knownHosts = knownHosts;
        _targetId = targetId;

        var name = Ui.PeerNameOrNull(knownName);
        Text = $"{Ui.FormatId(targetId)}{(name == null ? "" : $" – {name}")} – {Ui.Product}";
        Icon = Ui.AppIcon;
        // Tasarım birimi 96 DPI piksel: ResumeLayout sırasında piksel boyutları (MaximumSize, MinimumSize, Padding…)
        // ekran DPI'sına ölçeklenir. AutoScaleDimensions olmadan 150–200% ölçekte metin sıkışıyordu.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = false;

        _view = new RemoteView { Dock = DockStyle.Fill, Mode = settings.KeyboardMode };
        _view.KeyInput += (scan, up, ext) => Enqueue(s => s.SendKeyAsync(scan, up, ext));
        _view.TextInput += t => Enqueue(s => s.SendTextAsync(t));
        _view.MouseInputEvent += m => Enqueue(s => s.SendMouseAsync(m));
        _view.ReleaseAllRequested += () => Enqueue(s => s.ReleaseAllAsync());
        _view.FullscreenToggleRequested += ToggleFullscreen;

        _monitorBox = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, ToolTipText = "Monitör seç", Enabled = false };
        _monitorBox.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingMonitors || _monitorBox.SelectedIndex < 0) return;
            var idx = _monitorBox.SelectedIndex;
            Enqueue(s => s.SelectMonitorAsync(idx));
            _view.Focus();
        };
        _keyboardButton = new ToolStripButton { ToolTipText = "Klavye modu: Fiziksel = tuş konumu (aynı düzen), Metin = karakter (farklı düzenler)" };
        _keyboardButton.Click += (_, _) => ToggleKeyboardMode();
        _scaleButton = new ToolStripButton { ToolTipText = "Sığdır / gerçek boyut (1:1)" };
        _scaleButton.Click += (_, _) =>
        {
            _view.FitToWindow = !_view.FitToWindow;
            UpdateButtons();
            _view.Focus();
        };
        _refreshButton = new ToolStripButton { Text = "Yenile", ToolTipText = "Tüm ekranı yeniden iste" };
        _refreshButton.Click += (_, _) =>
        {
            Enqueue(s => s.RequestRefreshAsync());
            _view.Focus();
        };
        _cadButton = new ToolStripButton { Text = "Ctrl+Alt+Del", Enabled = false, ToolTipText = "Servis modunda kullanılabilir (Faz 5)" };
        _clipboardButton = new ToolStripButton
        {
            Text = "Panoyu paylaş",
            CheckOnClick = true,
            Checked = false, // her oturumda kapalı başlar (W-1)
            Enabled = false,
        };
        _clipboardButton.CheckedChanged += (_, _) =>
        {
            SetClipboardSharing(_clipboardButton.Checked);
            _view.Focus();
        };
        _fileButton = new ToolStripButton { Text = "Dosya gönder…", Enabled = false };
        _fileButton.Click += (_, _) => ChooseAndSendFile();
        _view.AllowDrop = true;
        _view.DragEnter += OnFileDragEnter;
        _view.DragOver += OnFileDragEnter;
        _view.DragDrop += OnFileDragDrop;
        var fullscreenButton = new ToolStripButton { Text = "Tam ekran (F11)" };
        fullscreenButton.Click += (_, _) => ToggleFullscreen();
        _disconnectButton = new ToolStripButton
        {
            Text = "Bağlantıyı kes",
            Alignment = ToolStripItemAlignment.Right,
            ForeColor = Ui.Danger,
        };
        _disconnectButton.Click += (_, _) => Close();

        _toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, RenderMode = ToolStripRenderMode.System, ShowItemToolTips = true };
        _toolbar.Items.AddRange([
            new ToolStripLabel("Monitör:"), _monitorBox, new ToolStripSeparator(),
            _keyboardButton, _scaleButton, _refreshButton, fullscreenButton, new ToolStripSeparator(),
            _clipboardButton, _fileButton, new ToolStripSeparator(),
            _cadButton, _disconnectButton,
        ]);

        _statusLabel = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _fileLabel = new ToolStripStatusLabel { Visible = false };
        _fileProgress = new ToolStripProgressBar { Visible = false, Minimum = 0, Maximum = 1000, Size = new Size(160, 16) };
        _fileCancel = new ToolStripStatusLabel { Text = "İptal", IsLink = true, Visible = false };
        _fileCancel.Click += (_, _) => _session?.CancelFile();
        _statusStrip = new StatusStrip();
        _statusStrip.Items.AddRange([_statusLabel, _fileLabel, _fileProgress, _fileCancel]);

        Controls.Add(_view);
        Controls.Add(_toolbar);
        Controls.Add(_statusStrip);
        UpdateButtons();
        SetControlsEnabled(false);

        ResumeLayout(false);
        PerformLayout();
    }

    protected override void OnLoad(EventArgs e)
    {
        // Pencere boyutu ekranın fiziksel pikselinden hesaplanır; otomatik DPI ölçeklemesinden SONRA atanır
        // (yapıcıda atansaydı 96 DPI birimi sayılıp bir kez daha büyütülürdü). base.OnLoad ortalamayı yapar.
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Size = new Size(Math.Max(LogicalToDeviceUnits(800), area.Width * 4 / 5), Math.Max(LogicalToDeviceUnits(600), area.Height * 4 / 5));
        base.OnLoad(e);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await ConnectAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Viewer bağlantısı beklenmedik hata", ex);
            Fail("Beklenmeyen bir hata oluştu. Ayrıntı için app.log dosyasına bakın.");
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_permissions != null && !_ended) _view.Focus();
    }

    // ───────────────────────────── Bağlantı ─────────────────────────────

    private async Task ConnectAsync()
    {
        while (!_closing)
        {
            _view.Overlay = $"{TargetLabel ?? Ui.FormatId(_targetId)} cihazına bağlanılıyor…";
            _statusLabel.Text = "Bağlanıyor…";
            ViewerSession session;
            try
            {
                session = Connector != null
                    ? await Connector(_cts.Token)
                    : await ViewerConnector.ConnectAsync(
                        _settings.ToEndpoint(), _identity, _targetId, _settings.DisplayName, _knownHosts, _cts.Token);
            }
            catch (HostKeyChangedException ex)
            {
                AppLog.Info("Bağlantı durdu: hedef cihazın kimlik anahtarı kayıtlı olandan farklı.");
                if (_closing) return;
                using var dlg = new KeyChangedForm(ex);
                if (dlg.ShowDialog(this) == DialogResult.Yes)
                {
                    try
                    {
                        _knownHosts.Trust(ex.TargetId, Convert.FromHexString(ex.ActualHex));
                        AppLog.Info("Kullanıcı değişen cihaz anahtarına güvendi.");
                        continue;
                    }
                    catch (Exception tex) when (tex is FormatException or IOException or UnauthorizedAccessException)
                    {
                        AppLog.Error("Yeni anahtar kaydedilemedi", tex);
                        Fail("Yeni anahtar kaydedilemedi.");
                        return;
                    }
                }
                Fail("Bağlantı iptal edildi: cihaz kimliği değişti.");
                return;
            }
            catch (LanIdMismatchException ex)
            {
                AppLog.Info($"Bağlantı durdu: yerel ağ ID uyuşmazlığı (aranan {ex.ExpectedId}, karşı cihaz {ex.ActualId}).");
                Fail($"Güvenlik uyarısı: bu adresteki cihaz {Ui.FormatId(ex.ExpectedId)} değil ({Ui.FormatId(ex.ActualId)}). " +
                     "Biri başka bir cihazın yerine geçmeye çalışıyor olabilir; bağlantı kesildi.");
                return;
            }
            catch (RelayException ex)
            {
                // Kod (temizlenmiş, [a-z0-9_]) ve Core'un sabit mesajı; içerik yok.
                AppLog.Info($"Bağlantı kurulamadı: kod={ex.Code}, {ex.Message}");
                Fail(Connector != null ? Ui.LanMessage(ex.Code) : Ui.RelayMessage(ex.Code));
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error("Bağlanılamadı", ex);
                Fail("Bağlanılamadı. Ağ bağlantınızı ve ayarları kontrol edin (ayrıntı: app.log).");
                return;
            }

            if (_closing)
            {
                await SafeDisposeAsync(session);
                return;
            }
            Attach(session);
            return;
        }
    }

    private void Attach(ViewerSession s)
    {
        _session = s;
        _targetId = s.TargetId; // yerel ağda IP ile bağlanıldıysa: anahtardan türetilen ID
        s.ConsentReceived += r => Ui.Post(this, () => OnConsent(r));
        s.ScreenInfoReceived += (mons, active) => Ui.Post(this, () => OnScreenInfo(mons, active));
        s.TilesReceived += OnTiles;                 // ağ iş parçacığında çözülür
        s.CursorReceived += c => Ui.Post(this, () => _view.SetCursor(c));
        s.ClipboardReceived += OnRemoteClipboard;
        s.Closed += reason => Ui.Post(this, () => OnEnded(reason));

        Text = $"{PeerLabel} ({Ui.FormatId(_targetId)}) – {Ui.Product}";
        _view.Overlay =
            $"Onay bekleniyor…\n\nGüvenlik kodu: {s.SecurityCode}\n\n" +
            "Karşı tarafın ekranında da aynı kod görünmeli.\nKodları telefonda karşılaştırın; farklıysa bağlantıyı kesin.";
        _statusLabel.Text = $"Güvenlik kodu: {s.SecurityCode} · Onay bekleniyor";

        var run = Task.Run(() => s.RunAsync(_cts.Token));
        _ = Task.Run(() => SendLoopAsync(s, run));
        _ = run.ContinueWith(t =>
        {
            if (t.IsFaulted) AppLog.Error("Viewer okuma döngüsü hata ile bitti", t.Exception?.GetBaseException());
            Ui.Post(this, () => OnEnded(t.IsFaulted ? "error" : "closed"));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void OnConsent(ConsentResult r)
    {
        if (_ended || _session == null) return;
        if (!r.Accepted)
        {
            Fail("Karşı taraf bağlantıyı reddetti.");
            return;
        }
        _permissions = r.Permissions;
        // Ad yoksa (host adını paylaşmıyor, W-6) "son bağlantılar"a boş ad kaydedilir; liste yalnızca ID'yi gösterir.
        Connected?.Invoke(_targetId, Ui.PeerNameOrNull(_session.PeerName) ?? "");

        var perms = new List<string> { "Görüntü" };
        if (r.Permissions.Control) perms.Add("Kontrol");
        if (r.Permissions.Clipboard) perms.Add("Pano");
        if (r.Permissions.FileTransfer) perms.Add("Dosya");
        _statusLabel.Text = $"Bağlı: {Ui.EscapeMnemonic(PeerLabel)} · Güvenlik kodu: {_session.SecurityCode} · İzinler: {string.Join(", ", perms)}"
                            + (r.Permissions.Control ? "" : " · Yalnızca izleme");
        if (!_gotImage) _view.Overlay = "Görüntü bekleniyor…";
        SetControlsEnabled(true);
        _view.InputEnabled = r.Permissions.Control;
        // Pano otomatik BAŞLAMAZ: host izin verse de teknisyen "Panoyu paylaş"ı açmalı (W-1). Düğme SetControlsEnabled'da etkinleşir.
        _view.Focus();
    }

    private void OnTiles(TileUpdate u)
    {
        _view.ApplyTiles(u);
        if (!_gotImage)
        {
            _gotImage = true;
            Ui.Post(this, () =>
            {
                if (!_ended) _view.Overlay = null;
            });
        }
    }

    private void OnScreenInfo(IReadOnlyList<MonitorInfo> monitors, int active)
    {
        _updatingMonitors = true;
        try
        {
            _monitorBox.Items.Clear();
            foreach (var m in monitors.Take(16))
                _monitorBox.Items.Add($"{m.Index + 1}: {m.Name} ({m.Width}×{m.Height}){(m.Primary ? " · birincil" : "")}");
            if (active >= 0 && active < _monitorBox.Items.Count) _monitorBox.SelectedIndex = active;
            _monitorBox.Enabled = !_ended && _monitorBox.Items.Count > 1;
        }
        finally
        {
            _updatingMonitors = false;
        }
    }

    /// <summary>Karşı tarafın adı; ad yoksa (boş/"?") hedef ID.</summary>
    private string PeerLabel => Ui.PeerNameOrNull(_session?.PeerName) ?? Ui.FormatId(_targetId);

    private void UpdateClipboardButton()
    {
        var allowed = !_ended && _permissions?.Clipboard == true;
        _clipboardButton.Enabled = allowed;
        if (!allowed && _clipboardButton.Checked) _clipboardButton.Checked = false; // CheckedChanged → durdurur
        _clipboardButton.ToolTipText = allowed
            ? "Açıkken kopyaladığınız metin karşı tarafa gider, karşı tarafın kopyaladığı metin panonuza yazılır. Parola kopyalamadan önce kapatın."
            : "Karşı taraf pano izni vermedi.";
    }

    private void SetClipboardSharing(bool on)
    {
        if (on && !_ended && _permissions?.Clipboard == true)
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
        if (_clipboard != null || !_shareClipboard) return;
        try
        {
            var cb = new WinClipboard();
            cb.TextChanged += t =>
            {
                if (_shareClipboard) Enqueue(s => s.SendClipboardAsync(t));
            };
            _clipboard = cb;
        }
        catch (Exception ex)
        {
            AppLog.Error("Pano izleyicisi başlatılamadı", ex);
            _clipboardButton.Checked = false; // anahtar "açık" görünüp çalışmıyor olmasın
        }
    }

    private void OnRemoteClipboard(string text)
    {
        // Ağ iş parçacığı. İzin yoksa (host zaten göndermemeli) veya teknisyen paylaşımı açmadıysa yok say (W-1).
        if (_permissions?.Clipboard != true || !_shareClipboard) return;
        _clipboard?.SetText(text);
    }

    private void OnEnded(string reason)
    {
        if (_ended) return;
        _ended = true;
        _view.InputEnabled = false;
        _outbox.Writer.TryComplete();
        StopClipboard();
        SetControlsEnabled(false);
        _session?.CancelFile(); // oturum kapandı: gönderim "connection_lost" ile biter
        _disconnectButton.Text = "Kapat";
        var text = reason switch
        {
            "user" => "Bağlantı sonlandırıldı.",
            "rejected" => "Karşı taraf bağlantıyı reddetti.",
            "timeout" => "Bağlantı zaman aşımına uğradı.",
            "error" => "Bağlantı bir hata nedeniyle kapandı.",
            "closed" => "Bağlantı kapandı.",
            _ => $"Bağlantı kapandı ({reason}).",
        };
        _view.Overlay = text;
        _statusLabel.Text = text;
    }

    private void Fail(string message)
    {
        _ended = true;
        _view.InputEnabled = false;
        _outbox.Writer.TryComplete();
        StopClipboard();
        SetControlsEnabled(false);
        _disconnectButton.Text = "Kapat";
        _view.Overlay = message;
        _statusLabel.Text = message;
    }

    // ───────────────────────────── Giden kuyruk ─────────────────────────────

    private void Enqueue(Func<ViewerSession, ValueTask> op)
    {
        if (_session == null) return;
        _outbox.Writer.TryWrite(op);
    }

    private async Task SendLoopAsync(ViewerSession s, Task run)
    {
        try
        {
            await foreach (var op in _outbox.Reader.ReadAllAsync())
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
                await _cts.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
            }
            // Okuma döngüsü de bitince _cts artık kullanılmaz: serbest bırak (bağlı oturumda önceden hiç dispose edilmiyordu).
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(10));
                _cts.Dispose();
            }
            catch (Exception)
            {
                // Okuma döngüsü hatası ContinueWith'te loglandı; zaman aşımında _cts açık kalır (nadir, zararsız).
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
            AppLog.Error("Viewer oturumu kapatılırken hata", ex);
        }
    }

    // ───────────────────────────── Araç çubuğu ─────────────────────────────

    private void ToggleKeyboardMode()
    {
        _view.ReleaseAllLocal();
        _view.Mode = _view.Mode == KeyboardMode.Physical ? KeyboardMode.Text : KeyboardMode.Physical;
        _settings.KeyboardMode = _view.Mode;
        _settings.Save();
        UpdateButtons();
        _view.Focus();
    }

    private void UpdateButtons()
    {
        _keyboardButton.Text = _view.Mode == KeyboardMode.Physical ? "Klavye: Fiziksel" : "Klavye: Metin";
        _scaleButton.Text = _view.FitToWindow ? "Ölçek: Sığdır" : "Ölçek: 1:1";
    }

    private void SetControlsEnabled(bool on)
    {
        _keyboardButton.Enabled = on && _permissions?.Control == true;
        _refreshButton.Enabled = on;
        _monitorBox.Enabled = on && _monitorBox.Items.Count > 1;
        _cadButton.Enabled = false; // Faz 5
        UpdateClipboardButton();
        UpdateFileButton();
    }

    // ───────────────────────────── Dosya gönderme (S3-2) ─────────────────────────────

    private bool _sendingFile;

    private bool CanSendFiles => !_ended && _session != null && _permissions?.FileTransfer == true;

    private void UpdateFileButton()
    {
        _fileButton.Enabled = CanSendFiles && !_sendingFile;
        _fileButton.ToolTipText = _permissions?.FileTransfer == true
            ? "Karşı tarafın İndirilenler klasörüne bir dosya gönderir (en fazla 4 GB). Pencereye sürükleyip bırakabilirsiniz."
            : "Karşı taraf dosya gönderme izni vermedi.";
    }

    private void OnFileDragEnter(object? sender, DragEventArgs e)
    {
        e.Effect = CanSendFiles && !_sendingFile && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnFileDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        if (paths.Length > 1)
        {
            ShowFileStatus("Tek seferde bir dosya gönderilebilir.", warn: true);
            return;
        }
        StartSendFile(paths[0]);
    }

    private void ChooseAndSendFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Gönderilecek dosyayı seçin",
            CheckFileExists = true,
            Multiselect = false,
            DereferenceLinks = true,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) StartSendFile(dlg.FileName);
        _view.Focus();
    }

    private void StartSendFile(string path)
    {
        var session = _session;
        if (session == null || !CanSendFiles) return;
        if (_sendingFile)
        {
            ShowFileStatus(FileMessage(FileTransferReasons.Busy, ""), warn: true);
            return;
        }
        if (Directory.Exists(path))
        {
            ShowFileStatus("Klasör gönderilemez; yalnızca tek bir dosya seçin.", warn: true);
            return;
        }

        _sendingFile = true;
        UpdateFileButton();
        var name = Path.GetFileName(path);
        ShowFileStatus($"Hazırlanıyor: {name}", warn: false);
        _fileProgress.Value = 0;
        _fileProgress.Visible = true;
        _fileCancel.Visible = true;

        long lastUi = 0;
        var progress = new InlineProgress(p =>
        {
            // Her 64 KiB'ta bir rapor gelir; arayüz en fazla ~10 kez/sn güncellenir.
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref lastUi) < 100 && p.Sent < p.Total) return;
            Interlocked.Exchange(ref lastUi, now);
            Ui.Post(this, () => OnFileProgress(p));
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
                AppLog.Error("Dosya gönderimi beklenmedik hata", ex);
                r = FileTransferResult.Fail(name, 0, FileTransferReasons.Io);
            }
            // Yalnızca sonuç kodu loglanır; dosya adı/içerik değil.
            AppLog.Info($"Dosya gönderimi bitti: {(r.Ok ? "ok" : r.Reason)}, boyut={r.Size}");
            Ui.Post(this, () => OnFileFinished(r));
        });
    }

    private void OnFileProgress(FileTransferProgress p)
    {
        if (!_sendingFile) return;
        _fileProgress.Value = p.Total == 0 ? 1000 : (int)Math.Clamp(p.Sent * 1000 / p.Total, 0, 1000);
        _fileLabel.Text = p.Sent == 0
            ? $"Hazırlanıyor: {Ui.EscapeMnemonic(p.Name)}"
            : $"Gönderiliyor: {Ui.EscapeMnemonic(p.Name)} – {FormatBytes(p.Sent)} / {FormatBytes(p.Total)}";
    }

    private void OnFileFinished(FileTransferResult r)
    {
        _sendingFile = false;
        _fileProgress.Visible = false;
        _fileCancel.Visible = false;
        ShowFileStatus(FileMessage(r.Ok ? null : r.Reason, r.Name), warn: !r.Ok);
        UpdateFileButton();
    }

    private void ShowFileStatus(string text, bool warn)
    {
        _fileLabel.Text = Ui.EscapeMnemonic(text);
        _fileLabel.ForeColor = warn ? Ui.Danger : SystemColors.ControlText;
        _fileLabel.Visible = true;
    }

    internal static string FileMessage(string? reason, string name) => reason switch
    {
        null => $"Dosya gönderildi: {name} (karşı tarafın İndirilenler klasörüne)",
        FileTransferReasons.Rejected => "Karşı taraf dosyayı kabul etmedi.",
        FileTransferReasons.HashMismatch => "Dosya bozuk ulaştı (doğrulama başarısız) ve karşı tarafta silindi. Yeniden deneyin.",
        FileTransferReasons.TooLarge => "Dosya çok büyük (en fazla 4 GB).",
        FileTransferReasons.Io => "Dosya okunamadı ya da karşı tarafta kaydedilemedi (disk dolu olabilir).",
        FileTransferReasons.Cancelled => "Dosya gönderimi iptal edildi.",
        FileTransferReasons.NoPermission => "Karşı taraf dosya gönderme izni vermedi.",
        FileTransferReasons.BadName => "Dosya adı güvenli değil (ör. CON, NUL gibi ayrılmış ad veya özel karakter). Dosyayı yeniden adlandırıp deneyin.",
        FileTransferReasons.Busy => "Başka bir dosya gönderiliyor; bitmesini bekleyin.",
        FileTransferReasons.ConnectionLost => "Bağlantı koptu; dosya gönderilemedi.",
        _ => $"Dosya gönderilemedi ({reason}).",
    };

    private static string FormatBytes(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / (1024.0 * 1024):0.#} MB",
        _ => $"{b / (1024.0 * 1024 * 1024):0.##} GB",
    };

    /// <summary>Raporu hemen (gönderen iş parçacığında) işler; arayüze aktarma çağıranda.</summary>
    private sealed class InlineProgress(Action<FileTransferProgress> report) : IProgress<FileTransferProgress>
    {
        public void Report(FileTransferProgress value) => report(value);
    }

    private void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _savedState = WindowState;
            _savedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            _toolbar.Visible = false;
            _statusStrip.Visible = false;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            Bounds = Screen.FromControl(this).Bounds;
            _fullscreen = true;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            _toolbar.Visible = true;
            _statusStrip.Visible = true;
            Bounds = _savedBounds;
            WindowState = _savedState;
            _fullscreen = false;
        }
        _view.Focus();
    }

    // ───────────────────────────── Kapanış ─────────────────────────────

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        _closing = true;
        _view.ReleaseAllLocal();      // tuş bırakmaları kuyruğa girer
        _view.InputEnabled = false;
        _outbox.Writer.TryComplete(); // gönderici kuyruğu boşaltıp CLOSE gönderir, sonra iptal eder
        _session?.CancelFile();
        if (_session == null) _cts.Cancel(); // hâlâ bağlanıyorsa bağlantıyı iptal et
        StopClipboard();
    }

    private void StopClipboard()
    {
        _shareClipboard = false;
        var cb = _clipboard;
        _clipboard = null;
        cb?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _session == null) _cts.Dispose();
        base.Dispose(disposing);
    }
}
