using FoxiDesk.Desktop.Viewer.Logic;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S7 (P3): uzak imleç yerel fare konumunda çizilir; host imleci taşırsa host konumuna dönülür.</summary>
public class LocalCursorPolicyTests
{
    [Fact]
    public void Controlling_with_local_mouse_draws_locally_and_ignores_echoes()
    {
        var p = new LocalCursorPolicy();
        Assert.False(p.UseLocal(controlling: true)); // fare henüz yüzeyde değil
        p.OnLocalMove(100, 100, 0);
        p.OnLocalMove(120, 110, 8);
        p.OnLocalMove(140, 120, 16);
        Assert.True(p.UseLocal(true));
        Assert.Equal((140, 120), p.Local);
        // Host'tan gecikmeli yankılar (normalizasyon yuvarlamasıyla ±1 px): yerelde kalınır.
        p.OnHostPosition(101, 99, 60);
        p.OnHostPosition(120, 111, 70);
        Assert.True(p.UseLocal(true));
        Assert.False(p.HostOverride);
    }

    [Fact]
    public void View_only_never_draws_locally()
    {
        var p = new LocalCursorPolicy();
        p.OnLocalMove(10, 10, 0);
        Assert.False(p.UseLocal(controlling: false));
    }

    [Fact]
    public void Programmatic_host_move_wins_until_local_mouse_moves_again()
    {
        var p = new LocalCursorPolicy();
        p.OnLocalMove(200, 200, 0);
        p.OnHostPosition(200, 200, 40); // yankı
        p.OnHostPosition(960, 540, 500); // uygulama SetCursorPos ile ortaya taşıdı
        Assert.True(p.HostOverride);
        Assert.False(p.UseLocal(true));
        p.OnLocalMove(205, 200, 600); // teknisyen fareyi oynattı: yerel kazanır
        Assert.True(p.UseLocal(true));
    }

    [Fact]
    public void Old_echoes_expire_and_same_position_shape_change_is_not_a_move()
    {
        var p = new LocalCursorPolicy();
        p.OnLocalMove(50, 50, 0);
        p.OnLocalMove(60, 60, 10);
        // Fare 10 sn duruyor; host yalnızca şekil değişimiyle aynı konumu bildiriyor.
        p.OnHostPosition(60, 60, 10_000);
        Assert.True(p.UseLocal(true));
        // Eski (süresi geçmiş) bir konum artık yankı sayılmaz.
        p.OnHostPosition(50, 50, 10_010);
        Assert.True(p.HostOverride);
    }

    [Fact]
    public void Reset_forgets_local_position()
    {
        var p = new LocalCursorPolicy();
        p.OnLocalMove(1, 1, 0);
        p.Reset();
        Assert.Null(p.Local);
        Assert.False(p.UseLocal(true));
        p.OnHostPosition(500, 500, 10); // yerel yokken host konumu zaten kullanılır
        Assert.False(p.HostOverride);
    }
}
