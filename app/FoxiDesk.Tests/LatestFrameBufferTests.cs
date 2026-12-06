using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;

namespace FoxiDesk.Tests;

/// <summary>S7 (P6): viewer'ın "yalnızca en son kare" posta kutusu — bölge birikimi, boyut değişimi, sızıntı yok.</summary>
public sealed class LatestFrameBufferTests
{
    private const int W = 128, H = 100; // 2×2 karo (sağ/alt kısmi)

    private static byte[] Solid(int w, int h, byte v)
    {
        var b = new byte[w * h * 4];
        Array.Fill(b, v);
        return b;
    }

    private sealed class Sink
    {
        public byte[] Screen = [];
        public int W, H, Calls;
        public List<PixelRect> Rects = [];
        public bool Resized;

        public void Apply(byte[] bgra, int w, int h, int stride, IReadOnlyList<PixelRect> rects, bool resized)
        {
            Calls++;
            if (w != W || h != H)
            {
                Screen = new byte[w * h * 4];
                (W, H) = (w, h);
            }
            Rects = [.. rects];
            Resized = resized;
            foreach (var r in rects)
                for (int y = r.Y; y < r.Bottom; y++)
                    bgra.AsSpan(y * stride + r.X * 4, r.Width * 4).CopyTo(Screen.AsSpan(y * w * 4 + r.X * 4));
        }
    }

    [Fact]
    public void Undrawn_frames_are_merged_and_only_the_latest_pixels_are_drawn()
    {
        var box = new LatestFrameBuffer();
        var sink = new Sink();
        Assert.True(box.Publish(W, H, W * 4, Solid(W, H, 1), [new PixelRect(0, 0, W, H)], out bool rep1));
        Assert.False(rep1);
        Assert.True(box.Drain(sink.Apply, out _, out int n1));
        Assert.Equal(1, n1);
        Assert.True(sink.Resized);

        // UI meşgulken üç kare: 2 sol üst karoyu, 3 sağ alt karoyu, 4 yine sol üst karoyu değiştirir.
        Assert.True(box.Publish(W, H, W * 4, Solid(W, H, 2), [new PixelRect(0, 0, 64, 64)], out bool rep2));
        Assert.False(rep2);
        Assert.False(box.Publish(W, H, W * 4, Solid(W, H, 3), [new PixelRect(64, 64, 64, 36)], out bool rep3));
        Assert.True(rep3); // 2 çizilmeden yerini 3 aldı
        Assert.False(box.Publish(W, H, W * 4, Solid(W, H, 4), [new PixelRect(0, 0, 64, 64)], out _));
        Assert.True(box.Drain(sink.Apply, out _, out int n2));
        Assert.Equal(3, n2);
        Assert.False(sink.Resized);
        Assert.Equal([new PixelRect(0, 0, 64, 64), new PixelRect(64, 64, 64, 36)], sink.Rects);
        Assert.Equal(4, sink.Screen[0]);                         // en yeni (4)
        Assert.Equal(3, sink.Screen[(99 * W + 127) * 4]);        // 3'ün bölgesi kaybolmadı (en yeni hâli)
        Assert.Equal(1, sink.Screen[(0 * W + 100) * 4]);         // değişmeyen karo: dokunulmadı

        Assert.False(box.Drain(sink.Apply, out _, out _));       // yeni kare yok
        Assert.True(box.Publish(W, H, W * 4, Solid(W, H, 5), [], out _)); // çizim yeniden planlanır
    }

    [Fact]
    public void Size_change_allocates_a_clean_buffer_and_marks_everything_dirty()
    {
        var box = new LatestFrameBuffer();
        var sink = new Sink();
        box.Publish(W, H, W * 4, Solid(W, H, 0xFF), [new PixelRect(0, 0, W, H)], out _);
        box.Drain(sink.Apply, out _, out _);
        // Yeni boyut, yalnızca sol üst karo gönderildi: geri kalanı eski akışın verisi değil, siyah olmalı.
        box.Publish(64, 128, 64 * 4, Solid(64, 128, 7), [new PixelRect(0, 0, 64, 64)], out _);
        Assert.True(box.Drain(sink.Apply, out _, out _));
        Assert.True(sink.Resized);
        Assert.Equal((64, 128), box.Size);
        Assert.Equal([new PixelRect(0, 0, 64, 64), new PixelRect(0, 64, 64, 64)], sink.Rects);
        Assert.Equal(7, sink.Screen[0]);
        Assert.All(sink.Screen.AsSpan(64 * 64 * 4).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Rects_are_clipped_and_bad_input_is_rejected()
    {
        var box = new LatestFrameBuffer();
        var sink = new Sink();
        box.Publish(W, H, W * 4, Solid(W, H, 9), [new PixelRect(-10, -10, 20, 20), new PixelRect(120, 90, 50, 50), new PixelRect(500, 0, 5, 5)], out _);
        box.Drain(sink.Apply, out _, out _);
        Assert.Equal(9, sink.Screen[0]);
        Assert.Equal(9, sink.Screen[(99 * W + 127) * 4]);
        Assert.Throws<ArgumentException>(() => box.Publish(W, H, W * 4, new byte[10], [], out _));
        Assert.Throws<ArgumentException>(() => box.Publish(W, H, W * 2, Solid(W, H, 1), [], out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => box.Publish(0, H, W * 4, Solid(W, H, 1), [], out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => box.Publish(LatestFrameBuffer.MaxSide + 1, 1, (LatestFrameBuffer.MaxSide + 1) * 4, [], [], out _));
    }

    [Fact]
    public void Failed_apply_keeps_frame_pending_and_redraws_everything()
    {
        var box = new LatestFrameBuffer();
        var sink = new Sink();
        box.Publish(W, H, W * 4, Solid(W, H, 3), [new PixelRect(0, 0, 64, 64)], out _);
        Assert.Throws<InvalidOperationException>(() =>
            box.Drain((_, _, _, _, _, _) => throw new InvalidOperationException(), out _, out _));
        Assert.True(box.Drain(sink.Apply, out _, out _));
        Assert.Equal(W * H, sink.Rects.Sum(r => r.Width * r.Height)); // tamamı yeniden çizilir
        Assert.True(sink.Resized);
        box.CancelSchedule();
        Assert.True(box.Publish(W, H, W * 4, Solid(W, H, 3), [], out _));
        box.CancelSchedule();
        Assert.True(box.Publish(W, H, W * 4, Solid(W, H, 3), [], out _)); // iptal sonrası yeniden planlanır
    }

    [Fact]
    public async Task Concurrent_publisher_and_drawer_end_with_the_latest_frame()
    {
        var box = new LatestFrameBuffer();
        var sink = new Sink();
        using var wake = new SemaphoreSlim(0);
        int frames = 300, shown = 0;
        var src = new byte[W * H * 4];
        var drawer = Task.Run(async () =>
        {
            while (true)
            {
                await wake.WaitAsync();
                if (box.Drain(sink.Apply, out _, out int n)) shown += n;
                if (Volatile.Read(ref shown) >= frames) return;
            }
        });
        for (int i = 1; i <= frames; i++)
        {
            byte v = (byte)i;
            Array.Fill(src, v);
            int tx = i % 2, ty = (i / 2) % 2;
            if (box.Publish(W, H, W * 4, src, [new PixelRect(tx * 64, ty * 64, 64, Math.Min(64, H - ty * 64))], out _))
                wake.Release();
        }
        await drawer.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(frames, shown);
        // Her karo kendisini son değiştiren karenin değerini taşır.
        var last = new int[4];
        for (int i = 1; i <= frames; i++)
            last[(i / 2) % 2 * 2 + i % 2] = i;
        for (int t = 0; t < 4; t++)
        {
            int x = t % 2 * 64, y = t / 2 * 64;
            Assert.Equal((byte)last[t], sink.Screen[(y * W + x) * 4]);
        }
    }
}
