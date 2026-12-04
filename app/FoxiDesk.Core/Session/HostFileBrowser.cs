using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Protocol;

namespace FoxiDesk.Core.Session;

/// <summary>Çözülmüş uzak yol: yerel tam yol ve tür.</summary>
internal sealed record ResolvedPath(string FullPath, bool IsDirectory, bool IsRoot);

/// <summary>
/// S5-2: uzak yolu (kök kimliği + güvenli parçalar) host'ta yerel bir yola güvenle çevirir ve klasörleri listeler.
/// Kurallar (docs/threat-model.md "Dosya indirme"):
/// - Her parça <see cref="FileNameRules.IsSafe"/>: "..", ":" (ADS/sürücü), "\", ayrılmış ad (CON, NUL…), denetim/bidi yok.
/// - Parçalar tek tek yürünür; bir parça bağlantıysa (symlink/junction: <see cref="FileSystemInfo.LinkTarget"/>) durulur
///   ("link"): kök dışına bağlantıyla çıkılamaz. Gizli/sistem öğeler ve hariç tutulan yollar "not_found".
/// - Son tam yol kökün altında olmalı (sözcüksel denetim; derinlemesine savunma).
/// Dosya sistemi hataları <see cref="IOException"/>/<see cref="UnauthorizedAccessException"/> olarak dışarı çıkmaz: neden kodu döner.
/// </summary>
internal static class HostFileBrowser
{
    private const FileAttributes Skip = FileAttributes.Hidden | FileAttributes.System;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Yolu çözer; başarısızsa <paramref name="reason"/> dolu ve dönüş null.</summary>
    public static ResolvedPath? Resolve(IFileRoots roots, string path, out string? reason)
    {
        reason = null;
        if (!RemotePathRules.TrySplit(path, out var segs) || segs.Length == 0)
        {
            reason = RemoteFileReasons.BadPath;
            return null;
        }
        FileRoot? root;
        try
        {
            root = roots.GetRoots().FirstOrDefault(r => string.Equals(r.Id, segs[0], StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = RemoteFileReasons.Io;
            return null;
        }
        if (root is null)
        {
            reason = RemoteFileReasons.NotFound;
            return null;
        }

        try
        {
            string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.FullPath));
            if (!Directory.Exists(rootFull) || IsExcluded(roots, rootFull))
            {
                reason = RemoteFileReasons.NotFound;
                return null;
            }
            string cur = rootFull;
            bool isDir = true;
            for (int i = 1; i < segs.Length; i++)
            {
                if (!isDir)
                {
                    reason = RemoteFileReasons.NotFound; // dosyanın "altı" yok
                    return null;
                }
                cur = Path.Join(cur, segs[i]);
                FileSystemInfo info = new FileInfo(cur);
                if (!info.Exists)
                {
                    info = new DirectoryInfo(cur);
                    if (!info.Exists)
                    {
                        reason = RemoteFileReasons.NotFound;
                        return null;
                    }
                }
                if (info.LinkTarget is not null)
                {
                    reason = RemoteFileReasons.Link;
                    return null;
                }
                if ((info.Attributes & Skip) != 0 || IsExcluded(roots, info.FullName))
                {
                    reason = RemoteFileReasons.NotFound;
                    return null;
                }
                isDir = info is DirectoryInfo;
            }
            string full = Path.GetFullPath(cur);
            if (segs.Length > 1 && !IsUnder(full, rootFull))
            {
                reason = RemoteFileReasons.BadPath;
                return null;
            }
            return new ResolvedPath(full, isDir, segs.Length == 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                       or System.Security.SecurityException)
        {
            reason = RemoteFileReasons.Io;
            return null;
        }
    }

    /// <summary>Kök listesi (FS_LIST path=""): güvenli kimlikler, var olan klasörler.</summary>
    public static List<FsEntry> ListRoots(IFileRoots roots)
    {
        var list = new List<FsEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in roots.GetRoots())
        {
            if (!FileNameRules.IsSafe(r.Id) || !seen.Add(r.Id))
                continue;
            try
            {
                if (!Directory.Exists(r.FullPath))
                    continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }
            string label = TextSanitizer.DisplayName(r.Label, ProtocolLimits.MaxRootLabelChars);
            list.Add(new FsEntry(r.Id, true, 0, null, false, label.Length == 0 ? r.Id : label));
            if (list.Count >= ProtocolLimits.MaxFsListEntries)
                break;
        }
        return list;
    }

    /// <summary>
    /// Klasörü listeler: yalnızca güvenli adlar (diğerleri hiç adreslenemeyeceği için atlanır), gizli/sistem ve hariç
    /// tutulanlar yok, bağlantılar <c>link=true</c> ile (açılamaz). En fazla <see cref="ProtocolLimits.MaxFsListEntries"/>.
    /// </summary>
    public static List<FsEntry> ListDirectory(IFileRoots roots, string fullPath, out bool more)
    {
        more = false;
        var list = new List<FsEntry>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false,
            AttributesToSkip = Skip,
        };
        foreach (var info in new DirectoryInfo(fullPath).EnumerateFileSystemInfos("*", options))
        {
            if (!FileNameRules.IsSafe(info.Name))
                continue;
            bool link;
            FileAttributes attrs;
            try
            {
                attrs = info.Attributes;
                link = info.LinkTarget is not null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if ((attrs & Skip) != 0 || IsExcluded(roots, info.FullName))
                continue;
            if (list.Count >= ProtocolLimits.MaxFsListEntries)
            {
                more = true;
                break;
            }
            bool dir = info is DirectoryInfo;
            ulong size = 0;
            long? mtime = null;
            try
            {
                if (!dir && !link)
                    size = (ulong)Math.Max(0, ((FileInfo)info).Length);
                mtime = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
            {
            }
            list.Add(new FsEntry(info.Name, dir, size, mtime, link, null));
        }
        return list;
    }

    private static bool IsExcluded(IFileRoots roots, string fullPath)
    {
        foreach (var ex in roots.ExcludedPaths)
        {
            if (string.IsNullOrEmpty(ex))
                continue;
            string e;
            try { e = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ex)); }
            catch (Exception x) when (x is ArgumentException or NotSupportedException or IOException) { continue; }
            if (string.Equals(Path.TrimEndingDirectorySeparator(fullPath), e, PathComparison) || IsUnder(fullPath, e))
                return true;
        }
        return false;
    }

    private static bool IsUnder(string full, string root)
    {
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, PathComparison) && full.Length > prefix.Length;
    }
}
