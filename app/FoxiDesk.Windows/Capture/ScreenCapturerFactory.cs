using System.Diagnostics;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Windows.Capture;

public static class ScreenCapturerFactory
{
    /// <summary>
    /// Önce DXGI Desktop Duplication dener; başlatılamazsa GDI'ye düşer. Dönen yakalayıcı çalışma sırasında
    /// DXGI desteklenmez hale gelirse (ör. döndürülmüş monitör, sürücü sıfırlaması) GDI'ye geçer ve DXGI'yi
    /// aralıklarla yeniden dener; çalışınca DXGI'ye geri döner.
    /// </summary>
    public static IScreenCapturer Create() => new AutoScreenCapturer();
}

/// <summary>DXGI'yi tercih eden, gerektiğinde GDI'ye düşen yakalayıcı. Monitör sıra numaraları iki yolda da aynıdır.</summary>
internal sealed class AutoScreenCapturer : IScreenCapturer
{
    /// <summary>GDI'deyken DXGI'nin yeniden denenme aralığı (ilk denemeler).</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);
    /// <summary>Art arda <see cref="FastRetries"/> deneme başarısız olursa (kalıcı destek yok) daha seyrek denenir.</summary>
    private static readonly TimeSpan SlowRetryInterval = TimeSpan.FromSeconds(30);
    private const int FastRetries = 10;

    private readonly object _gate = new();
    // Yalnızca Windows 8+ üzerinde atanır (yapıcıdaki sürüm denetimi).
    private DxgiScreenCapturer? _dxgi;
    private GdiScreenCapturer? _gdi;
    private int _selected;
    private bool _dxgiFailed;
    private readonly Stopwatch _sinceFallback = new();
    private int _failedRetries;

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

    private bool UseDxgi => _dxgi != null && !_dxgiFailed;

    /// <summary>Etkin yakalayıcının seçimi (monitör kaybolunca birincile düşmüş olabilir).</summary>
    public int SelectedMonitor
    {
        get
        {
            lock (_gate)
            {
                if (UseDxgi && OperatingSystem.IsWindowsVersionAtLeast(8)) _selected = _dxgi!.SelectedMonitor;
                else if (_gdi != null) _selected = _gdi.SelectedMonitor;
                return _selected;
            }
        }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (_gate)
        {
            return UseDxgi && OperatingSystem.IsWindowsVersionAtLeast(8) ? _dxgi!.GetMonitors() : Gdi().GetMonitors();
        }
    }

    public void SelectMonitor(int index)
    {
        lock (_gate)
        {
            _selected = index;
            if (UseDxgi && OperatingSystem.IsWindowsVersionAtLeast(8)) _dxgi!.SelectMonitor(index);
            else
            {
                Gdi().SelectMonitor(index);
                // Kullanıcı monitör değiştirdi: yeni monitörde DXGI hemen yeniden denensin.
                _failedRetries = 0;
                if (_dxgiFailed) TryReturnToDxgi(force: true);
            }
        }
    }

    public CapturedFrame? Capture(TimeSpan timeout)
    {
        lock (_gate)
        {
            if (_dxgiFailed) TryReturnToDxgi(force: false);
            if (UseDxgi && OperatingSystem.IsWindowsVersionAtLeast(8))
            {
                try
                {
                    return _dxgi!.Capture(timeout);
                }
                catch (Exception e) when (e is DxgiUnsupportedException or System.Runtime.InteropServices.COMException)
                {
                    // Geçici GDI yedeği: DXGI aralıklarla yeniden denenir (TryReturnToDxgi).
                    _dxgiFailed = true;
                    _failedRetries = 0;
                    _sinceFallback.Restart();
                    var gdi = Gdi();
                    gdi.SelectMonitor(Math.Min(_selected, Math.Max(0, gdi.GetMonitors().Count - 1)));
                }
            }
            return Gdi().Capture(timeout);
        }
    }

    /// <summary>GDI yedeğindeyken DXGI'yi dener; çalışırsa geri döner (ilk DXGI karesi tam karedir).</summary>
    private void TryReturnToDxgi(bool force)
    {
        if (_dxgi == null || !OperatingSystem.IsWindowsVersionAtLeast(8)) return;
        var interval = _failedRetries < FastRetries ? RetryInterval : SlowRetryInterval;
        if (!force && _sinceFallback.Elapsed < interval) return;
        _sinceFallback.Restart();

        var index = _gdi?.SelectedMonitor ?? _selected;
        if (_dxgi.TryRecover(index))
        {
            _dxgiFailed = false;
            _failedRetries = 0;
            _selected = _dxgi.SelectedMonitor;
        }
        else
        {
            _failedRetries++;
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
