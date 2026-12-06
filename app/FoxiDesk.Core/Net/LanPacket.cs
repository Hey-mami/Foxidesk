using System.Globalization;
using System.Text;
using System.Text.Json;
using FoxiDesk.Core.Identity;

namespace FoxiDesk.Core.Net;

/// <summary>Çözümlenmiş keşif paketi: sorgu veya duyuru (ID + TCP portu [+ S6-4: bilgisayar adı]).</summary>
internal readonly record struct LanMessage(bool IsQuery, string? Id, int Port, string? Name = null);

/// <summary>
/// Yerel ağ keşif paketleri (docs/protocol.md §5.3), UDP 45100, UTF-8 JSON, en fazla 512 bayt:
/// <list type="bullet">
/// <item>Duyuru: <c>{"p":"foxidesk-lan","v":1,"id":"482913075","port":45000}</c></item>
/// <item>Sorgu: <c>{"p":"foxidesk-lan","v":1,"q":1}</c></item>
/// </list>
/// Ağdan gelen her paket düşman kabul edilir: tek düzeyli nesne, bilinmeyen/yinelenen alan yok, ID 9 hane,
/// port 1024–65535. Ad veya kullanıcı adı taşınmaz (W-6) — S6-4 istisnası: yalnızca Grup İlkesi
/// <c>LanAnnounceComputerName</c> açıksa isteğe bağlı <c>"name"</c> (bilgisayar adı, <see cref="Protocol.HostNames.IsValidComputerName"/>).
/// Geçersiz ad içeren paket tümden yok sayılır. Ad kimlik kanıtı değildir (doğrulama TLS'te, ID ile).
/// </summary>
internal static class LanPacket
{
    public const int MaxBytes = 512;
    public const string Protocol = "foxidesk-lan";
    public const int Version = 1;
    public const int MinPort = 1024;

    public static byte[] Announce(string id, int port, string? name = null)
    {
        if (!LanId.IsValid(id))
            throw new ArgumentException("Geçersiz ID.", nameof(id));
        if (port is < MinPort or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        if (name is not null && !Core.Protocol.HostNames.IsValidComputerName(name))
            throw new ArgumentException("Geçersiz bilgisayar adı.", nameof(name));
        string extra = name is null ? "" : $",\"name\":\"{name}\"";
        return Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"{{\"p\":\"{Protocol}\",\"v\":{Version},\"id\":\"{id}\",\"port\":{port}{extra}}}"));
    }

    public static byte[] Query() =>
        Encoding.UTF8.GetBytes($"{{\"p\":\"{Protocol}\",\"v\":{Version},\"q\":1}}");

    public static bool TryParse(ReadOnlySpan<byte> data, out LanMessage message)
    {
        message = default;
        if (data.Length is 0 or > MaxBytes)
            return false;
        try
        {
            var reader = new Utf8JsonReader(data, new JsonReaderOptions
            {
                MaxDepth = 1,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return false;
            string? p = null, id = null, hostName = null;
            int? v = null, port = null, q = null;
            while (true)
            {
                if (!reader.Read())
                    return false;
                if (reader.TokenType == JsonTokenType.EndObject)
                    break;
                if (reader.TokenType != JsonTokenType.PropertyName)
                    return false;
                string name = reader.GetString()!;
                if (!reader.Read())
                    return false;
                switch (name)
                {
                    case "p" when p is null && reader.TokenType == JsonTokenType.String:
                        p = reader.GetString();
                        break;
                    case "id" when id is null && reader.TokenType == JsonTokenType.String:
                        id = reader.GetString();
                        break;
                    case "name" when hostName is null && reader.TokenType == JsonTokenType.String:
                        hostName = reader.GetString();
                        if (hostName is null || !Core.Protocol.HostNames.IsValidComputerName(hostName))
                            return false; // düşman ad (boşluk, denetim karakteri, Unicode, IP/ID gibi): paket yok
                        break;
                    case "v" when v is null && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int vv):
                        v = vv;
                        break;
                    case "port" when port is null && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int pp):
                        port = pp;
                        break;
                    case "q" when q is null && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int qq):
                        q = qq;
                        break;
                    default:
                        return false; // bilinmeyen, yinelenen veya yanlış türde alan
                }
            }
            if (reader.Read())
                return false; // nesneden sonra fazladan veri
            if (p != Protocol || v != Version)
                return false;
            if (q is not null)
            {
                if (q != 1 || id is not null || port is not null || hostName is not null)
                    return false;
                message = new LanMessage(true, null, 0);
                return true;
            }
            if (!LanId.IsValid(id) || port is not { } pt || pt is < MinPort or > 65535)
                return false;
            message = new LanMessage(false, id, pt, hostName);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
