namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>
/// "Kullanıcı adı / şifre yaz": uzak oturum açma ekranına (etki alanı dahil) yazılacak tuş dizisi. Metin INPUT_TEXT ile
/// (iç TLS içinde) gider; host'ta Tab/Enter gerçek tuş olarak basılır. Hiçbir yere kaydedilmez veya loglanmaz.
/// </summary>
public static class CredentialText
{
    /// <summary>Kullanıcı adı + şifre için üst sınır (INPUT_TEXT 4 KiB; oturum açma alanları için fazlasıyla yeter).</summary>
    public const int MaxChars = 512;

    /// <summary>
    /// Yazılacak metni üretir: [kullanıcı adı, Tab] + şifre + [Enter]. Satır sonu/denetim karakterleri alanların içinden
    /// atılır (bir alan yanlışlıkla Enter'a basmasın). Şifre boşsa ve kullanıcı adı da boşsa null.
    /// </summary>
    public static string? Compose(string? userName, string? password, bool pressEnter)
    {
        var user = Clean(userName);
        var pass = Clean(password);
        if (user.Length == 0 && pass.Length == 0) return null;
        var text = (user.Length > 0 ? user + "\t" : "") + pass + (pressEnter ? "\n" : "");
        return text.Length > MaxChars + 2 ? null : text;
    }

    /// <summary>Etki alanı kullanıcı adının biçimi uygun mu (boş, "ad", "ETKİALANI\ad" veya "ad@etkialani").</summary>
    public static bool LooksValidUser(string? userName)
    {
        var u = Clean(userName);
        if (u.Length == 0) return true;
        if (u.Contains(' ') && !u.Contains('\\') && !u.Contains('@')) return true; // yerel hesap adı boşluk içerebilir
        return u.Count(c => c == '\\') <= 1 && !u.StartsWith('\\') && !u.EndsWith('\\') && !u.StartsWith('@') && !u.EndsWith('@');
    }

    private static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var chars = s.Where(c => !char.IsControl(c)).ToArray();
        return new string(chars);
    }
}
