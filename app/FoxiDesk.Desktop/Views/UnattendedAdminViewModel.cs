using System.Collections.ObjectModel;
using FoxiDesk.Core.Service;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

/// <summary>İzin listesindeki bir cihaz (yönetici penceresi).</summary>
public sealed class AdminDeviceItem(string spki, string name, DateTimeOffset added)
{
    public string Spki { get; } = spki;
    public string Name { get; } = string.IsNullOrWhiteSpace(name) ? "Adsız cihaz" : name;
    public string ShortFingerprint { get; } = UiText.ShortFingerprint(spki);
    public string Added { get; } = added.ToLocalTime().ToString("d MMMM yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
}

/// <summary>
/// S4-2: katılımsız erişim yönetimi (yalnızca yükseltilmiş yönetici penceresinde; <c>FoxiDesk.exe --unattended-admin</c>).
/// Varsayılan kapalı. Açmak için şifre (≥ 12 karakter) gerekir; şifre PBKDF2 ile özetlenir, kendisi saklanmaz.
/// Şifre değişince kilitleme sayacı sıfırlanır. İzin listesine cihaz parmak iziyle (64 hex) elle de eklenebilir.
/// </summary>
public sealed class UnattendedAdminViewModel : ObservableObject
{
    private readonly ServiceConfigStore _store;
    private bool _enabled;
    /// <summary>Hata avı 2: diskteki son değer — ilke yasaklarken yalnızca kapalı→açık geçişi reddedilir.</summary>
    private bool _storedEnabled;
    private bool _allowRestart;
    private bool _passwordSet;
    private string _newFingerprint = "";
    private string _newName = "";
    private string? _error;
    private string? _info;
    private string _lockText = "";

    public UnattendedAdminViewModel(ServiceConfigStore store, FoxiDesk.Core.Policy.HostPolicy? policy = null)
    {
        _store = store;
        Policy = policy ?? FoxiDesk.Core.Policy.HostPolicy.None;
        RemoveCommand = new RelayCommand(p =>
        {
            if (p is AdminDeviceItem d) Devices.Remove(d);
        });
        AddCommand = new RelayCommand(AddDevice);
        ResetLockCommand = new RelayCommand(ResetLock);
        ClearPasswordCommand = new RelayCommand(ClearPassword);
        Reload();
    }

    public ObservableCollection<AdminDeviceItem> Devices { get; } = [];

    /// <summary>
    /// S6-2: merkezi ilke. Katılımsız erişim yasaksa yalnızca AÇMAK reddedilir (host da reddeder); hata avı 2: kapatmak,
    /// cihaz çıkarmak ve şifre silmek her zaman serbest (yasak ilke eski açık ayarı temizlemeyi engellemesin).
    /// </summary>
    public FoxiDesk.Core.Policy.HostPolicy Policy { get; }

    public bool EnableLocked => !Policy.UnattendedAllowed;

    /// <summary>Kutu tıklanabilir mi: ilke yoksa her zaman; ilke yasaklıyorsa yalnızca işaretliyken (kapatmak için).</summary>
    public bool EnableEditable => !EnableLocked || Enabled;
    public string PolicyNote => "Katılımsız erişim kurumunuz tarafından kapatıldı (Grup İlkesi). Bu ayar kurumunuz tarafından yönetiliyor.";

    /// <summary>S6-2: ilke uzaktan yeniden başlatmayı kapattıysa bu seçenek etkisizdir (kilitli gösterilir).</summary>
    public bool RestartLocked => !Policy.RemoteRestartAllowed;
    public bool RestartEditable => !RestartLocked;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Set(ref _enabled, value)) OnPropertyChanged(nameof(EnableEditable));
        }
    }

    /// <summary>S5-3: katılımsız oturumda uzaktan yeniden başlatma (varsayılan kapalı).</summary>
    public bool AllowRestart
    {
        get => _allowRestart;
        set => Set(ref _allowRestart, value);
    }

    public bool PasswordSet
    {
        get => _passwordSet;
        private set
        {
            if (Set(ref _passwordSet, value)) OnPropertyChanged(nameof(PasswordHint));
        }
    }

    public string PasswordHint => PasswordSet
        ? "Şifre ayarlı. Değiştirmek için yeni şifreyi iki kez girin; boş bırakırsanız şifre değişmez."
        : $"Şifre ayarlanmamış. En az {UnattendedAccess.MinPasswordLength} karakter.";

    public string NewFingerprint
    {
        get => _newFingerprint;
        set => Set(ref _newFingerprint, value);
    }

    public string NewName
    {
        get => _newName;
        set => Set(ref _newName, value);
    }

    public string? Error
    {
        get => _error;
        private set => Set(ref _error, value);
    }

    public string? Info
    {
        get => _info;
        private set => Set(ref _info, value);
    }

    public string LockText
    {
        get => _lockText;
        private set => Set(ref _lockText, value);
    }

    public RelayCommand RemoveCommand { get; }
    public RelayCommand AddCommand { get; }
    public RelayCommand ResetLockCommand { get; }

    /// <summary>Hata avı 2: şifreyi siler (katılımsız erişim şifresiz çalışamaz: aynı anda kapatılır). İlke yasaklasa da serbest.</summary>
    public RelayCommand ClearPasswordCommand { get; }

    public void Reload()
    {
        var c = _store.Read();
        Enabled = c.Unattended.Enabled;
        _storedEnabled = c.Unattended.Enabled;
        AllowRestart = c.Unattended.AllowRestart;
        PasswordSet = c.Unattended.Password is not null;
        Devices.Clear();
        foreach (var d in c.Unattended.AllowedDevices)
            Devices.Add(new AdminDeviceItem(d.Spki, d.Name, d.Added));
        var lk = c.Unattended.Lockout;
        LockText = lk.LockedUntil is { } until && until > DateTimeOffset.UtcNow
            ? $"Kilitli: {until.ToLocalTime():HH:mm} saatine kadar ({lk.Failures} yanlış deneme)."
            : lk.Failures > 0 ? $"Son başarılı denemeden beri {lk.Failures} yanlış deneme." : "";
    }

    private void AddDevice()
    {
        Error = null;
        var hex = new string([.. NewFingerprint.Where(Uri.IsHexDigit)]).ToLowerInvariant();
        if (!ServiceConfigJson.IsSpkiHex(hex))
        {
            Error = "Parmak izi 64 onaltılık karakter olmalı (bağlanan cihazın onay panelindeki \"Ayrıntılar\" bölümünde görünür).";
            return;
        }
        if (Devices.Any(d => d.Spki == hex))
        {
            Error = "Bu cihaz zaten listede.";
            return;
        }
        if (Devices.Count >= ServiceConfigJson.MaxAllowedDevices)
        {
            Error = "İzin listesi dolu.";
            return;
        }
        Devices.Add(new AdminDeviceItem(hex, NewName.Trim(), DateTimeOffset.UtcNow));
        NewFingerprint = "";
        NewName = "";
    }

    private void ResetLock()
    {
        _store.Update(c =>
        {
            c.Unattended.Lockout = new LockoutState();
        });
        Reload();
        Info = "Kilit sıfırlandı.";
    }

    private void ClearPassword()
    {
        Error = null;
        _store.Update(c =>
        {
            c.Unattended.Password = null;
            c.Unattended.Enabled = false;
            c.Unattended.Lockout = new LockoutState();
        });
        Reload();
        Info = "Şifre silindi. Katılımsız erişim kapalı.";
    }

    /// <summary>Kaydeder. Hata metni döner (null = başarılı). Şifreler çağırandan (PasswordBox) gelir ve saklanmaz.</summary>
    public string? Save(string newPassword, string confirm)
    {
        Error = null;
        Info = null;
        PasswordHashRecord? hash = null;
        if (newPassword.Length > 0 || confirm.Length > 0)
        {
            if (!string.Equals(newPassword, confirm, StringComparison.Ordinal))
                return Error = "Şifreler aynı değil.";
            if (UnattendedAccess.ValidateNewPassword(newPassword) is { } rule)
                return Error = rule;
            hash = UnattendedAccess.HashPassword(newPassword);
        }
        if (Enabled && EnableLocked && !_storedEnabled) // yalnızca AÇMAK reddedilir
            return Error = PolicyNote;
        if (Enabled && !PasswordSet && hash == null)
            return Error = "Katılımsız erişimi açmak için bir şifre belirleyin.";
        if (Enabled && Devices.Count == 0)
            return Error = "Katılımsız erişimi açmak için en az bir izinli cihaz gerekir (iki koşul birden aranır).";

        var devices = Devices.Select(d => new AllowedDevice { Spki = d.Spki, Name = d.Name == "Adsız cihaz" ? "" : d.Name, Added = DateTimeOffset.UtcNow }).ToList();
        _store.Update(c =>
        {
            var u = c.Unattended;
            u.Enabled = Enabled;
            u.AllowRestart = AllowRestart;
            if (hash != null)
            {
                u.Password = hash;
                u.Lockout = new LockoutState(); // yeni şifre: sayaç sıfırdan
            }
            // Var olan kayıtların eklenme zamanını koru.
            var old = u.AllowedDevices.ToDictionary(d => d.Spki, d => d.Added);
            foreach (var d in devices)
            {
                if (old.TryGetValue(d.Spki, out var added)) d.Added = added;
            }
            u.AllowedDevices = devices;
        });
        Reload();
        Info = Enabled ? "Kaydedildi. Katılımsız erişim AÇIK." : "Kaydedildi. Katılımsız erişim kapalı.";
        return null;
    }
}
