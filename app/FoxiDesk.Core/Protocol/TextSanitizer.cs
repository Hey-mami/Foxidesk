using System.Globalization;
using System.Text;

namespace FoxiDesk.Core.Protocol;

/// <summary>Karşı taraftan gelen ve arayüzde gösterilecek kısa metinleri temizler.</summary>
internal static class TextSanitizer
{
    /// <summary>En fazla bu kadar ardışık birleşen işaret (aksan) kabul edilir ("Zalgo" metnine karşı).</summary>
    private const int MaxConsecutiveMarks = 2;

    /// <summary>
    /// Görünen ad (onay penceresinde, bantta ve viewer başlığında gösterilir; karşı taraf düşmandır):
    /// kontrol, biçim (ör. U+202E sağdan sola geçersiz kılma, U+200B sıfır genişlikli boşluk), ayırıcı, özel kullanım
    /// ve geçersiz vekil karakterleri atılır; görünmez "dolgu" harfleri (Hangul dolgu, Braille boşluğu) atılır;
    /// tüm boşluk türleri tek bir ASCII boşluğa indirilir (uyarı metnini aşağı itecek dolgu yapılamaz);
    /// bir harfin üstüne en fazla iki aksan yığılabilir; kırpılır ve en fazla <paramref name="maxChars"/> karaktere kısaltılır.
    /// Benzer görünen harfler (ör. Kiril "а") bu katmanda engellenemez: kimlik, güvenlik kodu ve (Faz 6) doğrulanmış firma ile kanıtlanır.
    /// </summary>
    public static string DisplayName(string? s, int maxChars = ProtocolLimits.MaxNameChars)
    {
        if (string.IsNullOrEmpty(s))
            return "?";
        var sb = new StringBuilder(Math.Min(s.Length, maxChars));
        int marks = 0;
        bool lastSpace = true; // baştaki boşlukları at
        foreach (var r in s.EnumerateRunes())
        {
            if (r == Rune.ReplacementChar || IsInvisibleFiller(r))
                continue;
            var cat = Rune.GetUnicodeCategory(r);
            switch (cat)
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.Surrogate:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                case UnicodeCategory.OtherNotAssigned:
                    continue;
                case UnicodeCategory.NonSpacingMark:
                case UnicodeCategory.EnclosingMark:
                case UnicodeCategory.SpacingCombiningMark:
                    if (sb.Length == 0 || lastSpace || ++marks > MaxConsecutiveMarks)
                        continue;
                    break;
                case UnicodeCategory.SpaceSeparator:
                    if (lastSpace)
                        continue;
                    if (sb.Length + 1 > maxChars)
                        goto done;
                    sb.Append(' ');
                    lastSpace = true;
                    marks = 0;
                    continue;
                default:
                    marks = 0;
                    break;
            }
            if (sb.Length + r.Utf16SequenceLength > maxChars)
                break;
            sb.Append(r.ToString());
            lastSpace = false;
        }
    done:
        string result = sb.ToString().Trim();
        return result.Length == 0 ? "?" : result;
    }

    /// <summary>Harf/sembol kategorisinde olup ekranda hiçbir şey çizmeyen karakterler.</summary>
    private static bool IsInvisibleFiller(Rune r) => r.Value is
        0x115F or 0x1160 or 0x3164 or 0xFFA0   // Hangul dolgu
        or 0x2800                               // Braille boş desen
        or 0x034F                               // birleştirme engelleyici (CGJ)
        or 0xFFFC;                              // nesne yer tutucu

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
