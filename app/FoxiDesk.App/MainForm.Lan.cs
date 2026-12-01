using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using FoxiDesk.App.Viewer;
using FoxiDesk.Core.Net;

namespace FoxiDesk.App;

/// <summary>Ana pencerenin yerel ağ modu (sunucusuz) parçası: cihaz listesi, IP ile bağlanma, durum metinleri.</summary>
internal sealed partial class MainForm
{
    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}(:\d{1,5})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4WithPortRegex();

    private Panel BuildFirewallHint()
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            BackColor = Color.FromArgb(0xFF, 0xF4, 0xD6),
            Padding = new Padding(6),
            Margin = new Padding(3, 0, 3, 12),
            MaximumSize = new Size(440, 0),
            Visible = false,
        };
        panel.Controls.Add(new Label
        {
            Text = "Windows Güvenlik Duvarı sorarsa 'Özel ağlar' için İzin ver'e tıklayın.",
            AutoSize = true,
            MaximumSize = new Size(420, 0),
        });
        var dismiss = new LinkLabel { Text = "Anladım", AutoSize = true };
        dismiss.LinkClicked += (_, _) =>
        {
            _settings.LanFirewallHintDismissed = true;
            _settings.Save();
            panel.Visible = false;
        };
        panel.Controls.Add(dismiss);
        return panel;
    }

    /// <summary>Moda göre görünür denetimler ve metinler.</summary>
    private void ApplyModeUi()
    {
        var lan = _settings.IsLanMode;
        _lanBadge.Visible = lan;
        _firewallHint.Visible = lan && !_settings.LanFirewallHintDismissed;
        _devicesHeader.Visible = lan;
        _devices.Visible = lan;
        _devicesNote.Visible = lan;
        _target.PlaceholderText = lan ? "ID veya IP adresi" : "123 456 789";
        _tips.SetToolTip(_target, lan
            ? "Ağdaki cihazın 9 haneli ID'si veya IP adresi (ör. 192.168.1.20)"
            : "Karşı cihazın 9 haneli ID'si");
        // Gizli satır yer kaplamasın: cihaz listesinin satırı yalnızca LAN modunda pay alır.
        var row = _body.GetPositionFromControl(_devices).Row;
        if (row >= 0 && row < _body.RowStyles.Count)
            _body.RowStyles[row] = lan ? new RowStyle(SizeType.Percent, 60) : new RowStyle(SizeType.Absolute, 0);
        if (lan) _lanTimer.Start(); else _lanTimer.Stop();
        RefreshDevices();
    }

    private sealed record DeviceTag(LanDevice Device);

    /// <summary>Listeyi keşif nesnesinden yeniden kurar (seçim korunur); "x sn önce" metinleri için saniyede bir çağrılır.</summary>
    private void RefreshDevices()
    {
        var discovery = _host?.Discovery;
        var list = discovery?.Devices ?? [];
        var selected = (_devices.SelectedItems.Count > 0 ? _devices.SelectedItems[0].Tag as DeviceTag : null)?.Device.Id;
        var now = DateTimeOffset.UtcNow;
        _devices.BeginUpdate();
        _devices.Items.Clear();
        foreach (var d in list)
        {
            var secs = Math.Max(0, (int)(now - d.LastSeen).TotalSeconds);
            var item = new ListViewItem([Ui.FormatId(d.Id), d.Endpoint.ToString(), secs < 3 ? "şimdi" : $"{secs} sn önce"])
            {
                Tag = new DeviceTag(d),
            };
            _devices.Items.Add(item);
            if (d.Id == selected) item.Selected = true;
        }
        _devices.EndUpdate();

        string note;
        if (!_settings.IsLanMode) note = "";
        else if (_discoveryError != null) note = Ui.LanMessage(_discoveryError);
        else if (discovery == null) note = "Yerel ağ başlatılmadı.";
        else if (list.Count == 0) note = $"Aranıyor… Diğer bilgisayarda da {Ui.Product} açık olmalı. Görünmüyorsa IP adresini yazarak bağlanın.";
        else note = "Bağlanmak için çift tıklayın.";
        _devicesNote.Text = note;
        _devicesNote.ForeColor = _discoveryError != null ? Color.DarkGoldenrod : Color.DimGray;
    }

    private void ConnectSelectedDevice()
    {
        if (_devices.SelectedItems.Count == 0 || _devices.SelectedItems[0].Tag is not DeviceTag t)
        {
            MessageBox.Show(this, "Önce listeden bir cihaz seçin.", Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        StartLanViewer(t.Device.Endpoint, t.Device.Id, null);
    }

    /// <summary>Yerel ağ: girdi 9 haneli ID (listeden adres bulunur) veya IPv4 adresi[:port] olabilir.</summary>
    private void ConnectLan(string input)
    {
        var text = input.Trim();
        var devices = _host?.Discovery?.Devices ?? [];
        var id = Ui.ParseId(text);
        if (id != null)
        {
            if (id == _myId)
            {
                MessageBox.Show(this, "Kendi cihazınıza bağlanamazsınız.", Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var dev = devices.FirstOrDefault(d => d.Id == id);
            if (dev == null)
            {
                MessageBox.Show(this,
                    $"Bu ID ağda bulunamadı.\n\nDiğer bilgisayarda {Ui.Product}'in açık olduğundan emin olun. Liste boş kalıyorsa karşı bilgisayarın IP adresini yazın (ör. 192.168.1.20).",
                    Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            StartLanViewer(dev.Endpoint, id, null);
            return;
        }
        if (!TryParseLanEndpoint(text, out var ep, out var portGiven))
        {
            MessageBox.Show(this, "Lütfen 9 haneli bir ID (ör. 482 913 075) veya IP adresi (ör. 192.168.1.20) girin.",
                Ui.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // Duyurudan bilinen ID varsa onu da doğrula; yoksa koruma güvenlik kodu + TOFU (türetilen ID bağlanınca gösterilir).
        var known = devices.FirstOrDefault(d => d.Endpoint.Address.Equals(ep.Address) && (!portGiven || d.Endpoint.Port == ep.Port));
        if (known != null && !portGiven) ep = known.Endpoint;
        StartLanViewer(ep, known?.Id, ep.ToString());
    }

    private void StartLanViewer(IPEndPoint endpoint, string? expectedId, string? label)
    {
        var known = OpenKnownHosts();
        if (known == null) return;
        var identity = _identity;
        var name = _settings.DisplayName;
        var viewer = new ViewerForm(_settings, identity, known, expectedId ?? "", label)
        {
            Connector = ct => ViewerConnector.ConnectLanAsync(endpoint, expectedId, identity, name, known, ct),
            TargetLabel = label,
        };
        ShowViewer(viewer);
    }

    internal static bool TryParseLanEndpoint(string text, out IPEndPoint endpoint, out bool portGiven)
    {
        endpoint = null!;
        portGiven = false;
        if (!Ipv4WithPortRegex().IsMatch(text)) return false;
        var parts = text.Split(':');
        if (!IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast)) return false;
        var port = LanHostOptions.DefaultPort;
        if (parts.Length == 2)
        {
            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535) return false;
            portGiven = true;
        }
        endpoint = new IPEndPoint(ip, port);
        return true;
    }

    private void SetLanStatus(HostAgent agent, HostAgentStatus s)
    {
        if (s is HostAgentStatus.Connecting or HostAgentStatus.Reconnecting && agent.LastError is { } error)
        {
            _status.Text = Ui.LanMessage(error.Code) + Environment.NewLine + "Arka planda yeniden deneniyor…";
            _status.ForeColor = Ui.Danger;
            _host?.Discovery?.SetAnnounce(null);
            return;
        }
        var port = agent.LanPort;
        _host?.Discovery?.SetAnnounce(s is HostAgentStatus.Online or HostAgentStatus.InSession ? port : null);
        var text = s switch
        {
            HostAgentStatus.Connecting => "Yerel ağda bağlantı kabul etme başlatılıyor…",
            HostAgentStatus.Online => $"● Hazır — bu ağdaki cihazlar bağlanabilir (port {port})",
            HostAgentStatus.Reconnecting => "Yerel ağ dinleyicisi yeniden başlatılıyor…",
            HostAgentStatus.InSession => "● Oturumda — bu bilgisayar şu anda uzaktan görüntüleniyor",
            HostAgentStatus.Stopped => "Durduruldu",
            _ => s.ToString(),
        };
        _status.Text = text;
        _status.ForeColor = s switch
        {
            HostAgentStatus.Online => Color.SeaGreen,
            HostAgentStatus.InSession => Ui.Danger,
            HostAgentStatus.Reconnecting or HostAgentStatus.Stopped => Color.DarkGoldenrod,
            _ => Color.DimGray,
        };
    }
}
