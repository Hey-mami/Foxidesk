using System.Windows.Input;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Mvvm;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views;

public enum SheetIcon { None, Info, Warning, Danger, Update }

/// <summary>
/// Genel sheet (§4.6): başlık + gövde + iki düğme. <see cref="Primary"/> renkli ve varsayılandır (Enter);
/// Esc <see cref="Cancel"/>'ı çalıştırır (güvenli eylem). Kapatma onayı, güncelleme ayrıntıları, kaydedilmemiş ayarlar.
/// </summary>
public sealed class MessageSheetViewModel : ObservableObject
{
    public required string Title { get; init; }
    public required string Body { get; init; }
    /// <summary>Kaydırılabilir ek metin (sürüm notları). Karşı taraftan gelmez; imzalı manifest'ten.</summary>
    public string? Notes { get; init; }
    public string? Footnote { get; init; }
    public SheetIcon Icon { get; init; } = SheetIcon.Info;
    public required string PrimaryText { get; init; }
    public string? SecondaryText { get; init; }
    public required ICommand Primary { get; init; }
    public ICommand? Secondary { get; init; }
    /// <summary>Esc / güvenli eylem.</summary>
    public required ICommand Cancel { get; init; }
}

/// <summary>Parmak izi grubu: kayıtlı ile şimdiki farklıysa vurgulanır (§5.6).</summary>
public sealed record FingerprintGroup(string Text, bool Differs, bool LineBreakAfter);

/// <summary>
/// Cihaz kimliği değişti (TOFU) sheet'i — §5.6, §8 kural 12: varsayılan ve Esc = İptal (renkli); "Yeni anahtara güven"
/// yalnızca "Riski anlıyorum" işaretliyken etkin. Viewer penceresi (Ajan B) bunu kendi SheetHost'unda gösterebilir:
/// <c>new KeyChangedViewModel(ex, accepted =&gt; …)</c> + <see cref="KeyChangedSheet"/>.
/// </summary>
public sealed class KeyChangedViewModel : ObservableObject
{
    private bool _understand;
    private readonly Action<bool> _done;
    private bool _finished;

    public KeyChangedViewModel(HostKeyChangedException ex, Action<bool> done)
        : this(ex.TargetId, ex.ExpectedHex, ex.ActualHex, done)
    {
    }

    public KeyChangedViewModel(string targetId, string expectedHex, string actualHex, Action<bool> done)
    {
        _done = done;
        TargetIdText = UiText.FormatId(targetId.StartsWith("lan:", StringComparison.Ordinal) ? targetId[4..] : targetId);
        Expected = Groups(expectedHex, actualHex);
        Actual = Groups(actualHex, expectedHex);
        TrustCommand = new RelayCommand(() => Finish(true), () => Understand);
        CancelCommand = new RelayCommand(() => Finish(false));
    }

    public string TargetIdText { get; }
    public IReadOnlyList<FingerprintGroup> Expected { get; }
    public IReadOnlyList<FingerprintGroup> Actual { get; }

    public bool Understand
    {
        get => _understand;
        set => Set(ref _understand, value);
    }

    public RelayCommand TrustCommand { get; }
    public RelayCommand CancelCommand { get; }

    private void Finish(bool trust)
    {
        if (_finished) return;
        if (trust && !Understand) return;
        _finished = true;
        _done(trust);
    }

    private static List<FingerprintGroup> Groups(string hex, string other)
    {
        var list = new List<FingerprintGroup>();
        for (var i = 0; i < hex.Length; i += 4)
        {
            var g = hex.Substring(i, Math.Min(4, hex.Length - i));
            var o = i < other.Length ? other.Substring(i, Math.Min(4, other.Length - i)) : "";
            list.Add(new FingerprintGroup(g, !string.Equals(g, o, StringComparison.OrdinalIgnoreCase), (i / 4) % 4 == 3));
        }
        return list;
    }
}
