using System.Globalization;
using System.Text;

namespace FoxiDesk.Core.Protocol;

/// <summary>
/// Ağdan gelen dosya adının güvenli olup olmadığına karar verir (PLAN §5 Kural 9, YOL-HARITASI §5.4).
/// Ad değiştirilmez, yalnızca kabul/ret: kötü ad sessizce "düzeltilmez" (kullanıcı ne geldiğini bilmeli).
/// Reddedilenler: boş, "." / "..", yol ayırıcı (<c>/ \</c>), <c>:</c> (NTFS alternatif veri akışı / sürücü),
/// Windows'ta geçersiz <c>&lt; &gt; " | ? *</c>, denetim / biçim (bidi: U+202E vb.) / satır-paragraf ayırıcı /
/// eşi olmayan vekil karakterler, sonda nokta veya boşluk, Windows ayrılmış adları (uzantılı da: <c>CON.txt</c>)
/// ve <see cref="ProtocolLimits.MaxFileNameChars"/> karakterden uzun adlar.
/// </summary>
internal static class FileNameRules
{
    private static readonly HashSet<string> Reserved = BuildReserved();

    private static HashSet<string> BuildReserved()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };
        // COM0-9, LPT0-9 ve üst simge rakamlar (Windows bunları da ayrılmış sayar).
        foreach (var d in "0123456789¹²³")
        {
            set.Add("COM" + d);
            set.Add("LPT" + d);
        }
        return set;
    }

    /// <summary>Ad güvenliyse true.</summary>
    public static bool IsSafe(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > ProtocolLimits.MaxFileNameChars)
            return false;
        if (name is "." or "..")
            return false;
        char last = name[^1];
        if (last is '.' or ' ')
            return false;

        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*')
                return false;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= name.Length || !char.IsLowSurrogate(name[i + 1]))
                    return false;
                i++;
                continue;
            }
            if (char.IsLowSurrogate(c))
                return false;
            switch (CharUnicodeInfo.GetUnicodeCategory(c))
            {
                case UnicodeCategory.Control:      // C0/C1, DEL
                case UnicodeCategory.Format:       // bidi (U+202A-E, U+2066-9, U+200E/F), sıfır genişlik, BOM
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                    return false;
            }
        }
        // Tüm boşluk türleri (ör. U+3000) sonda da sorun: Windows yalnızca ASCII boşluğu kırpar ama adı yanıltıcı yapar.
        if (char.IsWhiteSpace(last))
            return false;

        // Ayrılmış ad: ilk noktadan önceki kısım (sondaki boşluklar kırpılarak), uzantı fark etmez: "CON.txt", "nul .tar.gz".
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        if (Reserved.Contains(stem))
            return false;

        // Geçerli UTF-16 olduğu yukarıda denetlendi; yine de katı UTF-8'e çevrilebilmeli (JSON/dosya sistemi).
        try { _ = StrictUtf8.GetByteCount(name); }
        catch (EncoderFallbackException) { return false; }
        return true;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
}
