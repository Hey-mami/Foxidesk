using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Input;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// SendInput'a giden yapıların boyutları (yanlış cbSize'da SendInput sessizce 0 döner) ve fare koordinat
/// dönüşümünün saf hesabı. Runner'da gerçek girdi gönderilmez.
/// </summary>
public sealed class SendInputStructureTests
{
    [WindowsFact]
    public void Input_struct_sizes_match_win32_abi()
    {
        bool x64 = Environment.Is64BitProcess;
        int expectedInput = x64 ? 40 : 28;
        Assert.True(Unsafe.SizeOf<INPUT>() == expectedInput,
            $"sizeof(INPUT) = {Unsafe.SizeOf<INPUT>()}, Win32 ABI'si {expectedInput} bekler (SendInput cbSize).");
        Assert.True(Marshal.SizeOf<INPUT>() == expectedInput,
            $"Marshal.SizeOf<INPUT>() = {Marshal.SizeOf<INPUT>()}, beklenen {expectedInput}.");
        int unionOffset = (int)Marshal.OffsetOf<INPUT>(nameof(INPUT.Anonymous));
        Assert.True(unionOffset == (x64 ? 8 : 4), $"INPUT birleşiminin ofseti {unionOffset}, beklenen {(x64 ? 8 : 4)}.");
        Assert.True(Unsafe.SizeOf<MOUSEINPUT>() == (x64 ? 32 : 24), $"sizeof(MOUSEINPUT) = {Unsafe.SizeOf<MOUSEINPUT>()}.");
        Assert.True(Unsafe.SizeOf<KEYBDINPUT>() == (x64 ? 24 : 16), $"sizeof(KEYBDINPUT) = {Unsafe.SizeOf<KEYBDINPUT>()}.");
    }

    /// <summary>Normalize değerden sanal masaüstü pikseline geri dönüş (Windows'un MOUSEEVENTF_VIRTUALDESK eşlemesi).</summary>
    private static double BackToPixel(int n, int v, int size) => v + n * (size - 1) / 65535.0;

    [WindowsFact]
    public void Mouse_normalization_single_monitor_is_identity()
    {
        var m = new MonitorInfo(0, "M0", 0, 0, 1920, 1080, true);
        foreach (ushort c in new ushort[] { 0, 1, 1000, 32768, 65534, 65535 })
        {
            var (nx, ny) = SendInputInjector.ToVirtualDesk(c, c, m, 0, 0, 1920, 1080);
            Assert.True(Math.Abs(nx - c) <= 1 && Math.Abs(ny - c) <= 1,
                $"Tek monitörde dönüşüm birim olmalı: girdi {c} → ({nx},{ny}).");
        }
    }

    [WindowsFact]
    public void Mouse_normalization_maps_secondary_and_negative_monitors_to_correct_pixels()
    {
        // Sanal masaüstü: sol monitör (-1280,0,1280x1024), birincil (0,0,1920x1080), sağ (1920,-200,1024x768).
        int vx = -1280, vy = -200, vw = 1280 + 1920 + 1024, vh = 1080 + 200;
        var monitors = new[]
        {
            new MonitorInfo(0, "LEFT", -1280, 0, 1280, 1024, false),
            new MonitorInfo(1, "MAIN", 0, 0, 1920, 1080, true),
            new MonitorInfo(2, "RIGHT", 1920, -200, 1024, 768, false),
        };
        foreach (var m in monitors)
        {
            foreach (var (ix, iy) in new (ushort, ushort)[] { (0, 0), (65535, 65535), (32768, 16384), (100, 60000) })
            {
                double wantX = m.X + ix * (m.Width - 1) / 65535.0;
                double wantY = m.Y + iy * (m.Height - 1) / 65535.0;
                var (nx, ny) = SendInputInjector.ToVirtualDesk(ix, iy, m, vx, vy, vw, vh);
                Assert.True(nx is >= 0 and <= 65535 && ny is >= 0 and <= 65535, $"Normalize değer aralık dışında: ({nx},{ny}).");
                double gotX = BackToPixel(nx, vx, vw), gotY = BackToPixel(ny, vy, vh);
                Assert.True(Math.Abs(gotX - wantX) <= 1 && Math.Abs(gotY - wantY) <= 1,
                    $"{m.Name} ({ix},{iy}): hedef piksel ({wantX:F1},{wantY:F1}), dönüşüm sonrası ({gotX:F1},{gotY:F1}).");
            }
        }
    }

    [WindowsFact]
    public void Mouse_normalization_clamps_and_survives_degenerate_virtual_screen()
    {
        // Eskimiş monitör bilgisi: monitör sanal masaüstünün dışında kalmış.
        var stale = new MonitorInfo(1, "OLD", 5000, 5000, 800, 600, false);
        var (nx, ny) = SendInputInjector.ToVirtualDesk(65535, 65535, stale, 0, 0, 1920, 1080);
        Assert.True(nx == 65535 && ny == 65535, $"Dışarıdaki koordinat 65535'e kırpılmalı: ({nx},{ny}).");
        var left = new MonitorInfo(1, "LEFT", -3000, -3000, 800, 600, false);
        (nx, ny) = SendInputInjector.ToVirtualDesk(0, 0, left, 0, 0, 1920, 1080);
        Assert.True(nx == 0 && ny == 0, $"Soldaki koordinat 0'a kırpılmalı: ({nx},{ny}).");

        // GetSystemMetrics 0 dönerse (ör. oturum yok) sıfıra bölme olmamalı.
        var m = new MonitorInfo(0, "M0", 0, 0, 1, 1, true);
        (nx, ny) = SendInputInjector.ToVirtualDesk(32768, 32768, m, 0, 0, 0, 0);
        Assert.True(nx is >= 0 and <= 65535 && ny is >= 0 and <= 65535, $"Bozuk ekran ölçüsünde aralık dışı: ({nx},{ny}).");
    }
}
