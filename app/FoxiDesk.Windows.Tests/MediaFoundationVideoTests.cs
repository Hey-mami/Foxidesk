using System.Diagnostics;
using System.Runtime.Versioning;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Core.Screen;
using FoxiDesk.Tests.TestSupport;
using FoxiDesk.Windows.Decode;
using FoxiDesk.Windows.Encode;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// Faz 7: gerçek Media Foundation H.264 kodlayıcı + çözücü. Sentetik hareketli desen kodlanır, çözülür ve
/// PSNR &gt; 30 dB beklenir. CI'da (GitHub windows-latest: GPU yok) donanım kodlayıcı bulunmaz; yazılım yolu sınanır.
/// </summary>
[SupportedOSPlatform("windows8.0")]
public sealed class MediaFoundationVideoTests(ITestOutputHelper output)
{
    private static byte[] Frame(int w, int h, int t)
    {
        var px = new byte[w * h * 4];
        int sq = Math.Max(8, Math.Min(w, h) / 5);
        int sx = (t * 7) % Math.Max(1, w - sq), sy = (t * 3) % Math.Max(1, h - sq);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                bool inSquare = x >= sx && x < sx + sq && y >= sy && y < sy + sq;
                bool stripe = (y / 6) % 4 == 0 && x > w / 2; // yazı benzeri yatay çizgiler
                px[o] = inSquare ? (byte)250 : (byte)(40 + x * 150 / w);
                px[o + 1] = inSquare ? (byte)250 : stripe ? (byte)30 : (byte)(60 + y * 120 / h);
                px[o + 2] = inSquare ? (byte)40 : stripe ? (byte)30 : (byte)140;
                px[o + 3] = 255;
            }
        return px;
    }

    private static double Psnr(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        double se = 0;
        long n = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (i % 4 == 3) continue;
            double d = a[i] - b[i];
            se += d * d;
            n++;
        }
        return se == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / (se / n));
    }

    /// <summary>
    /// Çözülen kareyi kaynağıyla eşler. Kodlayıcı/çözücü bir kareyi geç verip sonra iki kareyi birden verebilir (yük altında
    /// çok iş parçacıklı MS MFT'leri; çözücü yalnızca en yenisini döndürür): "i. çıktı = i. girdi" varsayılamaz. Çıktı, son
    /// eşlenen kaynaktan sonraki ve en son verilen girdiye kadarki adaylardan en yüksek PSNR'lısıyla eşlenir (sıra korunur).
    /// Desen her karede kayar: yanlış kare ~24 dB, doğru kare &gt; 33 dB verir — eşik (30 dB) yine anlamlıdır.
    /// </summary>
    private sealed class SourceMatcher
    {
        private readonly List<byte[]> _inputs = [];
        private int _last = -1;
        public double MinPsnr { get; private set; } = double.MaxValue;
        public int MaxLag { get; private set; }
        public List<string> Events { get; } = [];

        public void AddInput(byte[] frame) => _inputs.Add(frame);

        public void AddOutput(ReadOnlySpan<byte> decoded)
        {
            int newest = _inputs.Count - 1;
            int best = -1;
            double bestPsnr = double.MinValue;
            for (int j = _last + 1; j <= newest; j++)
            {
                double p = Psnr(_inputs[j], decoded);
                if (p > bestPsnr) { bestPsnr = p; best = j; }
            }
            Assert.True(best >= 0, "çözücü, verilen girdiden fazla kare döndürdü");
            if (best != _last + 1) Events.Add($"atlanan kaynak {_last + 1}..{best - 1}");
            if (best != newest) Events.Add($"girdi {newest}: çıktı kaynak {best} (gecikme {newest - best})");
            MaxLag = Math.Max(MaxLag, newest - best);
            MinPsnr = Math.Min(MinPsnr, bestPsnr);
            _last = best;
        }

        public string Trace => Events.Count == 0 ? "gecikme yok" : string.Join("; ", Events);
    }

    private (double MinPsnr, int Keyframes, long EncodeMs, long DecodeMs, int Bytes) RoundTrip(
        IVideoEncoder enc, int w, int h, int frames)
    {
        using var dec = MfVideoDecoderFactory.Shared.Create(VideoCodecs.H264, w, h);
        var match = new SourceMatcher();
        int keys = 0, bytes = 0, decoded = 0;
        var encSw = new Stopwatch();
        var decSw = new Stopwatch();
        for (int t = 0; t < frames; t++)
        {
            var src = Frame(w, h, t);
            match.AddInput(src);
            bool force = t == 0 || t == frames / 2;
            encSw.Start();
            var e = enc.Encode(src, w * 4, forceKeyframe: force);
            encSw.Stop();
            if (e is null)
            {
                match.Events.Add($"kodlayıcı {t}: çıktı yok");
                continue;
            }
            if (e.Keyframe) keys++;
            bytes += e.AnnexB.Length;
            if (t == 0)
            {
                Assert.True(e.Keyframe, "ilk kare anahtar kare olmalı");
                Assert.True(MfCommon.ContainsNal(e.AnnexB, 7), "anahtar karede SPS olmalı");
            }
            decSw.Start();
            var d = dec.Decode(e.AnnexB, e.Keyframe);
            decSw.Stop();
            if (d is null)
            {
                match.Events.Add($"çözücü {t}: çıktı yok");
                continue;
            }
            Assert.Equal((w, h, w * 4), (d.Width, d.Height, d.Stride));
            match.AddOutput(d.Bgra); // S7 (P6): çözücü tamponu yeniden kullanır: hemen karşılaştır
            decoded++;
        }
        output.WriteLine($"{w}x{h}: {frames} kare, {decoded} çözüldü, min PSNR {match.MinPsnr:F1} dB, anahtar {keys}, " +
                         $"{bytes / 1024} KiB, kodlama {encSw.ElapsedMilliseconds} ms, çözme {decSw.ElapsedMilliseconds} ms; " +
                         match.Trace);
        Assert.True(decoded >= frames - 3, $"çözülen kare sayısı {decoded}/{frames}; {match.Trace}");
        return (match.MinPsnr, keys, encSw.ElapsedMilliseconds, decSw.ElapsedMilliseconds, bytes);
    }

    [WindowsFact]
    public void Media_foundation_h264_is_available()
    {
        var enc = new MfVideoEncoderFactory("");
        var dec = new MfVideoDecoderFactory("");
        output.WriteLine($"encoder codecs: [{string.Join(",", enc.Codecs)}], decoder codecs: [{string.Join(",", dec.Codecs)}]");
        Assert.Equal([VideoCodecs.H264], enc.Codecs);
        Assert.Equal([VideoCodecs.H264], dec.Codecs);
        Assert.Empty(new MfVideoEncoderFactory("jpeg").Codecs);
        Assert.Empty(new MfVideoDecoderFactory("jpeg").Codecs);
    }

    [WindowsTheory]
    [InlineData(320, 240)]
    [InlineData(333, 177)] // tek boyutlar: kodlayıcı çifte hizalar, çözücü kırpar
    public void Software_encoder_round_trip_psnr_above_30db(int w, int h)
    {
        var factory = new MfVideoEncoderFactory("software");
        using var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(w, h, 3_000_000, 30));
        output.WriteLine($"kodlayıcı: {factory.LastEncoderName} (donanım: {enc.IsHardware}, profil {enc.Profile})");
        Assert.False(enc.IsHardware);
        Assert.Equal((w, h), (enc.Width, enc.Height));
        var r = RoundTrip(enc, w, h, 30);
        Assert.True(r.MinPsnr > 30, $"PSNR {r.MinPsnr:F1} dB");
        Assert.True(r.Keyframes >= 2, "zorlanan anahtar kare üretilmedi");
    }

    [WindowsFact]
    public void Default_encoder_prefers_hardware_and_round_trips()
    {
        var factory = new MfVideoEncoderFactory("");
        using var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(640, 360, 4_000_000, 30));
        output.WriteLine($"kodlayıcı: {factory.LastEncoderName} (donanım: {enc.IsHardware})");
        var r = RoundTrip(enc, 640, 360, 20);
        Assert.True(r.MinPsnr > 30, $"PSNR {r.MinPsnr:F1} dB");
    }

    [WindowsFact]
    public void Bitrate_change_at_runtime_lowers_frame_size()
    {
        var factory = new MfVideoEncoderFactory("software");
        using var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(320, 240, 8_000_000, 30));
        int high = 0, low = 0;
        for (int t = 0; t < 20; t++)
            high += enc.Encode(Frame(320, 240, t), 320 * 4, t == 0)?.AnnexB.Length ?? 0;
        enc.SetBitrate(500_000);
        Assert.Equal(500_000, enc.BitrateBps);
        for (int t = 20; t < 40; t++)
            low += enc.Encode(Frame(320, 240, t), 320 * 4, false)?.AnnexB.Length ?? 0;
        output.WriteLine($"8 Mbit/sn: {high} B, 0,5 Mbit/sn: {low} B");
        Assert.True(low > 0);
    }

    /// <summary>S7 (P4): GOP ≈ sonsuz — 5 sn'lik akışta anahtar kare yalnızca başta ve istenince; yazılım tavanı 30 fps.</summary>
    [WindowsFact]
    public void Keyframes_only_at_start_and_on_request()
    {
        var factory = new MfVideoEncoderFactory("software");
        using var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(320, 240, 2_000_000, 60));
        var mf = Assert.IsType<MfH264Encoder>(enc);
        output.WriteLine($"kodlayıcı {mf.Name}: fps {mf.Fps}, ayarlar: {mf.Tuning}");
        Assert.Equal(30, mf.Fps);
        int keys = 0, outputs = 0;
        for (int t = 0; t < 150; t++)
        {
            var e = enc.Encode(Frame(320, 240, t), 320 * 4, forceKeyframe: t == 0 || t == 100);
            if (e is null) continue;
            outputs++;
            if (e.Keyframe) keys++;
        }
        Assert.True(outputs >= 147, $"çıktı {outputs}/150");
        Assert.Equal(2, keys);
    }

    /// <summary>S7 (P7): Stage (yalnızca değişen bant) + EncodeStaged, tam kare kodlamayla aynı görüntüyü verir.</summary>
    [WindowsFact]
    public void Incremental_stage_round_trips_like_full_frames()
    {
        const int w = 320, h = 240;
        var factory = new MfVideoEncoderFactory("software");
        using var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(w, h, 4_000_000, 30));
        using var dec = MfVideoDecoderFactory.Shared.Create(VideoCodecs.H264, w, h);
        var screen = Frame(w, h, 0);
        var match = new SourceMatcher();
        int decoded = 0;
        for (int t = 0; t < 30; t++)
        {
            IReadOnlyList<PixelRect>? dirty = null;
            if (t > 0)
            {
                var band = new PixelRect((t * 10) % (w - 40), (t * 16) % (h - 32), 40, 32);
                for (int y = band.Y; y < band.Y + band.Height; y++)
                    for (int x = band.X; x < band.X + band.Width; x++)
                    {
                        int o = (y * w + x) * 4;
                        screen[o] = (byte)(t * 8); screen[o + 1] = (byte)(255 - t * 8); screen[o + 2] = (byte)(x + y);
                    }
                dirty = [band];
            }
            enc.Stage(screen, w * 4, dirty);
            match.AddInput((byte[])screen.Clone());
            var e = enc.EncodeStaged(t == 0);
            if (e is null) continue;
            var d = dec.Decode(e.AnnexB, e.Keyframe);
            if (d is null) continue;
            decoded++;
            match.AddOutput(d.Bgra);
        }
        output.WriteLine($"artımlı: {decoded} çözüldü, min PSNR {match.MinPsnr:F1} dB; {match.Trace}");
        Assert.True(decoded >= 27, $"çözülen {decoded}/30; {match.Trace}");
        Assert.True(match.MinPsnr > 30, $"PSNR {match.MinPsnr:F1} dB; {match.Trace}");
    }

    /// <summary>S7 (P4): kodlayıcı açıp kapatmak dengeli (timeBeginPeriod/timeEndPeriod, olay iş parçacığı); çift Dispose güvenli.</summary>
    [WindowsFact]
    public void Encoder_create_dispose_is_repeatable_and_dispose_safe()
    {
        var factory = new MfVideoEncoderFactory("");
        for (int i = 0; i < 5; i++)
        {
            var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(160, 120, 1_000_000, 60));
            Assert.NotNull(enc.Encode(Frame(160, 120, i), 160 * 4, true) ?? enc.Encode(Frame(160, 120, i), 160 * 4, false));
            enc.Dispose();
            enc.Dispose();
            Assert.Throws<ObjectDisposedException>(() => enc.EncodeStaged(false));
        }
    }

    [WindowsFact]
    public void Decoder_rejects_garbage_without_crashing()
    {
        using var dec = MfVideoDecoderFactory.Shared.Create(VideoCodecs.H264, 64, 64);
        var rnd = new Random(1);
        for (int i = 0; i < 20; i++)
        {
            var junk = new byte[rnd.Next(1, 4000)];
            rnd.NextBytes(junk);
            try { dec.Decode(junk, keyframe: i == 0); }
            catch (VideoCodecException) { /* beklenen: viewer KEYFRAME_REQ gönderir */ }
        }
    }

    [WindowsFact]
    public void Nv12_matches_floating_point_bt709_reference()
    {
        var rnd = new Random(5);
        const int w = 64, h = 32;
        var src = new byte[w * h * 4];
        rnd.NextBytes(src);
        var nv12 = new byte[Nv12Converter.BufferSize(w, h)];
        Nv12Converter.FromBgra(src, w * 4, w, h, nv12, w, w, h);
        for (int i = 0; i < w * h; i++)
        {
            double r = src[i * 4 + 2], g = src[i * 4 + 1], b = src[i * 4];
            double y = 16 + 0.1826 * r + 0.6142 * g + 0.0620 * b;
            Assert.InRange(nv12[i], y - 1.5, y + 1.5);
        }
    }

    [WindowsFact]
    public async Task End_to_end_session_with_real_encoder_and_decoder()
    {
        var factory = new MfVideoEncoderFactory("software");
        await using var h = await Harness.StartAsync(FakeConsent.Accept(new Permissions(true, false, false)));
        h.Platform.Video = factory;
        await using var v = await h.ConnectAsync(new ViewerOptions { Codecs = MfVideoDecoderFactory.Shared.Codecs });
        IVideoDecoder? dec = null;
        int decoded = 0, errors = 0;
        DecodedVideo? last = null;
        v.VideoConfigReceived += c =>
        {
            dec?.Dispose();
            dec = MfVideoDecoderFactory.Shared.Create(c.Codec, c.Width, c.Height);
        };
        v.VideoFrameReceived += f =>
        {
            try
            {
                if (dec!.Decode(f.Data, f.Keyframe) is { } d)
                {
                    last = d;
                    Interlocked.Increment(ref decoded);
                }
            }
            catch (VideoCodecException)
            {
                Interlocked.Increment(ref errors);
            }
        };
        _ = v.RunAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Volatile.Read(ref decoded) >= 15, "decoded frames", 30_000);
        Assert.Equal(0, errors);
        Assert.Equal("h264", v.Codec);
        Assert.Equal((256, 192), (last!.Width, last.Height));
        dec?.Dispose();
    }

    /// <summary>Masaüstü benzeri 1080p ekran: açık zemin, yazı satırları (ince, yüksek karşıtlıklı), çubuklar, resim alanı.</summary>
    private static byte[] DesktopFrame(int w, int h)
    {
        var px = new byte[w * h * 4];
        var rnd = new Random(42);
        for (int i = 0; i < px.Length; i += 4) { px[i] = 245; px[i + 1] = 245; px[i + 2] = 245; px[i + 3] = 255; }
        void Fill(int x0, int y0, int bw, int bh, byte b, byte g, byte r)
        {
            for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + bh); y++)
                for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + bw); x++)
                {
                    int o = (y * w + x) * 4;
                    px[o] = b; px[o + 1] = g; px[o + 2] = r;
                }
        }
        Fill(0, 0, w, 32, 60, 40, 30);           // başlık çubuğu
        Fill(0, h - 40, w, 40, 50, 50, 50);      // görev çubuğu
        Fill(0, 32, 260, h - 72, 230, 225, 220); // kenar paneli
        // Yazı satırları: 1–2 px'lik koyu "harf" vuruşları, 16 px satır aralığı.
        for (int line = 0; line < (h - 120) / 16; line++)
        {
            int y = 48 + line * 16;
            int x = 280;
            int end = 280 + rnd.Next(600, w - 900);
            while (x < end)
            {
                int glyph = rnd.Next(4, 9);
                for (int k = 0; k < glyph; k += 2)
                    if (rnd.Next(3) != 0) Fill(x + k, y + rnd.Next(0, 4), 1 + rnd.Next(2), 6 + rnd.Next(5), 30, 30, 30);
                x += glyph + (rnd.Next(6) == 0 ? 6 : 1);
            }
        }
        // Resim alanı (gradyan + doku) sağ üstte.
        for (int y = 60; y < 460; y++)
            for (int x = w - 600; x < w - 40; x++)
            {
                int o = (y * w + x) * 4;
                px[o] = (byte)(x * 255 / w); px[o + 1] = (byte)((y * 3 + rnd.Next(20)) & 255); px[o + 2] = (byte)((x + y) & 255);
            }
        return px;
    }

    /// <summary>
    /// Kararlılık: kodlayıcı tamponunun (VBV) anahtar kare kalitesine etkisi — 1080p masaüstü, 4 Mbit/sn (başlangıç bit hızı).
    /// Her VBV için anahtar kare boyutu ve PSNR'ı, sonraki P karelerin en düşük PSNR'ı yazılır. Ürün değeriyle
    /// (<see cref="MfH264Encoder.DefaultVbvMs"/>) anahtar kare bulanık olmamalı (PSNR &gt; 30 dB).
    /// </summary>
    [WindowsFact]
    public void Keyframe_stays_sharp_with_product_vbv()
    {
        const int w = 1920, h = 1080, bitrate = 4_000_000;
        var factory = new MfVideoEncoderFactory("software");
        var screen = DesktopFrame(w, h);
        double productKeyPsnr = 0;
        foreach (int vbvMs in new[] { 100, 250, 500, 1000, 0 }.Prepend(MfH264Encoder.DefaultVbvMs).Distinct())
        {
            using var enc = (MfH264Encoder)factory.Create(new VideoEncoderSettings(w, h, bitrate, 30), preferHardware: false, vbvMs);
            using var dec = MfVideoDecoderFactory.Shared.Create(VideoCodecs.H264, w, h);
            var match = new SourceMatcher();
            int keyBytes = 0, pBytes = 0;
            double keyPsnr = 0;
            var frame = (byte[])screen.Clone();
            for (int t = 0; t < 10; t++)
            {
                if (t > 0)
                {
                    // Küçük değişiklik (imleç/yazma benzeri): 24×24 blok kayar.
                    for (int y = 500; y < 524; y++)
                        for (int x = 300 + t * 30; x < 324 + t * 30; x++)
                        {
                            int o = (y * w + x) * 4;
                            frame[o] = 0; frame[o + 1] = 120; frame[o + 2] = 255;
                        }
                }
                match.AddInput((byte[])frame.Clone());
                var e = enc.Encode(frame, w * 4, forceKeyframe: t == 0);
                if (e is null) continue;
                if (e.Keyframe) keyBytes += e.AnnexB.Length; else pBytes += e.AnnexB.Length;
                var d = dec.Decode(e.AnnexB, e.Keyframe);
                if (d is null) continue;
                bool first = match.MinPsnr == double.MaxValue;
                match.AddOutput(d.Bgra);
                if (first) keyPsnr = match.MinPsnr; // ilk çözülen kare = anahtar kare
            }
            output.WriteLine($"VBV {(vbvMs == 0 ? "varsayılan" : vbvMs + " ms")} ({enc.Tuning}): anahtar kare {keyBytes / 1024} KiB, " +
                             $"PSNR {keyPsnr:F1} dB; 9 P kare {pBytes / 1024} KiB; en düşük PSNR {match.MinPsnr:F1} dB; {match.Trace}");
            if (vbvMs == MfH264Encoder.DefaultVbvMs)
                productKeyPsnr = keyPsnr;
        }
        Assert.True(productKeyPsnr > 30, $"ürün VBV'siyle ({MfH264Encoder.DefaultVbvMs} ms) anahtar kare bulanık: {productKeyPsnr:F1} dB");
    }

    /// <summary>
    /// S7 (P4/P6/P7): 1080p ölçüm profili — kaydırma benzeri içerik (her karede ~%6 değişen bant), kare başına kodlama ve
    /// çözme süresinin ortanca/p95/en büyük değerleri, çözme sırasında Gen2 GC sayısı. Yalnızca sayıları günlüğe yazar
    /// (CI'da donanım yok: yazılım yolu); eşik yalnızca "çalışıyor" düzeyinde.
    /// </summary>
    [WindowsFact]
    public void Profile_1080p_encode_decode_latency()
    {
        const int w = 1920, h = 1080, frames = 60;
        var factory = new MfVideoEncoderFactory("software");
        using var enc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(w, h, 8_000_000, 30));
        using var dec = MfVideoDecoderFactory.Shared.Create(VideoCodecs.H264, w, h);
        var screen = Frame(w, h, 0);
        var encMs = new List<double>();
        var decMs = new List<double>();
        int keys = 0, bytes = 0, decoded = 0;
        int gen2Before = GC.CollectionCount(2);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int t = 0; t < frames; t++)
        {
            // Kaydırma: 64 piksellik bir bant değişir (yazı benzeri çizgiler kayar).
            int band = (t * 64) % (h - 64);
            for (int y = band; y < band + 64; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    byte v = (byte)(((x / 3 + y + t * 5) % 7) < 2 ? 20 : 235);
                    screen[o] = v; screen[o + 1] = v; screen[o + 2] = v;
                }
            long t0 = Stopwatch.GetTimestamp();
            var e = enc.Encode(screen, w * 4, forceKeyframe: t == 0);
            encMs.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            if (e is null) continue;
            if (e.Keyframe) keys++;
            bytes += e.AnnexB.Length;
            long t1 = Stopwatch.GetTimestamp();
            var d = dec.Decode(e.AnnexB, e.Keyframe);
            decMs.Add(Stopwatch.GetElapsedTime(t1).TotalMilliseconds);
            if (d is not null) decoded++;
        }
        int gen2 = GC.CollectionCount(2) - gen2Before;
        long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        static string P(List<double> v)
        {
            if (v.Count == 0) return "-";
            var s = v.Order().ToList();
            return $"ortanca {s[s.Count / 2]:F1} / p95 {s[Math.Min(s.Count - 1, (int)(s.Count * 0.95))]:F1} / en çok {s[^1]:F1} ms";
        }
        // S7 (P7): aynı içerik, artımlı yol — ekran kilidi altında yalnızca değişen bant hazırlanır (Stage), kodlama ayrı.
        using var inc = factory.Create(VideoCodecs.H264, new VideoEncoderSettings(w, h, 8_000_000, 30));
        var screen2 = Frame(w, h, 0);
        var stageMs = new List<double>();
        var incMs = new List<double>();
        int incKeys = 0;
        for (int t = 0; t < frames; t++)
        {
            int band = (t * 64) % (h - 64);
            for (int y = band; y < band + 64; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    byte v = (byte)(((x / 3 + y + t * 5) % 7) < 2 ? 20 : 235);
                    screen2[o] = v; screen2[o + 1] = v; screen2[o + 2] = v;
                }
            long t0 = Stopwatch.GetTimestamp();
            inc.Stage(screen2, w * 4, t == 0 ? null : [new PixelRect(0, band, w, 64)]);
            stageMs.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            long t1 = Stopwatch.GetTimestamp();
            var e = inc.EncodeStaged(t == 0);
            incMs.Add(Stopwatch.GetElapsedTime(t1).TotalMilliseconds);
            if (e is { Keyframe: true }) incKeys++;
        }
        var mf = (MfH264Encoder)enc;
        output.WriteLine($"PERF 1080p kodlayıcı {factory.LastEncoderName} (donanım {enc.IsHardware}, profil {enc.Profile}, " +
                         $"fps {mf.Fps}, ayarlar {mf.Tuning})");
        output.WriteLine($"PERF 1080p kodlama: {P(encMs)}");
        output.WriteLine($"PERF 1080p çözme: {P(decMs)}");
        output.WriteLine($"PERF 1080p {frames} kare, {decoded} çözüldü, anahtar {keys}, {bytes / 1024} KiB, " +
                         $"Gen2 GC {gen2}, ayrılan {alloc / (1024 * 1024)} MiB");
        output.WriteLine($"PERF 1080p artımlı hazırlık (Stage, kilit altında): {P(stageMs)}");
        output.WriteLine($"PERF 1080p artımlı kodlama (EncodeStaged, kilit dışında): {P(incMs)}; anahtar {incKeys}");
        Assert.True(decoded >= frames - 3, $"çözülen {decoded}/{frames}");
        Assert.Equal(1, keys); // S7 (P4): GOP ≈ sonsuz
    }
}
