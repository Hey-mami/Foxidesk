using System.Globalization;
using System.Text;

namespace FoxiDesk.Core.Protocol;

/// <summary>Karşı taraftan gelen ve arayüzde gösterilecek kısa metinleri temizler.</summary>
internal static class TextSanitizer
{
    /// <summary>
    /// Görünen ad: kontrol, biçim (ör. U+202E sağdan sola geçersiz kılma), ayırıcı ve geçersiz
    /// vekil karakterleri atılır, kırpılır, en fazla <paramref name="maxChars"/> karaktere kısaltılır.
    /// </summary>
    public static string DisplayName(string? s, int maxChars = ProtocolLimits.MaxNameChars)
    {
        if (string.IsNullOrEmpty(s))
            return "?";
        var sb = new StringBuilder(Math.Min(s.Length, maxChars));
        foreach (var r in s.EnumerateRunes())
        {
            if (r == Rune.ReplacementChar)
                continue;
            switch (Rune.GetUnicodeCategory(r))
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.Surrogate:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                case UnicodeCategory.OtherNotAssigned:
                    continue;
            }
            if (sb.Length + r.Utf16SequenceLength > maxChars)
                break;
            sb.Append(r.ToString());
        }
        string result = sb.ToString().Trim();
        return result.Length == 0 ? "?" : result;
    }

    /// <summary>Makine okunur neden kodu: yalnızca [a-z0-9_], en fazla 32 karakter; değilse "unknown".</summary>
    public static string ReasonCode(string? s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 32)
            return "unknown";
        foreach (char c in s)
        {
            if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c == '_'))
                return "unknown";
        }
        return s;
    }
}
