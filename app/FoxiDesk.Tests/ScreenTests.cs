using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;

namespace FoxiDesk.Tests;

public sealed class ScreenTests
{
    private static CapturedFrame Frame(byte[] buf, int w, int h, int stride, IReadOnlyList<PixelRect>? dirty = null, bool full = false) =>
        new() { Width = w, Height = h, Stride = stride, Bgra = buf, DirtyRects = dirty ?? [], FullFrame = full };

    private static void Paint(byte[] buf, int stride, int x, int y, byte v = 0xAA)
    {
        for (int c = 0; c < 4; c++)
            buf[y * stride + x * 4 + c] = v;
    }

    [Fact]
    public void First_frame_and_size_change_return_full_screen()
    {
        var d = new TileDiffer();
        var buf = new byte[200 * 100 * 4];
        Assert.Equal([new PixelRect(0, 0, 200, 100)], d.FindChanged(Frame(buf, 200, 100, 800)));
        Assert.Empty(d.FindChanged(Frame(buf, 200, 100, 800)));
        var buf2 = new byte[100 * 50 * 4];
        Assert.Equal([new PixelRect(0, 0, 100, 50)], d.FindChanged(Frame(buf2, 100, 50, 400, [new PixelRect(0, 0, 1, 1)])));
        Assert.Equal([new PixelRect(0, 0, 100, 50)], d.FindChanged(Frame(buf2, 100, 50, 400, full: true)));
    }

    [Fact]
    public void Only_tiles_with_real_changes_inside_dirty_rects_are_reported()
    {
        var d = new TileDiffer();
        var buf = new byte[256 * 128 * 4];
        d.FindChanged(Frame(buf, 256, 128, 1024));

        // Kirli ama içerik aynı → değişiklik yok.
        Assert.Empty(d.FindChanged(Frame(buf, 256, 128, 1024, [new PixelRect(0, 0, 256, 128)])));

        // Tek piksel → tek karo.
        Paint(buf, 1024, 70, 10);
        Assert.Equal([new PixelRect(64, 0, 64, 64)], d.FindChanged(Frame(buf, 256, 128, 1024, [new PixelRect(70, 10, 1, 1)])));

        // Kirli dikdörtgen dışında kalan değişiklik görülmez (yakalayıcıya güvenilir).
        Paint(buf, 1024, 200, 100, 0x11);
        Assert.Empty(d.FindChanged(Frame(buf, 256, 128, 1024, [new PixelRect(0, 0, 10, 10)])));
    }

    [Fact]
    public void Adjacent_tiles_merge_horizontally_but_not_vertically()
    {
        var d = new TileDiffer();
        var buf = new byte[256 * 128 * 4];
        d.FindChanged(Frame(buf, 256, 128, 1024));
        Paint(buf, 1024, 10, 10);   // (0,0)
        Paint(buf, 1024, 80, 10);   // (1,0)
        Paint(buf, 1024, 200, 10);  // (3,0) — (2,0) değişmedi
        Paint(buf, 1024, 10, 100);  // (0,1)
        var r = d.FindChanged(Frame(buf, 256, 128, 1024, [new PixelRect(0, 0, 256, 128)]));
        Assert.Equal(
            [new PixelRect(0, 0, 128, 64), new PixelRect(192, 0, 64, 64), new PixelRect(0, 64, 64, 64)],
            r);
    }

    [Fact]
    public void Edge_tiles_are_clamped_and_stride_padding_is_ignored()
    {
        var d = new TileDiffer();
        int w = 100, h = 70, stride = 100 * 4 + 32; // satır sonunda dolgu
        var buf = new byte[stride * h];
        d.FindChanged(Frame(buf, w, h, stride));
        buf[stride - 1] = 0xFF; // dolgu baytı: görünmez
        Assert.Empty(d.FindChanged(Frame(buf, w, h, stride, [new PixelRect(0, 0, w, h)])));

        Paint(buf, stride, 99, 69);
        Assert.Equal([new PixelRect(64, 64, 36, 6)], d.FindChanged(Frame(buf, w, h, stride, [new PixelRect(90, 60, 50, 50)])));
        // Önceki tampon güncellendi: aynı kare tekrar verilirse değişiklik yok.
        Assert.Empty(d.FindChanged(Frame(buf, w, h, stride, [new PixelRect(0, 0, w, h)])));
    }

    [Fact]
    public void Invalid_frames_are_rejected()
    {
        var d = new TileDiffer();
        Assert.Throws<ArgumentException>(() => d.FindChanged(Frame(new byte[10], 100, 100, 400)));
        Assert.Throws<ArgumentException>(() => d.FindChanged(Frame(new byte[400], 100, 1, 100)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileDiffer(4));
    }

    [Fact]
    public void Buffer_copy_tracks_latest_frame()
    {
        var d = new TileDiffer(16);
        var buf = new byte[32 * 32 * 4];
        d.FindChanged(Frame(buf, 32, 32, 128));
        Paint(buf, 128, 20, 20, 0x42);
        d.FindChanged(Frame(buf, 32, 32, 128, [new PixelRect(20, 20, 1, 1)]));
        Assert.Equal(buf, d.Buffer);
        Assert.Equal(128, d.Stride);
    }

    [Fact]
    public void DirtyTileMap_unions_and_merges()
    {
        var m = new DirtyTileMap(64);
        m.EnsureSize(200, 100);
        Assert.True(m.IsEmpty);
        m.Add(new PixelRect(0, 0, 10, 10));
        m.Add(new PixelRect(70, 5, 10, 10));
        m.Add(new PixelRect(5, 5, 1, 1)); // aynı karo
        m.Add(new PixelRect(190, 90, 100, 100)); // kenarda kırpılır
        m.Add(new PixelRect(-50, -50, 10, 10)); // tamamen dışarıda
        Assert.Equal([new PixelRect(0, 0, 128, 64), new PixelRect(128, 64, 72, 36)], m.Take());
        Assert.True(m.IsEmpty);

        m.AddAll();
        Assert.Equal([new PixelRect(0, 0, 200, 64), new PixelRect(0, 64, 200, 36)], m.Take());

        m.Add(new PixelRect(0, 0, 1, 1));
        m.EnsureSize(300, 100); // boyut değişti → temizlenir
        Assert.True(m.IsEmpty);
    }
}
