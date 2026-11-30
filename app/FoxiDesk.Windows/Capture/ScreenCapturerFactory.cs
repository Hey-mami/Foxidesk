using FoxiDesk.Core.Platform;

namespace FoxiDesk.Windows.Capture;

public static class ScreenCapturerFactory
{
    /// <summary>
    /// Önce DXGI Desktop Duplication dener; başlatılamazsa GDI'ye düşer. Dönen yakalayıcı çalışma sırasında
    /// DXGI desteklenmez hale gelirse (ör. döndürülmüş monitör, sanal ekran kartı) kendiliğinden GDI'ye geçer.
    /// </summary>
    public static IScreenCapturer Create() => new AutoScreenCapturer();
}

/// <summary>DXGI'yi tercih eden, gerektiğinde GDI'ye düşen yakalayıcı. Monitör sıra numaraları iki yolda da aynıdır.</summary>
internal sealed class AutoScreenCapturer : IScreenCapturer
{
    private readonly object _gate = new();
    // Yalnızca Windows 8+ üzerinde atanır (yapıcıdaki sürüm denetimi).
    private DxgiScreenCapturer? _dxgi;
    private GdiScreenCapturer? _gdi;
    private int _selected;
    private bool _dxgiFailedForSelection;

    public AutoScreenCapturer()
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(8)) throw new PlatformNotSupportedException();
            _dxgi = new DxgiScreenCapturer();
            _selected = _dxgi.SelectedMonitor;
        }
        catch (Exception)
        {
            _dxgi = null;
            _gdi = new GdiScreenCapturer();
            _selected = _gdi.SelectedMonitor;
        }
    }

    /// <summary>Tanılama için: şu anda kullanılan yöntem.</summary>
    public string Method
    {
        get { lock (_gate) { return UseDxgi ? "DXGI" : "GDI"; } }
    }

    private bool UseDxgi => _dxgi != null && !_dxgiFailedForSelection;

    public int SelectedMonitor
    {
        get { lock (_gate) { return _selected; } }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (_gate)
        {
            return _dxgi != null && OperatingSystem.IsWindowsVersionAtLeast(8) ? _dxgi.GetMonitors() : Gdi().GetMonitors();
        }
    }

    public void SelectMonitor(int index)
    {
        lock (_gate)
        {
            _selected = index;
            _dxgiFailedForSelection = false;
            if (_dxgi != null && OperatingSystem.IsWindowsVersionAtLeast(8)) _dxgi.SelectMonitor(index);
            else Gdi().SelectMonitor(index);
        }
    }

    public CapturedFrame? Capture(TimeSpan timeout)
    {
        lock (_gate)
        {
            if (UseDxgi && OperatingSystem.IsWindowsVersionAtLeast(8))
            {
                try
                {
                    return _dxgi!.Capture(timeout);
                }
                catch (DxgiUnsupportedException)
                {
                    _dxgiFailedForSelection = true;
                    var gdi = Gdi();
                    gdi.SelectMonitor(Math.Min(_selected, Math.Max(0, gdi.GetMonitors().Count - 1)));
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    _dxgiFailedForSelection = true;
                    var gdi = Gdi();
                    gdi.SelectMonitor(Math.Min(_selected, Math.Max(0, gdi.GetMonitors().Count - 1)));
                }
            }
            return Gdi().Capture(timeout);
        }
    }

    private GdiScreenCapturer Gdi() => _gdi ??= new GdiScreenCapturer();

    public void Dispose()
    {
        lock (_gate)
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(8)) _dxgi?.Dispose();
            _gdi?.Dispose();
            _dxgi = null;
            _gdi = null;
        }
    }
}
