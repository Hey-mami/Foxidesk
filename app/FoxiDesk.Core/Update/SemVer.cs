using System.Diagnostics.CodeAnalysis;

namespace FoxiDesk.Core.Update;

/// <summary>
/// En küçük SemVer 2.0.0 uygulaması: <c>MAJOR.MINOR.PATCH[-prerelease][+build]</c>.
/// Karşılaştırma semver.org §11'e uyar; build meta verisi sıralamada yok sayılır.
/// Ağdan gelir; katı ayrıştırılır (baştaki sıfır, boş tanımlayıcı, 'v' öneki reddedilir).
/// </summary>
public sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    private const int MaxLength = 128;

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    /// <summary>Ön sürüm tanımlayıcıları (ör. "beta", "2"); kararlı sürümde boş.</summary>
    public IReadOnlyList<string> Prerelease { get; }
    public string Build { get; }
    public bool IsPrerelease => Prerelease.Count > 0;

    private SemVer(int major, int minor, int patch, string[] pre, string build)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = pre;
        Build = build;
    }

    public static SemVer Parse(string s) =>
        TryParse(s, out var v) ? v : throw new FormatException("Geçersiz SemVer sürümü.");

    public static bool TryParse([NotNullWhen(true)] string? s, [NotNullWhen(true)] out SemVer? version)
    {
        version = null;
        if (s is null || s.Length == 0 || s.Length > MaxLength) return false;

        var build = "";
        var plus = s.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            build = s[(plus + 1)..];
            if (!ValidIdentifiers(build, numericNoLeadingZero: false)) return false;
            s = s[..plus];
        }
        string[] pre = [];
        var dash = s.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            var p = s[(dash + 1)..];
            if (!ValidIdentifiers(p, numericNoLeadingZero: true)) return false;
            pre = p.Split('.');
            s = s[..dash];
        }
        var core = s.Split('.');
        if (core.Length != 3) return false;
        if (!TryNumber(core[0], out var major) || !TryNumber(core[1], out var minor) || !TryNumber(core[2], out var patch))
            return false;
        version = new SemVer(major, minor, patch, pre, build);
        return true;
    }

    private static bool TryNumber(string s, out int value)
    {
        value = 0;
        if (s.Length == 0 || s.Length > 9 || !s.All(char.IsAsciiDigit)) return false;
        if (s.Length > 1 && s[0] == '0') return false;
        value = int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    private static bool ValidIdentifiers(string s, bool numericNoLeadingZero)
    {
        if (s.Length == 0) return false;
        foreach (var id in s.Split('.'))
        {
            if (id.Length == 0) return false;
            if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
            if (numericNoLeadingZero && id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit)) return false;
        }
        return true;
    }

    public int CompareTo(SemVer? other)
    {
        if (other is null) return 1;
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        // Ön sürümü olan, olmayandan küçüktür (1.0.0-alpha < 1.0.0).
        if (Prerelease.Count == 0) return other.Prerelease.Count == 0 ? 0 : 1;
        if (other.Prerelease.Count == 0) return -1;
        for (var i = 0; i < Math.Min(Prerelease.Count, other.Prerelease.Count); i++)
        {
            c = CompareIdentifier(Prerelease[i], other.Prerelease[i]);
            if (c != 0) return c;
        }
        return Prerelease.Count.CompareTo(other.Prerelease.Count);
    }

    private static int CompareIdentifier(string a, string b)
    {
        var an = a.All(char.IsAsciiDigit);
        var bn = b.All(char.IsAsciiDigit);
        if (an && bn)
        {
            // Sayısal: baştaki sıfır yok, dolayısıyla uzunluk sonra sözlük sırası = sayısal sıra (taşma yok).
            var c = a.Length.CompareTo(b.Length);
            return c != 0 ? c : string.CompareOrdinal(a, b);
        }
        if (an) return -1; // sayısal tanımlayıcı, alfanümerikten küçüktür
        if (bn) return 1;
        return Math.Sign(string.CompareOrdinal(a, b));
    }

    public bool Equals(SemVer? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is SemVer v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join('.', Prerelease));

    public static bool operator ==(SemVer? a, SemVer? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(SemVer? a, SemVer? b) => !(a == b);
    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;
    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
    public static bool operator <=(SemVer a, SemVer b) => a.CompareTo(b) <= 0;
    public static bool operator >=(SemVer a, SemVer b) => a.CompareTo(b) >= 0;

    /// <summary>Build meta verisi olmadan (ör. "0.2.0-beta.1").</summary>
    public override string ToString() =>
        Prerelease.Count == 0 ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{string.Join('.', Prerelease)}";
}
