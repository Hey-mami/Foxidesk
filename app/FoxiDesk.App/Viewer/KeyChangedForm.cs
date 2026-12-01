using FoxiDesk.Core.Net;

namespace FoxiDesk.App.Viewer;

/// <summary>
/// TOFU uyarısı: hedef cihazın kimlik anahtarı daha önce kaydedilenden farklı.
/// Varsayılan (Enter/Esc) = İptal. Yeni anahtara güvenmek için "riski anlıyorum" kutusu işaretlenmelidir.
/// </summary>
internal sealed class KeyChangedForm : Form
{
    public KeyChangedForm(HostKeyChangedException ex)
    {
        Text = $"{Ui.Product} – GÜVENLİK UYARISI";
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
        Font = Ui.Font(10);
        BackColor = Ui.Light;
        Padding = new Padding(0, 0, 0, 12);

        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            Text = "⚠  CİHAZ KİMLİĞİ DEĞİŞTİ",
            BackColor = Ui.Danger,
            ForeColor = Color.White,
            Font = Ui.Font(18, FontStyle.Bold),
            AutoSize = false,
            Size = new Size(560, 56),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = Padding.Empty,
        });
        layout.Controls.Add(new Label
        {
            Text = $"{Ui.FormatId(ex.TargetId)} ID'li cihazın kimlik anahtarı, daha önce bağlandığınız zamankinden FARKLI.\r\n\r\n" +
                   "Bu durum cihaz yeniden kurulduysa normal olabilir. Ancak biri araya girmeye (taklit) çalışıyor da olabilir.\r\n\r\n" +
                   "Karşı tarafa telefonla veya yüz yüze ulaşıp cihazını yeniden kurup kurmadığını sorun. Emin değilseniz İPTAL edin.",
            AutoSize = true,
            MaximumSize = new Size(540, 0),
            Margin = new Padding(12, 12, 12, 6),
        });
        layout.Controls.Add(new Label
        {
            Text = $"Kayıtlı parmak izi:\r\n{Ui.GroupedFingerprint(ex.ExpectedHex)}\r\n\r\nŞimdiki parmak izi:\r\n{Ui.GroupedFingerprint(ex.ActualHex)}",
            Font = Ui.MonoFont(9),
            AutoSize = true,
            Margin = new Padding(12, 6, 12, 6),
        });

        var understand = new CheckBox { Text = "Riski anlıyorum, karşı tarafla teyit ettim", AutoSize = true, Margin = new Padding(12, 6, 12, 6) };
        layout.Controls.Add(understand);

        var cancel = new Button
        {
            Text = "İptal (önerilen)",
            AutoSize = true,
            MinimumSize = new Size(150, 34),
            DialogResult = DialogResult.Cancel,
            Font = Ui.Font(10, FontStyle.Bold),
        };
        var trust = new Button
        {
            Text = "Yeni anahtara güven ve bağlan",
            AutoSize = true,
            MinimumSize = new Size(150, 34),
            Enabled = false,
            DialogResult = DialogResult.Yes,
        };
        understand.CheckedChanged += (_, _) => trust.Enabled = understand.Checked;
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(12, 6, 12, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(trust);
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        AcceptButton = cancel;
        CancelButton = cancel;
        ActiveControl = cancel;

        ResumeLayout(false);
        PerformLayout();
    }
}
