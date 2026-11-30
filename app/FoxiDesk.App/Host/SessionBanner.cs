using System.Drawing.Drawing2D;
using FoxiDesk.Core.Net;

namespace FoxiDesk.App.Host;

/// <summary>
/// Host oturumu sürerken ekranın üst ortasında HER ZAMAN görünen bant (PLAN §5 kural 1, YOL-HARITASI §4.1).
/// TopMost, görev çubuğunda yok (WS_EX_TOOLWINDOW), odak çalmaz (WS_EX_NOACTIVATE), taşınamaz, kullanıcı kapatamaz.
/// Her saniye TopMost yeniden uygulanır ve gizlenmişse geri getirilir. Yalnızca <see cref="CloseBanner"/> kapatır.
/// </summary>
internal sealed class SessionBanner : Form
{
    private readonly SessionInfo _session;
    private readonly Label _text;
    private readonly Button _disconnect;
    private readonly System.Windows.Forms.Timer _timer;
    private bool _allowClose;

    public event Action? DisconnectRequested;

    public SessionBanner(SessionInfo session)
    {
        _session = session;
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
        Text = $"{Ui.Product} oturumu";

        var flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Dock = DockStyle.Fill,
            BackColor = Ui.Dark,
        };
        _text = new Label { AutoSize = true, Margin = new Padding(0, 8, 12, 0), ForeColor = Ui.Light };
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
        _text.Text = $"{Ui.Product} ile bağlı: {_session.PeerName} · {Ui.FormatDuration(elapsed)}";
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
        var area = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1024, 768);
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
