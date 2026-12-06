using System.Buffers.Binary;
using System.Collections.Concurrent;
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Tests.TestSupport;

/// <summary>
/// Sahte H.264 kodlayıcı (Faz 7 testleri). "Annex-B" çıktısı: başlangıç kodu + NAL türü (anahtar kare 0x65, P 0x41) +
/// u32 sıra no + u32 referans sıra no + u32 içerik özeti. <see cref="FakeVideoDecoder"/> P karenin referansını denetler.
/// </summary>
internal sealed class FakeVideoEncoder(VideoEncoderSettings s, FakeVideoFactory owner) : IVideoEncoder
{
    private uint _seq;
    private byte[]? _frame;
    public string Codec => VideoCodecs.H264;
    public bool IsHardware => owner.Hardware;
    public string Profile => "main";
    public int Width => s.Width;
    public int Height => s.Height;
    public int BitrateBps { get; private set; } = s.BitrateBps;
    public ConcurrentQueue<bool> Encoded { get; } = new();
    public bool Disposed { get; private set; }

    public void SetBitrate(int bitrateBps)
    {
        BitrateBps = bitrateBps;
        owner.BitrateChanges.Enqueue(bitrateBps);
    }

    public EncodedVideo? Encode(ReadOnlySpan<byte> bgra, int stride, bool forceKeyframe)
    {
        Stage(bgra, stride, null);
        return EncodeStaged(forceKeyframe);
    }

    /// <summary>
    /// S7 (P7): kendi kopyasına yalnızca verilen bölgeleri yazar, sonra kopyayı kaynakla karşılaştırır: host değişen
    /// bölgelerin hepsini vermediyse <see cref="FakeVideoFactory.StageMismatches"/> artar.
    /// </summary>
    public void Stage(ReadOnlySpan<byte> bgra, int stride, IReadOnlyList<PixelRect>? dirty)
    {
        int rowBytes = Width * 4;
        if (_frame is null || dirty is null)
        {
            _frame ??= new byte[rowBytes * Height];
            for (int y = 0; y < Height; y++)
                bgra.Slice(y * stride, rowBytes).CopyTo(_frame.AsSpan(y * rowBytes));
            Interlocked.Add(ref owner.StagedPixels, (long)Width * Height);
        }
        else
        {
            foreach (var r in dirty)
            {
                for (int y = r.Y; y < r.Y + r.Height; y++)
                    bgra.Slice(y * stride + r.X * 4, r.Width * 4).CopyTo(_frame.AsSpan(y * rowBytes + r.X * 4));
                Interlocked.Add(ref owner.StagedPixels, (long)r.Width * r.Height);
            }
            for (int y = 0; y < Height; y++)
            {
                if (!bgra.Slice(y * stride, rowBytes).SequenceEqual(_frame.AsSpan(y * rowBytes, rowBytes)))
                {
                    Interlocked.Increment(ref owner.StageMismatches);
                    break;
                }
            }
        }
        Interlocked.Increment(ref owner.StageCount);
    }

    public EncodedVideo? EncodeStaged(bool forceKeyframe)
    {
        if (_frame is null)
            throw new VideoCodecException("hazırlanmış kare yok");
        if (owner.ThrowOnEncodeAfter is int n && _seq >= n)
            throw new VideoCodecException("sahte kodlayıcı bozuldu");
        if (owner.EncodeDelay > TimeSpan.Zero)
            Thread.Sleep(owner.EncodeDelay); // yavaş kodlayıcı (ekran kilidi dışında olmalı)
        bool key = forceKeyframe || _seq == 0;
        uint seq = ++_seq;
        uint hash = 2166136261;
        for (int i = 0; i < _frame.Length; i += 97)
            hash = (hash ^ _frame[i]) * 16777619;
        var data = new byte[17 + owner.Padding];
        data[3] = 1;
        data[4] = key ? (byte)0x65 : (byte)0x41;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(5), seq);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(9), seq - 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(13), hash);
        owner.EncodedAt[seq] = System.Diagnostics.Stopwatch.GetTimestamp();
        Encoded.Enqueue(key);
        Interlocked.Increment(ref owner.EncodeCount);
        return new EncodedVideo(data, key);
    }

    public void Dispose()
    {
        Disposed = true;
        Interlocked.Increment(ref owner.Disposed);
    }
}

internal sealed class FakeVideoFactory : IVideoEncoderFactory
{
    public IReadOnlyList<string> Codecs { get; set; } = [VideoCodecs.H264];
    public bool ThrowOnCreate { get; set; }
    public int? ThrowOnEncodeAfter { get; set; }
    public bool Hardware { get; set; }
    /// <summary>Her kareye eklenecek dolgu baytı (bant genişliği benzetimi).</summary>
    public int Padding { get; set; }
    public ConcurrentQueue<VideoEncoderSettings> Created { get; } = new();
    public ConcurrentQueue<int> BitrateChanges { get; } = new();
    public FakeVideoEncoder? Last { get; private set; }
    /// <summary>Kodlama süresi benzetimi (EncodeStaged içinde).</summary>
    public TimeSpan EncodeDelay { get; set; }
    /// <summary>Sıra no → kodlandığı an (Stopwatch zaman damgası); gecikme ölçümü için.</summary>
    public ConcurrentDictionary<uint, long> EncodedAt { get; } = new();
    public int EncodeCount;
    public int StageCount;
    public int StageMismatches;
    public long StagedPixels;
    public int Disposed;

    public IVideoEncoder Create(string codec, VideoEncoderSettings settings)
    {
        if (ThrowOnCreate)
            throw new VideoCodecException("kodlayıcı yok (test)");
        Assert.Equal(VideoCodecs.H264, codec);
        Created.Enqueue(settings);
        return Last = new FakeVideoEncoder(settings, this);
    }
}

/// <summary>Sahte çözücü: P karenin referansı bir önceki çözülen kare değilse (zincir koptu) hata verir.</summary>
internal sealed class FakeVideoDecoder(int width, int height) : IVideoDecoder
{
    private uint _last;
    private bool _haveKey;
    public bool IsHardware => false;
    public int Decoded;
    /// <summary>Bir sonraki karede hata ver (bozuk veri benzetimi).</summary>
    public bool FailNext;

    public DecodedVideo? Decode(ReadOnlySpan<byte> annexB, bool keyframe)
    {
        if (annexB.Length < 17 || annexB[3] != 1)
            throw new VideoCodecException("bozuk");
        bool key = annexB[4] == 0x65;
        Assert.Equal(key, keyframe);
        uint seq = BinaryPrimitives.ReadUInt32BigEndian(annexB[5..]);
        uint reference = BinaryPrimitives.ReadUInt32BigEndian(annexB[9..]);
        if (FailNext)
        {
            FailNext = false;
            _haveKey = false;
            throw new VideoCodecException("çözme hatası (test)");
        }
        if (!key && (!_haveKey || reference != _last))
            throw new VideoCodecException("referans kare yok");
        _haveKey = true;
        _last = seq;
        Decoded++;
        return new DecodedVideo(width, height, width * 4, new byte[width * height * 4]);
    }

    public void Dispose() { }
}
