namespace FoxiDesk.Core.Service;

/// <summary>
/// S4-2: <see cref="ServiceConfig"/> dosyası. Süreçler arası tutarlılık: her okuma-değiştirme-yazma, yanındaki
/// <c>.lock</c> dosyası <see cref="FileShare.None"/> ile açıkken yapılır (servis kilitleme sayacını güncellerken
/// yönetici ayar penceresi aynı anda yazamaz). Yazma atomiktir: geçici dosya → flush → yerine taşı.
/// Dizin ACL'i (yalnızca SYSTEM + Administrators) çağıranın işidir (Windows: <c>SecureDirectory</c>).
/// </summary>
public sealed class ServiceConfigStore
{
    private readonly string _path;
    private readonly Lock _lock = new();

    public ServiceConfigStore(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = Path.GetFullPath(path);
    }

    public string FilePath => _path;

    /// <summary>Kilit beklerken en fazla bu kadar denenir.</summary>
    internal TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Dosya yoksa varsayılanlar (katılımsız erişim kapalı). Bozuksa <see cref="InvalidDataException"/>.</summary>
    public ServiceConfig Read()
    {
        lock (_lock)
        {
            using var _ = AcquireFileLock();
            return ReadUnlocked();
        }
    }

    /// <summary>
    /// Kilit altında oku → <paramref name="mutate"/> → (true dönerse) atomik yaz. Dosya bozuksa yazılmaz
    /// (<see cref="InvalidDataException"/>): elle düzeltilene kadar katılımsız erişim çalışmaz.
    /// </summary>
    public T Update<T>(Func<ServiceConfig, (bool Write, T Result)> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        lock (_lock)
        {
            using var _ = AcquireFileLock();
            var config = ReadUnlocked();
            var (write, result) = mutate(config);
            if (write)
                WriteAtomic(_path, ServiceConfigJson.Serialize(config));
            return result;
        }
    }

    public void Update(Action<ServiceConfig> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        Update(c =>
        {
            mutate(c);
            return (true, 0);
        });
    }

    private ServiceConfig ReadUnlocked()
    {
        if (!File.Exists(_path))
            return new ServiceConfig();
        var bytes = File.ReadAllBytes(_path);
        return ServiceConfigJson.Deserialize(bytes);
    }

    private FileStream AcquireFileLock()
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        long deadline = Environment.TickCount64 + (long)LockTimeout.TotalMilliseconds;
        while (true)
        {
            try
            {
                var opts = new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
                    Options = FileOptions.None,
                };
                if (!OperatingSystem.IsWindows())
                    opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                return new FileStream(_path + ".lock", opts);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(25);
            }
        }
    }

    /// <summary>Geçici dosyaya yaz, diske indir, yerine taşı (yarım yazılmış dosya kalmaz).</summary>
    public static void WriteAtomic(string path, ReadOnlySpan<byte> data)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        var opts = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var fs = new FileStream(tmp, opts))
        {
            fs.Write(data);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
