using System.ComponentModel;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Capture;
using FoxiDesk.Windows.Input;

namespace FoxiDesk.Windows.Service;

/// <summary>
/// S4-2: giriş masaüstünü izleme (Default ↔ Winlogon/güvenli masaüstü: oturum açma ekranı, UAC, Ctrl+Alt+Del).
/// Oturum ajanının yakalama ve girdi iş parçacıkları her işlemden önce <see cref="SyncCurrentThread"/> çağırır;
/// masaüstü değiştiyse iş parçacığı yeni masaüstüne geçer (<c>SetThreadDesktop</c>). Bu yalnızca SYSTEM olarak ve
/// penceresi olmayan iş parçacıklarında çalışır (oturum ajanı). Normal kullanıcı süreci Winlogon'u açamaz.
/// </summary>
public static class InputDesktop
{
    [ThreadStatic] private static nint t_desktop;
    [ThreadStatic] private static string? t_name;

    /// <summary>Şu anki iş parçacığını giriş masaüstüne taşır. Masaüstü değiştiyse true (yakalayıcı yeniden kurulmalı).</summary>
    public static bool SyncCurrentThread()
    {
        nint h = ServiceNative.OpenInputDesktop(0, false, ServiceNative.DESKTOP_ACCESS);
        if (h == 0)
            return false; // ör. masaüstü geçişi sürüyor; bir sonraki çağrıda tekrar denenir
        string? name = NameOf(h);
        if (name is not null && string.Equals(name, t_name, StringComparison.OrdinalIgnoreCase))
        {
            ServiceNative.CloseDesktop(h);
            return false;
        }
        if (!ServiceNative.SetThreadDesktop(h))
        {
            int err = Marshal.GetLastPInvokeError();
            ServiceNative.CloseDesktop(h);
            throw new Win32Exception(err, "SetThreadDesktop başarısız.");
        }
        // Eski tutamaç artık iş parçacığına atanmış değil: kapatılabilir.
        if (t_desktop != 0)
            ServiceNative.CloseDesktop(t_desktop);
        t_desktop = h;
        bool changed = t_name is not null;
        t_name = name;
        return changed;
    }

    /// <summary>Şu anki giriş masaüstünün adı ("Default", "Winlogon", "Screen-saver"); açılamazsa null.</summary>
    public static string? CurrentName()
    {
        nint h = ServiceNative.OpenInputDesktop(0, false, ServiceNative.DESKTOP_ACCESS);
        if (h == 0)
            return null;
        try { return NameOf(h); }
        finally { ServiceNative.CloseDesktop(h); }
    }

    private static unsafe string? NameOf(nint desktop)
    {
        char* buf = stackalloc char[128];
        return ServiceNative.GetUserObjectInformationW(desktop, ServiceNative.UOI_NAME, buf, 128 * sizeof(char), out _)
            ? new string(buf)
            : null;
    }
}

/// <summary>
/// S4-2: giriş masaüstünü izleyen yakalayıcı. Masaüstü değişince iç yakalayıcıyı (DXGI duplication o masaüstüne
/// bağlıdır) yeniden oluşturur; seçili monitör korunur. Tüm çağrılar aynı iş parçacığından yapılmalıdır.
/// </summary>
public sealed class DesktopFollowingCapturer : IScreenCapturer
{
    private readonly Func<IScreenCapturer> _factory;
    private IScreenCapturer _inner;

    public DesktopFollowingCapturer(Func<IScreenCapturer>? factory = null)
    {
        _factory = factory ?? ScreenCapturerFactory.Create;
        Sync();
        _inner = _factory();
    }

    public int SelectedMonitor => _inner.SelectedMonitor;

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        Follow();
        return _inner.GetMonitors();
    }

    public void SelectMonitor(int index)
    {
        Follow();
        _inner.SelectMonitor(index);
    }

    public CapturedFrame? Capture(TimeSpan timeout)
    {
        Follow();
        return _inner.Capture(timeout);
    }

    private void Follow()
    {
        if (!Sync())
            return;
        int selected = _inner.SelectedMonitor;
        _inner.Dispose();
        _inner = _factory();
        if (_inner.GetMonitors().Any(m => m.Index == selected))
            _inner.SelectMonitor(selected);
    }

    private static bool Sync()
    {
        try { return InputDesktop.SyncCurrentThread(); }
        catch (Win32Exception) { return false; }
    }

    public void Dispose() => _inner.Dispose();
}

/// <summary>S4-2: her girdiden önce iş parçacığını giriş masaüstüne taşıyan <see cref="IInputInjector"/>.</summary>
public sealed class DesktopFollowingInput(IInputInjector? inner = null) : IInputInjector
{
    private readonly IInputInjector _inner = inner ?? new SendInputInjector();

    public void Key(ushort scanCode, bool up, bool extended)
    {
        Sync();
        _inner.Key(scanCode, up, extended);
    }

    public void Text(string text)
    {
        Sync();
        _inner.Text(text);
    }

    public void Mouse(MouseInput input, MonitorInfo monitor)
    {
        Sync();
        _inner.Mouse(input, monitor);
    }

    public void ReleaseAll()
    {
        Sync();
        _inner.ReleaseAll();
    }

    private static void Sync()
    {
        try { InputDesktop.SyncCurrentThread(); }
        catch (Win32Exception) { /* girdi eski masaüstüne gider; bir sonraki çağrıda tekrar denenir */ }
    }
}
