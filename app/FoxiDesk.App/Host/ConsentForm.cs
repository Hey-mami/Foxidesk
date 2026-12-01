using FoxiDesk.Core.Platform;

namespace FoxiDesk.App.Host;

/// <summary>
/// Host kullanıcısına bağlantı isteğini soran pencere (PLAN §5: varsayılan her bağlantıda onay).
/// Varsayılan düğme ve odak "Reddet"tir (Enter kabul etmez). 30 sn içinde karar verilmezse reddedilir.
/// Uyarı metni sabittir, ayarlardan kapatılamaz.
/// </summary>
internal sealed class ConsentForm : Form
{
    public const string ScamWarning =
        "Bu kişiyi tanımıyorsanız REDDEDİN. Bankanız veya devlet kurumları sizi asla bu şekilde aramaz.";

    private const int TimeoutSeconds = 30;

    private readonly Button _reject;
    private readonly Button _accept;
    private readonly CheckBox _control;
    private readonly CheckBox _clipboard;
    private readonly CheckBox _files;
    private readonly Label _countdown;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly DateTime _deadline;
    private readonly DateTime _acceptEnableAt;
    private bool _decided;

    /// <summary>Karar: (sonuç, bu cihazı engelle).</summary>
    public event Action<ConsentResult, bool>? Decided;

    public ConsentForm(ConsentRequest request)
    {
        Text = $"{Ui.Product} – Bağlantı isteği";
        Icon = Ui.AppIcon;
        TopMost = true;
        ShowInTaskbar = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        // Tasarım birimi 96 DPI piksel: ResumeLayout sırasında piksel boyutları (MaximumSize, MinimumSize, Padding…)
        // ekran DPI'sına ölçeklenir. AutoScaleDimensions olmadan 150–200% ölçekte metin sıkışıyordu.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Ui.Light;
        Font = Ui.Font(10);
        Padding = new Padding(16);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };

        layout.Controls.Add(new Label
        {
            Text = Ui.PeerNameOrNull(request.PeerName) is { } name
                ? $"{name} bu bilgisayara bağlanmak istiyor."
                : "Adını belirtmeyen biri bu bilgisayara bağlanmak istiyor.",
            UseMnemonic = false, // karşı tarafın adı: '&' kısayol sayılmasın (W-5)
            Font = Ui.Font(13, FontStyle.Bold),
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Margin = new Padding(0, 0, 0, 6),
        });

        var verified = request.PeerVerified;
        layout.Controls.Add(new Label
        {
            Text = verified
                ? $"✔ Doğrulanmış firma: {request.PeerOrganization ?? "?"}"
                : "⚠ Doğrulanmamış kişi — kim olduğunu telefonla veya yüz yüze teyit edin.",
            ForeColor = verified ? Color.SeaGreen : Ui.Danger,
            UseMnemonic = false, // firma adı dışarıdan gelir (W-5)
            Font = Ui.Font(10, FontStyle.Bold),
            AutoSize = true,
            MaximumSize = new Size(520, 0),
        });

        layout.Controls.Add(new Label { Text = "Güvenlik kodu", AutoSize = true, Margin = new Padding(0, 12, 0, 0) });
        layout.Controls.Add(new Label
        {
            Text = request.SecurityCode,
            Font = Ui.Font(30, FontStyle.Bold),
            ForeColor = Ui.Dark,
            AutoSize = true,
        });
        layout.Controls.Add(new Label
        {
            Text = "Bu kod, bağlanan kişinin ekranındaki kodla birebir aynı olmalı. Farklıysa REDDEDİN.",
            AutoSize = true,
            MaximumSize = new Size(520, 0),
        });
        layout.Controls.Add(new Label
        {
            Text = $"Cihaz parmak izi: {Ui.ShortFingerprint(request.PeerFingerprintHex)}",
            ForeColor = Color.DimGray,
            AutoSize = true,
            Margin = new Padding(0, 6, 0, 0),
        });

        layout.Controls.Add(new Label
        {
            Text = ScamWarning,
            BackColor = Ui.Danger,
            ForeColor = Color.White,
            Font = Ui.Font(11, FontStyle.Bold),
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Padding = new Padding(10),
            Margin = new Padding(0, 12, 0, 12),
        });

        var view = new CheckBox { Text = "Ekranı görebilir", Checked = true, Enabled = false, AutoSize = true };
        // En az yetki (Kural 11, W-3): yalnızca görüntü varsayılan; kontrol ve pano kullanıcı işaretlerse verilir.
        _control = new CheckBox { Text = "Kontrol edebilir (fare ve klavye)", Checked = false, AutoSize = true };
        _clipboard = new CheckBox { Text = "Pano (kopyala/yapıştır)", Checked = false, AutoSize = true };
        // S3-2: dosya izni de varsayılan kapalı. Gelen dosyalar İndirilenler klasörüne "internetten indirilmiş" işaretiyle yazılır.
        _files = new CheckBox { Text = "Dosya gönderebilir (İndirilenler klasörüne)", Checked = false, AutoSize = true };
        layout.Controls.Add(view);
        layout.Controls.Add(_control);
        layout.Controls.Add(_clipboard);
        layout.Controls.Add(_files);

        _countdown = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 10, 0, 0) };
        layout.Controls.Add(_countdown);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 10, 0, 0),
        };
        _reject = new Button
        {
            Text = "Reddet",
            AutoSize = true,
            MinimumSize = new Size(120, 36),
            BackColor = Ui.Danger,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = Ui.Font(10, FontStyle.Bold),
        };
        _accept = new Button
        {
            Text = "Kabul et",
            AutoSize = true,
            MinimumSize = new Size(120, 36),
            Enabled = false, // yanlışlıkla tıklamayı önlemek için kısa gecikme
        };
        var block = new LinkLabel { Text = "Bu cihazı engelle", AutoSize = true, Margin = new Padding(0, 10, 24, 0) };
        _reject.Click += (_, _) => Decide(false, block: false);
        _accept.Click += (_, _) => Decide(true, block: false);
        block.LinkClicked += (_, _) => Decide(false, block: true);
        buttons.Controls.Add(_reject);
        buttons.Controls.Add(_accept);
        buttons.Controls.Add(block);
        layout.Controls.Add(buttons);

        Controls.Add(layout);

        // Enter ve Esc ikisi de REDDET'e gider; kabul yalnızca açık tıklamayla.
        AcceptButton = _reject;
        CancelButton = _reject;
        ActiveControl = _reject;

        _deadline = DateTime.UtcNow.AddSeconds(TimeoutSeconds);
        _acceptEnableAt = DateTime.UtcNow.AddSeconds(1.5);
        _timer = new System.Windows.Forms.Timer { Interval = 250 };
        _timer.Tick += (_, _) => Tick();
        UpdateCountdown();

        ResumeLayout(false);
        PerformLayout();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
        Activate();
        _reject.Focus();
    }

    private void Tick()
    {
        if (!_accept.Enabled && DateTime.UtcNow >= _acceptEnableAt) _accept.Enabled = true;
        UpdateCountdown();
        if (DateTime.UtcNow >= _deadline) Decide(false, block: false);
    }

    private void UpdateCountdown()
    {
        var left = Math.Max(0, (int)Math.Ceiling((_deadline - DateTime.UtcNow).TotalSeconds));
        _countdown.Text = $"Yanıt verilmezse {left} sn sonra otomatik olarak reddedilecek.";
    }

    /// <summary>Karar kullanıcıdan değil dışarıdan (bağlantı koptu, host zaman aşımı) geldiyse true.</summary>
    public bool CancelledExternally { get; private set; }

    /// <summary>Dışarıdan iptal (bağlantı koptu vb.): pencere kapanır. Kullanıcı reddi sayılmaz (3 ret kuralı).</summary>
    public void CancelExternal()
    {
        if (_decided) return;
        CancelledExternally = true;
        Decide(false, block: false);
    }

    private void Decide(bool accepted, bool block, bool close = true)
    {
        if (_decided) return;
        _decided = true;
        _timer.Stop();
        var perms = accepted ? new Permissions(View: true, Control: _control.Checked, Clipboard: _clipboard.Checked, FileTransfer: _files.Checked) : Permissions.None;
        Decided?.Invoke(new ConsentResult(accepted, perms), block);
        if (close) Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_decided) Decide(false, block: false, close: false); // çarpı ile kapatma = ret
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
