using System.Drawing.Drawing2D;
using FoxiDesk.Core.Net;
using Microsoft.Win32;

namespace FoxiDesk.App.Host;

/// <summary>
/// Oturum bantlarının yöneticisi: HER monitörde bir bant (W-4). Viewer hangi monitörü izlerse izlesin, o ekranın
/// önündeki kullanıcı bandı görür. Ekran düzeni değişince (monitör takma/çıkarma, çözünürlük) bantlar yeniden oluşturulur.
/// UI iş parçacığında oluşturulmalı ve kullanılmalıdır.
/// </summary>
internal sealed class SessionBanners
{
    private readonly SessionInfo _session;
    private readonly SynchronizationContext? _ui;
    private readonly List<SessionBanner> _banners = [];
    private bool _shown;
    private bool _closed;

    public event Action? DisconnectRequested;

    public SessionBanners(SessionInfo session)
    {
        _session = session;
        _ui = SynchronizationContext.Current;
    }

    public void Show()
    {
        if (_closed || _shown) return;
        _shown = true;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Rebuild();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // SystemEvents abone olan iş parçacığının bağlamına göndermeye çalışır; yine de UI'ya garantiyle aktar.
        if (_ui != null && SynchronizationContext.Current != _ui) _ui.Post(_ => Rebuild(), null);
        else Rebuild();
    }

    private void Rebuild()
    {
        if (_closed) return;
        // Önce yenileri göster, sonra eskileri kapat: geçişte bantsız an olmasın.
        var old = _banners.ToArray();
        _banners.Clear();
        foreach (var screen in Screen.AllScreens)
            Add(new SessionBanner(_session, screen.DeviceName, screen.Bounds));
        if (_banners.Count == 0)
            Add(new SessionBanner(_session, null, Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768)));
        foreach (var b in old) b.CloseBanner();
    }

    private void Add(SessionBanner b)
    {
        b.DisconnectRequested += () => DisconnectRequested?.Invoke();
        _banners.Add(b);
        b.Show();
    }

    /// <summary>Oturum bittiğinde tüm bantları kapatmanın tek yolu.</summary>
    public void CloseAll()
    {
        if (_closed) return;
        _closed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; // statik olay: abonelik kalırsa sızar
        foreach (var b in _banners) b.CloseBanner();
        _banners.Clear();
    }
}

/// <summary>
/// Host oturumu sürerken bir monitörün üst ortasında HER ZAMAN görünen bant (PLAN §5 kural 1, YOL-HARITASI §4.1).
/// Her monitör için bir tane oluşturulur (<see cref="SessionBanners"/>).
/// TopMost, görev çubuğunda yok (WS_EX_TOOLWINDOW), odak çalmaz (WS_EX_NOACTIVATE), taşınamaz, kullanıcı kapatamaz.
/// Her saniye TopMost yeniden uygulanır ve gizlenmişse geri getirilir. Yalnızca <see cref="CloseBanner"/> kapatır.
/// </summary>
internal sealed class SessionBanner : Form
{
    private readonly SessionInfo _session;
    private readonly string? _deviceName;
    private Rectangle _screenBounds;
    private readonly Label _text;
    private readonly Button _disconnect;
    private readonly System.Windows.Forms.Timer _timer;
    private bool _allowClose;

    public event Action? DisconnectRequested;

    public SessionBanner(SessionInfo session, string? deviceName, Rectangle screenBounds)
    {
        _session = session;
        _deviceName = deviceName;
        _screenBounds = screenBounds;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        // Tasarım birimi 96 DPI piksel: ResumeLayout sırasında piksel boyutları (MaximumSize, MinimumSize, Padding…)
        // ekran DPI'sına ölçeklenir. AutoScaleDimensions olmadan 150–200% ölçekte metin sıkışıyordu.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Ui.Dark;
        ForeColor = Ui.Light;
        Font = Ui.Font(10, FontStyle.Bold);
        Padding = new Padding(30, 4, 6, 4);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Text = $"{Ui.Product} bağlantısı";

        var flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Dock = DockStyle.Fill,
            BackColor = Ui.Dark,
        };
        // UseMnemonic = false: karşı tarafın adındaki '&' kısayol önekine dönüşmesin, olduğu gibi görünsün (W-5).
        _text = new Label { AutoSize = true, Margin = new Padding(0, 8, 12, 0), ForeColor = Ui.Light, UseMnemonic = false };
        _disconnect = new Button
        {
            Text = "Bağlantıyı kes",
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = Ui.Danger,
            ForeColor = Color.White,
            TabStop = false,
            Margin = new Padding(0, 2, 0, 2),
        };
        _disconnect.FlatAppearance.BorderSize = 0;
        _disconnect.Click += (_, _) => DisconnectRequested?.Invoke();
        flow.Controls.Add(_text);
        flow.Controls.Add(_disconnect);
        Controls.Add(flow);

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => Reassert();
        UpdateText();

        ResumeLayout(false);
        PerformLayout();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Reposition();
        _timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // Kırmızı "kayıt" noktası (emoji yazı tipine bağımlı olmamak için elle çizilir).
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(Ui.Danger);
        var d = Math.Max(10, Font.Height - 4);
        e.Graphics.FillEllipse(b, LogicalToDeviceUnits(10), (Height - d) / 2, d, d);
    }

    private void UpdateText()
    {
        var elapsed = DateTimeOffset.Now - _session.StartedAt;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var name = Ui.PeerNameOrNull(_session.PeerName) ?? "adını belirtmeyen biri";
        _text.Text = $"{Ui.Product} ile bağlı: {name} · {Ui.FormatDuration(elapsed)}";
    }

    private void Reassert()
    {
        UpdateText();
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        if (!Visible) Show();
        Reposition();
    }

    private void Reposition()
    {
        // Monitörün güncel sınırları (yeniden oluşturma gelmeden önceki çözünürlük değişikliği de yakalansın).
        if (_deviceName != null)
        {
            var current = Array.Find(Screen.AllScreens, s => s.DeviceName == _deviceName);
            if (current != null) _screenBounds = current.Bounds;
        }
        var area = _screenBounds;
        var x = area.Left + (area.Width - Width) / 2;
        var y = area.Top;
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    /// <summary>Oturum bittiğinde bandı kapatmanın tek yolu.</summary>
    public void CloseBanner()
    {
        _allowClose = true;
        _timer.Stop();
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Kullanıcı (Alt+F4 vb.) kapatamaz; yalnızca oturum bitince veya Windows kapanırken kapanır.
        if (!_allowClose && e.CloseReason is CloseReason.UserClosing or CloseReason.None)
        {
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case NativeMethods.WM_MOUSEACTIVATE:
                m.Result = NativeMethods.MA_NOACTIVATE;
                return;
            case NativeMethods.WM_SYSCOMMAND:
                var cmd = (int)m.WParam & 0xFFF0;
                const int ScMove = 0xF010, ScClose = 0xF060, ScMinimize = 0xF020, ScSize = 0xF000;
                if (cmd is ScMove or ScClose or ScMinimize or ScSize) return;
                break;
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
