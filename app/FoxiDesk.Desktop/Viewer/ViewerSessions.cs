using System.Collections.ObjectModel;
using System.ComponentModel;
using FoxiDesk.Desktop.Mvvm;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>
/// S5-4: açık viewer oturumlarının listesi ("Oturumlar" geçiş menüsü). Her viewer penceresi kendini kaydeder; araç
/// çubuğundaki düğme 2+ oturum varken görünür ve diğer pencereye geçirir.
/// <para>Neden sekme değil: viewer penceresi pencere düzeyinde kaynaklar kullanır — klavye filtresi
/// (<c>ComponentDispatcher.ThreadFilterMessage</c>, odaklı pencereye göre), WndProc kancası, <c>WindowChrome</c> başlığı,
/// Mica ve tam ekran kipi — ve S5-1/S5-2/S5-3 aynı pencereye panel ekliyor. Tek pencerede sekmeler bu durumun oturum
/// başına ayrılmasını ve büyük bir yeniden yapılandırmayı gerektirirdi; ayrı pencereler + geçiş menüsü aynı kullanımı
/// (aynı anda 2+ oturum, tek tıkla geçiş; görev çubuğunda da gruplanır) riski düşük sağlar.</para>
/// UI iş parçacığında kullanılır.
/// </summary>
public sealed class ViewerSessionList : ObservableObject
{
    public ObservableCollection<ViewerSessionEntry> Items { get; } = [];

    public int Count => Items.Count;

    /// <summary>Geçiş düğmesi yalnızca birden fazla oturum varken görünür.</summary>
    public bool Multiple => Items.Count > 1;

    public string Tip => $"Açık oturumlar ({Items.Count}): diğerine geçin";

    public ViewerSessionEntry Add(ViewerViewModel vm, Action activate) => Add(new ViewerSessionEntry(vm, activate));

    internal ViewerSessionEntry Add(ViewerSessionEntry e)
    {
        Items.Add(e);
        Changed();
        return e;
    }

    public void Remove(ViewerSessionEntry entry)
    {
        if (!Items.Remove(entry)) return;
        entry.Detach();
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(Multiple));
        OnPropertyChanged(nameof(Tip));
    }
}

/// <summary>Listede bir viewer oturumu: başlık (ad veya ID) ve alt satır (ID / durum), pencereyi öne getirme.</summary>
public sealed class ViewerSessionEntry : ObservableObject
{
    private readonly ViewerViewModel? _vm;
    private readonly Action _activate;

    internal ViewerSessionEntry(ViewerViewModel? vm, Action activate, string? title = null, string? subtitle = null)
    {
        _vm = vm;
        _activate = activate;
        Title = title ?? vm?.PeerTitle ?? "";
        Subtitle = subtitle ?? vm?.PeerSubtitle ?? "";
        if (_vm != null) _vm.PropertyChanged += OnVm;
    }

    public string Title { get; private set; }
    public string Subtitle { get; private set; }

    public void Activate() => _activate();

    internal bool Is(ViewerViewModel vm) => ReferenceEquals(_vm, vm);

    internal void Detach()
    {
        if (_vm != null) _vm.PropertyChanged -= OnVm;
    }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewerViewModel.PeerTitle))
        {
            Title = _vm!.PeerTitle;
            OnPropertyChanged(nameof(Title));
        }
        else if (e.PropertyName == nameof(ViewerViewModel.PeerSubtitle))
        {
            Subtitle = _vm!.PeerSubtitle;
            OnPropertyChanged(nameof(Subtitle));
        }
    }
}

/// <summary>Uygulama genelindeki tek liste (viewer pencereleri aynı UI iş parçacığındadır).</summary>
public static class ViewerSessions
{
    public static ViewerSessionList List { get; } = new();

    /// <summary>Ekran görüntüsü modu ve testler: gerçek pencere açmadan örnek bir oturum ekler (geri almak için <see cref="ViewerSessionList.Remove"/>).</summary>
    public static ViewerSessionEntry AddSample(string title, string subtitle) =>
        List.Add(new ViewerSessionEntry(null, () => { }, title, subtitle));
}
