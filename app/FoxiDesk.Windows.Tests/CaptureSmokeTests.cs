using FoxiDesk.Core.Platform;
using FoxiDesk.Windows.Capture;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// Ekran yakalama duman testi. CI runner'larında masaüstü/DXGI olmayabilir: yakalayıcı oluşturulamaz,
/// monitör yoksa veya birkaç denemede kare gelmezse test nedenini yazarak atlanır (geçer).
/// Kare gelirse boyutları mutlaka tutarlı olmalı.
/// </summary>
public sealed class CaptureSmokeTests(ITestOutputHelper output)
{
    private const int Attempts = 5;

    [WindowsFact]
    public void Auto_capturer_returns_sane_frame_or_skips()
    {
        IScreenCapturer capturer;
        try { capturer = ScreenCapturerFactory.Create(); }
        catch (Exception e)
        {
            output.WriteLine($"ATLANDI: yakalayıcı oluşturulamadı ({e.GetType().Name}: {e.Message}).");
            return;
        }
        using (capturer)
        {
            output.WriteLine("Başlangıç yöntemi: " + Method(capturer));
            Smoke(capturer);
            output.WriteLine("Kullanılan yöntem (yakalamadan sonra): " + Method(capturer));
        }
    }

    [Fact]
    public void Gdi_capture_includes_layered_windows_so_viewer_sees_what_host_sees()
    {
        // S6-0: çizim kaplaması / bant katmanlı pencere; CAPTUREBLT olmadan GDI yakalamasında görünmezdi.
        Assert.True(GdiScreenCapturer.CopyOperation.HasFlag(System.Drawing.CopyPixelOperation.CaptureBlt));
        Assert.True(GdiScreenCapturer.CopyOperation.HasFlag(System.Drawing.CopyPixelOperation.SourceCopy));
    }

    [WindowsFact]
    public void Gdi_capturer_returns_sane_frame_or_skips()
    {
        IScreenCapturer capturer;
        try { capturer = new GdiScreenCapturer(); }
        catch (Exception e)
        {
            output.WriteLine($"ATLANDI: GDI yakalayıcı oluşturulamadı ({e.GetType().Name}: {e.Message}).");
            return;
        }
        using (capturer)
            Smoke(capturer);
    }

    private static string Method(IScreenCapturer c) => c is AutoScreenCapturer a ? a.Method : c.GetType().Name;

    private void Smoke(IScreenCapturer capturer)
    {
        var monitors = capturer.GetMonitors();
        foreach (var m in monitors)
            output.WriteLine($"Monitör {m.Index}: {m.Name} ({m.X},{m.Y}) {m.Width}×{m.Height}{(m.Primary ? " birincil" : "")}");
        if (monitors.Count == 0)
        {
            output.WriteLine("ATLANDI: monitör bulunamadı (runner'da etkileşimli masaüstü yok?).");
            return;
        }
        Assert.All(monitors, m => Assert.True(m.Width > 0 && m.Height > 0, $"Monitör {m.Index} boyutu geçersiz: {m.Width}×{m.Height}"));
        Assert.True(monitors.Select(m => m.Index).Distinct().Count() == monitors.Count, "Monitör sıra numaraları benzersiz olmalı.");

        var selected = monitors.First(m => m.Index == capturer.SelectedMonitor);
        CapturedFrame? frame = null;
        Exception? lastError = null;
        for (int i = 0; i < Attempts && frame is null; i++)
        {
            try { frame = capturer.Capture(TimeSpan.FromSeconds(1)); }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException)
            {
                lastError = e;
                output.WriteLine($"Deneme {i + 1}: {e.GetType().Name}: {e.Message}");
            }
        }
        if (frame is null)
        {
            output.WriteLine($"ATLANDI: {Attempts} denemede kare gelmedi" +
                             (lastError is null ? " (ekran değişmiyor veya masaüstü yok)." : $" (son hata: {lastError.Message})."));
            return;
        }

        output.WriteLine($"Kare: {frame.Width}×{frame.Height}, stride {frame.Stride}, tam kare: {frame.FullFrame}, kirli: {frame.DirtyRects.Count}");
        Assert.True(frame.Width == selected.Width && frame.Height == selected.Height,
            $"Kare boyutu {frame.Width}×{frame.Height}, seçili monitör {selected.Width}×{selected.Height} olmalı.");
        Assert.True(frame.Stride >= frame.Width * 4, $"Stride ({frame.Stride}) genişlik×4'ten ({frame.Width * 4}) küçük olamaz.");
        Assert.True(frame.Bgra.Length >= (long)frame.Stride * (frame.Height - 1) + frame.Width * 4,
            $"BGRA tamponu ({frame.Bgra.Length} bayt) kare için yetersiz.");
        Assert.True(frame.FullFrame || frame.DirtyRects.Count > 0 || frame.Cursor is not null,
            "Kare tam kare, kirli bölge ya da imleç değişikliği taşımalı (boş kare yerine null dönülmeli).");
        foreach (var r in frame.DirtyRects)
        {
            Assert.True(!r.IsEmpty && r.X >= 0 && r.Y >= 0 && r.Right <= frame.Width && r.Bottom <= frame.Height,
                $"Kirli bölge kare dışında: {r} (kare {frame.Width}×{frame.Height}).");
        }
    }
}
