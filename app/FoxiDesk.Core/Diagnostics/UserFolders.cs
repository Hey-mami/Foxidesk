namespace FoxiDesk.Core.Diagnostics;

/// <summary>
/// Kullanıcı veri klasörleri (%AppData%, %LocalAppData%). Windows API'si (bilinen klasörler) boş dönerse — ör. hiç
/// etkileşimli oturum açmamış, profili yarım kurulmuş bir hesapta — ortam değişkenine (APPDATA / LOCALAPPDATA) düşer.
/// İkisi de mutlak bir yol vermezse istisna: göreli yol (çalışma klasörüne yazma) asla kullanılmaz.
/// </summary>
public static class UserFolders
{
    public static string Get(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.Create);
        if (Path.IsPathFullyQualified(path))
            return path;
        string? env = folder switch
        {
            Environment.SpecialFolder.ApplicationData => Environment.GetEnvironmentVariable("APPDATA"),
            Environment.SpecialFolder.LocalApplicationData => Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            _ => null,
        };
        if (env is not null && Path.IsPathFullyQualified(env))
            return env;
        throw new InvalidOperationException($"Kullanıcı klasörü bulunamadı ({folder}).");
    }
}
