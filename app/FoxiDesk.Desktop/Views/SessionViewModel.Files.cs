using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Mvvm;

namespace FoxiDesk.Desktop.Views;

// S5-2: host tarafında "Dosya alabilir" izni (oturum sırasında açılıp kapatılabilir) ve süren aktarımın bant gösterimi.
public sealed partial class SessionViewModel
{
    private bool _fileRead;
    private bool _fileReadSupported;
    private string? _transferText;
    private RelayCommand? _cancelTransfer;

    /// <summary>Kullanıcı "Dosyalarıma erişebilir" anahtarını değiştirdi (AppHost → HostAgent.SetFileReadAllowed).</summary>
    public event Action<bool>? FileReadRequested;

    /// <summary>Kullanıcı süren aktarımı durdurdu (AppHost → HostAgent.CancelFileTransfers).</summary>
    public event Action? CancelTransferRequested;

    /// <summary>Platform göz atmayı destekliyor (servis modunda false): anahtar yalnızca o zaman görünür.</summary>
    public bool FileReadSupported
    {
        get => _fileReadSupported;
        set => Set(ref _fileReadSupported, value);
    }

    /// <summary>
    /// "Dosya alabilir": karşı taraf bu bilgisayardaki dosyalara göz atıp indirebilir. Arayüzden değişince istek gönderilir;
    /// gerçek durum <see cref="ApplyFileRead"/> ile (Core onaylayınca) yansır.
    /// </summary>
    public bool FileRead
    {
        get => _fileRead;
        set
        {
            if (value == _fileRead) return;
            FileReadRequested?.Invoke(value);
            OnPropertyChanged(); // istek reddedildiyse onay kutusu eski değere döner
        }
    }

    /// <summary>Core'dan gelen güncel izin.</summary>
    public void ApplyFileRead(bool on)
    {
        if (!Set(ref _fileRead, on, nameof(FileRead))) return;
        OnPropertyChanged(nameof(FileReadText));
        OnPropertyChanged(nameof(FileReadTip));
        OnPropertyChanged(nameof(FileReadIconOpacity));
    }

    /// <summary>Banttaki klasör düğmesinin ipucu (S6-0: her izleyici için ayrı anahtar).</summary>
    public string FileReadTip => FileRead
        ? "Dosyalarınıza erişebilir. Kapatmak için tıklayın."
        : "Dosyalarınıza erişemez. İzin vermek için tıklayın.";

    /// <summary>Klasör simgesi: izin açıkken tam, kapalıyken soluk.</summary>
    public double FileReadIconOpacity => FileRead ? 1.0 : 0.45;

    public string FileReadText => FileRead ? "Dosyalarınıza erişebilir" : "Dosyalarınıza erişemez";

    /// <summary>Banttaki aktarım metni ("Dosya gönderiliyor: rapor.pdf · %40"); null = aktarım yok.</summary>
    public string? TransferText
    {
        get => _transferText;
        private set
        {
            if (Set(ref _transferText, value)) OnPropertyChanged(nameof(IsTransferring));
        }
    }

    public bool IsTransferring => TransferText != null;

    public RelayCommand CancelTransferCommand => _cancelTransfer ??= new RelayCommand(() => CancelTransferRequested?.Invoke(), () => IsTransferring);

    /// <summary>Core'dan gelen aktarım durumu (UI iş parçacığında çağrılmalı).</summary>
    public void OnFileActivity(FileActivity a)
    {
        ArgumentNullException.ThrowIfNull(a);
        if (a.State == FileActivityState.Finished)
        {
            TransferText = null;
            return;
        }
        var verb = a.Direction == FileDirection.ToViewer ? "Dosya gönderiliyor" : "Dosya alınıyor";
        var pct = a.Size > 0 ? $" · %{Math.Clamp(a.Done * 100 / a.Size, 0, 100)}" : "";
        TransferText = $"{verb}: {a.Name}{pct}";
    }
}
