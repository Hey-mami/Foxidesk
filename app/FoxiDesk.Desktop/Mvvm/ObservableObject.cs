using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FoxiDesk.Desktop.Mvvm;

/// <summary>INotifyPropertyChanged tabanı (dış MVVM kütüphanesi yok — ADR-007).</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Değer değiştiyse atar ve bildirim yayar.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
