using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FoxiDesk.Core.Net;

/// <summary>S5-3: MAC adresi biçimi ("AA-BB-CC-DD-EE-FF"). Yalnızca 6 baytlık, tek yayın (unicast), sıfır olmayan adresler.</summary>
public static class MacAddress
{
    /// <summary>"aa:bb:cc:dd:ee:ff", "AA-BB-…", "aabbccddeeff" kabul edilir; büyük harf tireli biçime çevrilir.</summary>
    public static bool TryNormalize(string? text, out string normalized)
    {
        normalized = "";
        if (!TryParse(text, out var bytes))
            return false;
        normalized = Format(bytes);
        return true;
    }

    public static bool TryParse(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(text))
            return false;
        string hex;
        if (text.Length == 17)
        {
            char sep = text[2];
            if (sep is not ('-' or ':'))
                return false;
            for (int i = 2; i < 17; i += 3)
            {
                if (text[i] != sep)
                    return false;
            }
            hex = text.Replace(sep.ToString(), "", StringComparison.Ordinal);
        }
        else if (text.Length == 12)
        {
            hex = text;
        }
        else
        {
            return false;
        }
        if (hex.Length != 12)
            return false;
        var b = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out b[i]))
                return false;
        }
        if ((b[0] & 1) != 0 || b.All(x => x == 0))
            return false; // çok noktaya yayın/yayın adresi veya boş
        bytes = b;
        return true;
    }

    public static string Format(ReadOnlySpan<byte> b)
    {
        if (b.Length != 6)
            throw new ArgumentException("MAC 6 bayt olmalı.", nameof(b));
        return string.Join('-', Convert.ToHexString(b).Chunk(2).Select(c => new string(c)));
    }
}

/// <summary>
/// S5-3: Wake-on-LAN "sihirli paket" (6×0xFF + 16×MAC = 102 bayt), UDP 9'a yayın. Yalnızca yerel ağda çalışır
/// (yönlendiriciler yayını geçirmez); hedef bilgisayarın BIOS/ağ kartında WoL açık olmalıdır. Kimlik doğrulama yok:
/// paket yalnızca uyandırır, hiçbir erişim vermez.
/// </summary>
public static class WakeOnLan
{
    public const int Port = 9;
    public const int PacketLength = 102;

    public static byte[] BuildPacket(string mac)
    {
        if (!MacAddress.TryParse(mac, out var m))
            throw new ArgumentException("Geçersiz MAC adresi.", nameof(mac));
        var p = new byte[PacketLength];
        p.AsSpan(0, 6).Fill(0xFF);
        for (int i = 0; i < 16; i++)
            m.CopyTo(p, 6 + i * 6);
        return p;
    }

    /// <summary>Gönderilecek yayın adresleri: 255.255.255.255 + her etkin IPv4 arayüzünün yönlendirilmiş yayın adresi.</summary>
    public static IReadOnlyList<IPAddress> BroadcastTargets()
    {
        var list = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null)
                        continue;
                    var a = ua.Address.GetAddressBytes();
                    var m = ua.IPv4Mask.GetAddressBytes();
                    if (m.Length != 4 || m.All(x => x == 0))
                        continue;
                    var b = new byte[4];
                    for (int i = 0; i < 4; i++)
                        b[i] = (byte)(a[i] | ~m[i]);
                    var bc = new IPAddress(b);
                    if (!list.Contains(bc))
                        list.Add(bc);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Arayüzler okunamadı: yalnızca genel yayın.
        }
        return list;
    }

    /// <summary>Sihirli paketi her yayın adresine (UDP 9) üç kez gönderir. Başarıyla gönderilen paket sayısını döner.</summary>
    public static async Task<int> SendAsync(string mac, CancellationToken ct = default)
    {
        byte[] packet = BuildPacket(mac);
        int sent = 0;
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        for (int round = 0; round < 3; round++)
        {
            foreach (var target in BroadcastTargets())
            {
                try
                {
                    await udp.SendAsync(packet, new IPEndPoint(target, Port), ct).ConfigureAwait(false);
                    sent++;
                }
                catch (SocketException)
                {
                    // Bu adrese gönderilemedi (ör. ağ yok); diğerlerini dene.
                }
            }
            if (round < 2)
                await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return sent;
    }
}
