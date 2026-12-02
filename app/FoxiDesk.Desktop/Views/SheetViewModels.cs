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

/// <summary>
/// Kayıtlı cihazı yeniden adlandırma sheet'i (§4.9, §5.2 Sayfa C): kullanıcının kendi etiketi, yalnızca bu bilgisayarda
/// saklanır (ağa gitmez). Boş etiket = karşı tarafın bildirdiği ada (yoksa ID'ye) dönüş. Kaydet varsayılan (Enter), Esc = Vazgeç.
/// </summary>
public sealed class RenameSheetViewModel : ObservableObject
{
    public const int MaxLength = 60;

    private readonly Action<string?> _done;
    private string _name;
    private bool _finished;

    /// <param name="done">Kaydet: normalleştirilmiş etiket ("" = etiketi kaldır); Vazgeç: null.</param>
    public RenameSheetViewModel(string idText, string currentLabel, string reportedName, Action<string?> done)
    {
        _done = done;
        IdText = idText;
        _name = currentLabel;
        Hint = reportedName.Length > 0
            ? $"Boş bırakırsanız karşı tarafın bildirdiği ad gösterilir: {reportedName}"
            : "Boş bırakırsanız ID gösterilir.";
        SaveCommand = new RelayCommand(() => Finish(Normalize(Name)));
        CancelCommand = new RelayCommand(() => Finish(null));
    }

    public string IdText { get; }
    public string Hint { get; }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public RelayCommand SaveCommand { get; }
    public RelayCommand CancelCommand { get; }

    /// <summary>Kırpar, denetim karakterlerini boşluğa çevirir, art arda boşlukları teke indirir, <see cref="MaxLength"/>'te keser.</summary>
    public static string Normalize(string? text)
    {
        var sb = new System.Text.StringBuilder();
        var space = false;
        foreach (var c in (text ?? "").Trim())
        {
            var ch = char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c;
            if (ch == ' ')
            {
                if (space) continue;
                space = true;
            }
            else
            {
                space = false;
            }
            sb.Append(ch);
        }
        var r = sb.ToString().Trim();
        return r.Length > MaxLength ? r[..MaxLength].TrimEnd() : r;
    }

    private void Finish(string? result)
    {
        if (_finished) return;
        _finished = true;
        _done(result);
    }
}
