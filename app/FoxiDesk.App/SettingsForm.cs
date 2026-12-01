using FoxiDesk.Core.Update;

namespace FoxiDesk.App;

/// <summary>Ayarlar penceresi: bağlantı modu (yerel ağ / relay), relay sunucusu, pin, görünen ad, klavye modu, engellenen cihazlar, güncelleme denetimi.</summary>
internal sealed class SettingsForm : Form
{
    private readonly AppSettings _settings;
    private readonly RadioButton _modeLan = new() { Text = "Yerel ağ (sunucusuz)", AutoSize = true };
    private readonly RadioButton _modeRelay = new() { Text = "Relay sunucusu", AutoSize = true };
    private readonly TextBox _host = new() { Width = 260 };
    private readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535, Width = 90 };
    private readonly TextBox _pin = new() { Width = 420, Font = Ui.MonoFont(9) };
    private readonly TextBox _name = new() { Width = 260, MaxLength = 64 };
    private readonly ComboBox _keyboard = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ListBox _blocked = new() { Width = 420, Height = 80, Font = Ui.MonoFont(8) };
    private readonly TextBox _updateUrl = new() { Width = 420, MaxLength = 512 };
    private readonly ComboBox _updateChannel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ErrorProvider _errors = new();

    public SettingsForm(AppSettings settings)
    {
        _settings = settings;
        Text = $"{Ui.Product} – Ayarlar";
        Icon = Ui.AppIcon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        // Tasarım birimi 96 DPI piksel: ResumeLayout sırasında piksel boyutları (MaximumSize, MinimumSize, Padding…)
        // ekran DPI'sına ölçeklenir. AutoScaleDimensions olmadan 150–200% ölçekte metin sıkışıyordu.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = Ui.Font(9.5f);
        Padding = new Padding(12);

        _modeLan.Checked = settings.IsLanMode;
        _modeRelay.Checked = !settings.IsLanMode;
        _host.Text = settings.RelayHost;
        _port.Value = Math.Clamp(settings.RelayPort, 1, 65535);
        _pin.Text = settings.RelayPin;
        _name.Text = settings.DisplayName;
        _keyboard.Items.AddRange(["Fiziksel (tuş konumu, varsayılan)", "Metin (karakter, farklı klavye düzenleri için)"]);
        _keyboard.SelectedIndex = settings.KeyboardMode == KeyboardMode.Text ? 1 : 0;
        foreach (var f in settings.BlockedFingerprints) _blocked.Items.Add(f);
        _updateUrl.Text = settings.UpdateBaseUrl;
        _updateChannel.Items.AddRange(["Kararlı (stable)", "Beta"]);
        _updateChannel.SelectedIndex = settings.UpdateChannel == UpdateChannels.Beta ? 1 : 0;

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        void Row(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 0) });
            grid.Controls.Add(c);
        }
        var modePanel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        modePanel.Controls.Add(_modeLan);
        modePanel.Controls.Add(_modeRelay);
        Row("Bağlantı modu:", modePanel);
        grid.Controls.Add(new Label());
        grid.Controls.Add(new Label
        {
            Text = "Yerel ağ: aynı Wi-Fi/ağdaki bilgisayarlar sunucu olmadan birbirini bulur. Relay: internet üzerinden, kendi relay sunucunuzla.",
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            ForeColor = Color.DimGray,
        });
        _modeRelay.CheckedChanged += (_, _) => UpdateRelayEnabled();
        UpdateRelayEnabled();
        Row("Relay sunucusu:", _host);
        Row("Port:", _port);
        Row("Relay pini:", _pin);
        grid.Controls.Add(new Label());
        grid.Controls.Add(new Label
        {
            Text = "Relay sunucusu açılırken ekrana yazdığı 64 karakterlik değer (\"Relay SPKI SHA-256 pin: …\" satırı).",
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            ForeColor = Color.DimGray,
        });
        Row("Görünen ad (karşı tarafa gösterilir):", _name);
        grid.Controls.Add(new Label());
        grid.Controls.Add(new Label
        {
            Text = "Boş bırakılabilir. Bu bilgisayara bağlanan kişi adı onaydan önce görür; boşsa yalnızca ID görünür.",
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            ForeColor = Color.DimGray,
        });
        Row("Klavye modu:", _keyboard);

        var removeBlocked = new Button { Text = "Seçili engeli kaldır", AutoSize = true };
        removeBlocked.Click += (_, _) =>
        {
            if (_blocked.SelectedIndex >= 0) _blocked.Items.RemoveAt(_blocked.SelectedIndex);
        };
        var blockedPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        blockedPanel.Controls.Add(_blocked);
        blockedPanel.Controls.Add(removeBlocked);
        Row("Engellenen cihazlar:", blockedPanel);

        Row("Güncelleme sunucusu:", _updateUrl);
        grid.Controls.Add(new Label());
        grid.Controls.Add(new Label
        {
            Text = "Boş bırakılırsa güncelleme denetlenmez. https adresi olmalı. Yalnızca yeni sürüm bildirilir; otomatik kurulum yapılmaz.",
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            ForeColor = Color.DimGray,
        });
        Row("Güncelleme kanalı:", _updateChannel);

        var ok = new Button { Text = "Kaydet", AutoSize = true, MinimumSize = new Size(90, 30) };
        var cancel = new Button { Text = "Vazgeç", AutoSize = true, MinimumSize = new Size(90, 30), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => Save();
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        grid.Controls.Add(new Label());
        grid.Controls.Add(buttons);

        Controls.Add(grid);
        AcceptButton = ok;
        CancelButton = cancel;

        ResumeLayout(false);
        PerformLayout();
    }

    private void UpdateRelayEnabled()
    {
        _host.Enabled = _port.Enabled = _pin.Enabled = _modeRelay.Checked;
    }

    private void Save()
    {
        _errors.Clear();
        var valid = true;
        var relayMode = _modeRelay.Checked;
        var host = _host.Text.Trim();
        if (relayMode && host.Length == 0 || host.Contains(' ', StringComparison.Ordinal) || Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            _errors.SetError(_host, "Geçerli bir relay sunucusu adı veya IP adresi girin.");
            valid = false;
        }
        var pin = _pin.Text.Trim().Replace(" ", "", StringComparison.Ordinal).Replace(":", "", StringComparison.Ordinal);
        if (relayMode && !AppSettings.IsValidPin(pin))
        {
            _errors.SetError(_pin, "Pin tam olarak 64 onaltılık karakter (0-9, a-f) olmalı.");
            valid = false;
        }
        var name = _name.Text.Trim(); // boş olabilir (W-6)
        var updateUrl = _updateUrl.Text.Trim();
        if (updateUrl.Length > 0 && !AppSettings.IsValidUpdateUrl(updateUrl))
        {
            _errors.SetError(_updateUrl, "Güncelleme adresi https:// ile başlayan tam bir adres olmalı (veya boş).");
            valid = false;
        }
        if (!valid) return;

        _settings.ConnectionMode = relayMode ? ConnectionMode.Relay : ConnectionMode.Lan;
        if (relayMode)
        {
            _settings.RelayHost = host;
            _settings.RelayPort = (int)_port.Value;
            _settings.RelayPin = pin.ToLowerInvariant();
        }
        _settings.DisplayName = name;
        _settings.KeyboardMode = _keyboard.SelectedIndex == 1 ? KeyboardMode.Text : KeyboardMode.Physical;
        _settings.BlockedFingerprints = _blocked.Items.Cast<string>().ToList();
        _settings.UpdateBaseUrl = updateUrl;
        _settings.UpdateChannel = _updateChannel.SelectedIndex == 1 ? UpdateChannels.Beta : UpdateChannels.Stable;
        _settings.Save();
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _errors.Dispose();
        base.Dispose(disposing);
    }
}
