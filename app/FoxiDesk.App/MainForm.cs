using FoxiDesk.App.Host;
using FoxiDesk.App.Viewer;
using FoxiDesk.Core.Net;
using FoxiDesk.Windows;
using FoxiDesk.Windows.Identity;

namespace FoxiDesk.App;

/// <summary>
/// Ana pencere: kendi ID'n, host durumu, "Bağlan" kutusu, son bağlantılar, ayarlar.
/// Açılışta <see cref="HostAgent"/> başlatılır (gelen bağlantılar her zaman onay penceresinden geçer).
/// </summary>
internal sealed class MainForm : Form
{
    private sealed record HostRuntime(HostAgent Agent, WindowsHostPlatform Platform, CancellationTokenSource Cts, Task Run);

    private readonly AppSettings _settings;
    private readonly CngDeviceIdentity _identity;
    private readonly ConsentPromptAdapter _consent;
    private readonly Label _id;
    private readonly Label _status;
    private readonly TextBox _target;
    private readonly ListBox _recent;
    private readonly ToolTip _tips = new();
    private readonly UpdateNotifier _updates;

    private HostRuntime? _host;
    private SessionBanners? _banner;
    private NotifyIcon? _tray;
    private string? _myId;
    private IKnownHosts? _knownHosts;
    private bool _shuttingDown;
    private bool _closeAfterShutdown;

    public MainForm(AppSettings settings, CngDeviceIdentity identity)
    {
        _settings = settings;
        _identity = identity;
        _consent = new ConsentPromptAdapter(this, settings);

        Text = Ui.Product;
        Icon = Ui.AppIcon;
        StartPosition = FormStartPosition.CenterScreen;
        // Tasarım birimi 96 DPI piksel: ResumeLayout sırasında piksel boyutları (MaximumSize, MinimumSize, Padding…)
        // ekran DPI'sına ölçeklenir. AutoScaleDimensions olmadan 150–200% ölçekte metin sıkışıyordu.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 560);
        MinimumSize = new Size(420, 480);
        BackColor = Ui.Light;
        Font = Ui.Font(10);

        var header = new Panel { Dock = DockStyle.Top, Height = 52, BackColor = Ui.Dark };
        var title = new Label
        {
            Text = Ui.Product,
            ForeColor = Ui.Light,
            Font = Ui.Font(16, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(16, 12),
        };
        var accent = new Panel { Dock = DockStyle.Bottom, Height = 4, BackColor = Ui.Primary };
        header.Controls.Add(title);
        header.Controls.Add(accent);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(16, 12, 16, 12),
        };
        body.RowStyles.Clear();

        body.Controls.Add(new Label { Text = "Benim ID'm", AutoSize = true, ForeColor = Color.DimGray });

        var idRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        _id = new Label { Text = Ui.FormatId(null), Font = Ui.Font(26, FontStyle.Bold), ForeColor = Ui.Dark, AutoSize = true };
        var copy = new Button { Text = "Kopyala", AutoSize = true, Margin = new Padding(12, 14, 0, 0) };
        copy.Click += (_, _) => CopyId();
        _tips.SetToolTip(copy, "ID'yi panoya kopyala");
        idRow.Controls.Add(_id);
        idRow.Controls.Add(copy);
        body.Controls.Add(idRow);

        // MaximumSize: uzun hata metinleri (relay hataları) pencere genişliğinde alt satıra kaysın.
        _status = new Label { Text = "Başlatılıyor…", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 0, 3, 12), MaximumSize = new Size(420, 0) };
        body.Controls.Add(_status);

        body.Controls.Add(new Label { Text = "Uzak cihaza bağlan", AutoSize = true, Font = Ui.Font(11, FontStyle.Bold) });
        var connectRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        _target = new TextBox { Width = 200, Font = Ui.Font(14), PlaceholderText = "123 456 789", MaxLength = 15 };
        _target.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                ConnectTo(_target.Text, null);
            }
        };
        var connect = new Button
        {
            Text = "Bağlan",
            AutoSize = true,
            MinimumSize = new Size(100, 34),
            BackColor = Ui.Primary,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = Ui.Font(10, FontStyle.Bold),
            Margin = new Padding(8, 2, 0, 0),
        };
        connect.FlatAppearance.BorderSize = 0;
        connect.Click += (_, _) => ConnectTo(_target.Text, null);
        connectRow.Controls.Add(_target);
        connectRow.Controls.Add(connect);
        body.Controls.Add(connectRow);

        body.Controls.Add(new Label { Text = "Son bağlantılar", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 14, 3, 3) });
        _recent = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        _recent.DoubleClick += (_, _) =>
        {
            if (_recent.SelectedItem is RecentItem r) ConnectTo(r.Device.Id, r.Device.Name);
        };
        _recent.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _recent.SelectedItem is RecentItem r) ConnectTo(r.Device.Id, r.Device.Name);
        };
        body.Controls.Add(_recent);
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (var i = 0; i < 6; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var settingsButton = new Button { Text = "Ayarlar", AutoSize = true, MinimumSize = new Size(100, 30) };
        settingsButton.Click += async (_, _) => await OpenSettingsAsync();
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 0, 12, 10), FlowDirection = FlowDirection.RightToLeft };
        bottom.Controls.Add(settingsButton);

        _updates = new UpdateNotifier(this);

        Controls.Add(body);
        Controls.Add(bottom);
        Controls.Add(_updates.Strip); // başlığın hemen altında (gizli)
        Controls.Add(header);

        RefreshRecent();

        ResumeLayout(false);
        PerformLayout();
    }

    private sealed record RecentItem(RecentDevice Device)
    {
        public override string ToString() =>
            string.IsNullOrWhiteSpace(Device.Name) ? Ui.FormatId(Device.Id) : $"{Ui.FormatId(Device.Id)}   —   {Device.Name}";
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _updates.Start(_settings);
        if (!_settings.IsRelayConfigured)
        {
            SetStatusText("Relay sunucusu ayarlanmamış. Lütfen Ayarlar'dan relay sunucusunu ve pinini girin.", warn: true);
            BeginInvoke(async () => await OpenSettingsAsync());
            return;
        }
        StartHost();
    }

    // ───────────────────────────── Host ─────────────────────────────

    private void StartHost()
    {
        if (_host != null || _shuttingDown) return;
        if (!_settings.IsRelayConfigured)
        {
            SetStatusText("Relay sunucusu ayarlanmamış.", warn: true);
            return;
        }

        WindowsHostPlatform? platform = null;
        try
        {
            platform = new WindowsHostPlatform(_consent, _settings.DisplayName);
            var audit = new JsonLinesAuditLog(AppPaths.AuditFile());
            var agent = new HostAgent(_settings.ToEndpoint(), _identity, platform, audit);
            agent.IdAssigned += id => Ui.Post(this, () => SetId(id));
            agent.StatusChanged += s => Ui.Post(this, () => SetStatus(s));
            // Core olayı seyreltir (kod değişince veya aynı kod ≥60 sn sonra): log taşmaz.
            agent.ConnectionError += e =>
            {
                AppLog.Info($"Relay bağlantı hatası: kod={e.Code}, {e.Message}");
                Ui.Post(this, () =>
                {
                    if (_host?.Agent == agent) SetStatus(agent.Status);
                });
            };
            agent.SessionStarted += info => Ui.Post(this, () => OnSessionStarted(info));
            agent.SessionEnded += (info, reason) => Ui.Post(this, () => OnSessionEnded(reason));

            var cts = new CancellationTokenSource();
            var run = Task.Run(() => agent.RunAsync(cts.Token));
            _ = run.ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    AppLog.Error("Host döngüsü hata ile bitti", t.Exception?.GetBaseException());
                    Ui.Post(this, () => SetStatusText("Bağlantı kabul etme başlatılamadı. Ayrıntı için app.log dosyasına bakın.", warn: true));
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            _host = new HostRuntime(agent, platform, cts, run);
            platform = null;
            SetId(agent.Id);
            SetStatus(agent.Status);
        }
        catch (Exception ex)
        {
            AppLog.Error("Host başlatılamadı", ex);
            SetStatusText("Bağlantı kabul etme başlatılamadı. Ayrıntı için app.log dosyasına bakın.", warn: true);
        }
        finally
        {
            platform?.Dispose();
        }
    }

    private async Task StopHostAsync()
    {
        var h = _host;
        _host = null;
        CloseSessionUi();
        if (h == null) return;
        await h.Cts.CancelAsync();
        try
        {
            await h.Run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // İptal/zaman aşımı beklenir; hata ContinueWith'te loglandı.
        }
        try
        {
            await h.Agent.DisposeAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("HostAgent kapatılamadı", ex);
        }
        h.Platform.Dispose();
        h.Cts.Dispose();
        SetId(null);
    }

    /// <summary>
    /// Windows kapanışında eşzamanlı durdurma: iptal + en fazla <paramref name="timeout"/> bekleme. Bekleme thread havuzunda
    /// yapılır (UI bağlamı yakalanmaz → kilitlenme olmaz). Süre aşılırsa süreç zaten sonlanacağı için bırakılır.
    /// </summary>
    private void StopHostForShutdown(TimeSpan timeout)
    {
        var h = _host;
        _host = null;
        try
        {
            CloseSessionUi();
        }
        catch (Exception ex)
        {
            AppLog.Error("Kapatma sırasında hata", ex);
        }
        if (h == null) return;
        try
        {
            h.Cts.Cancel();
            var stop = Task.Run(async () =>
            {
                try { await h.Run.ConfigureAwait(false); }
                catch (Exception) { /* iptal beklenir; hata ContinueWith'te loglandı */ }
                await h.Agent.DisposeAsync().ConfigureAwait(false);
                h.Platform.Dispose();
            });
            if (!stop.Wait(timeout))
                AppLog.Info("Windows kapanışı: host zamanında durmadı, beklenmeden çıkılıyor.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Kapatma sırasında hata", ex);
        }
    }

    private void SetId(string? id)
    {
        _myId = id;
        _id.Text = Ui.FormatId(id);
    }

    private void SetStatus(HostAgentStatus s)
    {
        // Bağlanamıyorsa (yanlış pin, relay kapalı…) "bağlanıyor…" yerine nedeni göster; ajan arka planda denemeyi sürdürür.
        if (s is HostAgentStatus.Connecting or HostAgentStatus.Reconnecting && _host?.Agent.LastError is { } error)
        {
            _status.Text = Ui.RelayMessage(error.Code, hostSide: true) + Environment.NewLine + "Arka planda yeniden deneniyor…";
            _status.ForeColor = Ui.Danger;
            return;
        }
        var text = s switch
        {
            HostAgentStatus.Connecting => "Relay sunucusuna bağlanıyor…",
            HostAgentStatus.Online => "● Çevrimiçi — bağlantı isteklerini kabul etmeye hazır",
            HostAgentStatus.Reconnecting => "Relay sunucusuyla bağlantı koptu, yeniden bağlanılıyor…",
            HostAgentStatus.InSession => "● Oturumda — bu bilgisayar şu anda uzaktan görüntüleniyor",
            HostAgentStatus.Stopped => "Durduruldu",
            _ => s.ToString(),
        };
        SetStatusText(text, warn: s is HostAgentStatus.Reconnecting or HostAgentStatus.Stopped);
        _status.ForeColor = s switch
        {
            HostAgentStatus.Online => Color.SeaGreen,
            HostAgentStatus.InSession => Ui.Danger,
            HostAgentStatus.Reconnecting or HostAgentStatus.Stopped => Color.DarkGoldenrod,
            _ => Color.DimGray,
        };
    }

    private void SetStatusText(string text, bool warn)
    {
        _status.Text = text;
        _status.ForeColor = warn ? Color.DarkGoldenrod : Color.DimGray;
    }

    private void OnSessionStarted(SessionInfo info)
    {
        CloseSessionUi();
        _banner = new SessionBanners(info); // her monitörde bir bant (W-4)
        _banner.DisconnectRequested += DisconnectActiveSession;
        _banner.Show();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Bağlantıyı kes", null, (_, _) => DisconnectActiveSession());
        menu.Items.Add($"{Ui.Product} penceresini göster", null, (_, _) => ShowMain());
        var peer = Ui.PeerNameOrNull(info.PeerName) ?? "Adını belirtmeyen biri";
        var tip = $"{Ui.Product}: {peer} bağlı";
        _tray = new NotifyIcon
        {
            Icon = Ui.AppIcon,
            Text = tip.Length > 60 ? tip[..60] : tip,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowMain();
        _tray.ShowBalloonTip(5000, Ui.Product, $"{peer} bu bilgisayara bağlandı.", ToolTipIcon.Warning);
    }

    private void OnSessionEnded(string reason)
    {
        CloseSessionUi();
        AppLog.Info($"Host oturumu bitti ({reason}).");
    }

    private void CloseSessionUi()
    {
        if (_banner != null)
        {
            _banner.CloseAll();
            _banner = null;
        }
        if (_tray != null)
        {
            _tray.Visible = false;
            var menu = _tray.ContextMenuStrip;
            _tray.Dispose();
            menu?.Dispose();
            _tray = null;
        }
    }

    private void DisconnectActiveSession()
    {
        try
        {
            _host?.Agent.DisconnectActiveSession();
        }
        catch (Exception ex)
        {
            AppLog.Error("Oturum kesilemedi", ex);
        }
    }

    private void ShowMain()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
    }

    // ───────────────────────────── Viewer ─────────────────────────────

    private void ConnectTo(string input, string? knownName)
    {
        var id = Ui.ParseId(input);
        if (id == null)
        {
            MessageBox.Show(this, "Lütfen 9 haneli bir ID girin (ör. 482 913 075).", Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (id == _myId)
        {
            MessageBox.Show(this, "Kendi cihazınıza bağlanamazsınız.", Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!_settings.IsRelayConfigured)
        {
            MessageBox.Show(this, "Önce Ayarlar'dan relay sunucusunu ve pin değerini girin.", Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        IKnownHosts known;
        try
        {
            known = _knownHosts ??= new FileKnownHosts(AppPaths.KnownHostsFile);
        }
        catch (Exception ex)
        {
            AppLog.Error("Bilinen cihazlar dosyası açılamadı", ex);
            MessageBox.Show(this, "Bilinen cihazlar dosyası açılamadı. Ayrıntı için app.log dosyasına bakın.", Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var viewer = new ViewerForm(_settings, _identity, known, id, knownName);
        viewer.Connected += (peerId, peerName) =>
        {
            _settings.TouchRecent(peerId, peerName);
            _settings.Save();
            RefreshRecent();
        };
        viewer.Show();
    }

    private void RefreshRecent()
    {
        _recent.BeginUpdate();
        _recent.Items.Clear();
        foreach (var d in _settings.RecentDevices) _recent.Items.Add(new RecentItem(d));
        _recent.EndUpdate();
    }

    private void CopyId()
    {
        if (string.IsNullOrEmpty(_myId)) return;
        try
        {
            Clipboard.SetText(Ui.FormatId(_myId));
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Pano meşgul; kullanıcı tekrar deneyebilir.
        }
    }

    private async Task OpenSettingsAsync()
    {
        using var dlg = new SettingsForm(_settings);
        var before = (_settings.RelayHost, _settings.RelayPort, _settings.RelayPin, _settings.DisplayName);
        var updateBefore = (_settings.UpdateBaseUrl, _settings.UpdateChannel);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (updateBefore != (_settings.UpdateBaseUrl, _settings.UpdateChannel)) _updates.Start(_settings);
        var after = (_settings.RelayHost, _settings.RelayPort, _settings.RelayPin, _settings.DisplayName);
        if (before != after || _host == null)
        {
            await StopHostAsync();
            StartHost();
        }
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (_closeAfterShutdown)
        {
            base.OnFormClosing(e);
            return;
        }
        if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing)
        {
            // Windows kapanıyor / Görev Yöneticisi: kapanışı ENGELLEME (e.Cancel = false). Host'u kısa süre sınırıyla
            // eşzamanlı durdur; aksi halde Windows "bu uygulama kapanmayı engelliyor" ekranı gösterir.
            _shuttingDown = true;
            _closeAfterShutdown = true;
            StopHostForShutdown(TimeSpan.FromSeconds(2));
            base.OnFormClosing(e);
            return;
        }
        e.Cancel = true;
        if (_shuttingDown) return;
        _shuttingDown = true;
        _updates.Stop();
        Hide();
        foreach (var f in Application.OpenForms.OfType<ViewerForm>().ToList()) f.Close();
        try
        {
            await StopHostAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Kapatma sırasında hata", ex);
        }
        _closeAfterShutdown = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
            _updates.Dispose();
            CloseSessionUi();
        }
        base.Dispose(disposing);
    }
}
