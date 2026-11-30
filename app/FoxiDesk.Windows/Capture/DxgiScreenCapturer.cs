using System.Runtime.Versioning;
using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.Com;

namespace FoxiDesk.Windows.Capture;

/// <summary>DXGI bu monitörü yakalayamıyor (desteklenmiyor, döndürülmüş ekran vb.). GDI'ye geçilmeli.</summary>
public sealed class DxgiUnsupportedException(string message) : Exception(message);

/// <summary>
/// DXGI Desktop Duplication ile ekran yakalama. Tüm adaptörler/çıkışlar taranır (hibrit GPU).
/// Tampon: sahip olunan tek BGRA dizisi; yalnızca değişen dikdörtgenler güncellenir.
/// İmleç görüntüye dahil değildir; ayrı <see cref="CursorState"/> olarak döner.
/// CursorState.X/Y: imlecin uç noktası (hotspot), seçili monitörün sol üst köşesine göre piksel.
/// </summary>
[SupportedOSPlatform("windows8.0")]
public sealed unsafe class DxgiScreenCapturer : IScreenCapturer
{
    private const int MaxCursorSide = 256;

    private readonly object _gate = new();
    private IReadOnlyList<MonitorEntry> _monitors;
    private int _selected;
    private bool _disposed;

    // COM nesneleri (yalnızca _gate altında kullanılır)
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private IDXGIOutputDuplication* _dupl;
    private ID3D11Texture2D* _staging;

    private int _width, _height;
    private byte[] _buffer = [];
    private bool _needFull = true;
    private int _consecutiveInitFailures;

    private byte[] _metadata = new byte[4096];
    private byte[] _shapeBuffer = new byte[64 * 64 * 4];

    // İmleç durumu
    private int _ptrX, _ptrY; // şeklin sol üst köşesi (DXGI)
    private bool _ptrVisible;
    private CursorShape? _shape;

    public DxgiScreenCapturer()
    {
        _monitors = MonitorEnumerator.Enumerate();
        _selected = PrimaryIndex(_monitors);
        // Açılışta bir kez dene: DXGI hiç çalışmıyorsa çağıran (fabrika) hemen GDI'ye geçebilsin.
        lock (_gate)
        {
            HRESULT hr;
            try
            {
                hr = TryInitialize();
            }
            catch
            {
                ReleaseDuplication();
                throw;
            }
            if (hr.Failed && hr != HRESULT.E_ACCESSDENIED && hr != HRESULT.DXGI_ERROR_SESSION_DISCONNECTED)
            {
                ReleaseDuplication();
                throw new DxgiUnsupportedException($"DXGI başlatılamadı (0x{hr.Value:X8}).");
            }
        }
    }

    public int SelectedMonitor
    {
        get { lock (_gate) { return _selected; } }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (_gate)
        {
            _monitors = MonitorEnumerator.Enumerate();
            return _monitors.Select(m => m.Info).ToArray();
        }
    }

    public void SelectMonitor(int index)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _monitors = MonitorEnumerator.Enumerate();
            if (index < 0 || index >= _monitors.Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (index == _selected && _dupl != null) { _needFull = true; return; }
            _selected = index;
            ReleaseDuplication();
            _needFull = true;
            _ptrVisible = false;
            _shape = null;
        }
    }

    public CapturedFrame? Capture(TimeSpan timeout)
    {
        var ms = (uint)Math.Clamp(timeout.TotalMilliseconds, 0, 5000);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_dupl == null)
            {
                HRESULT hr;
                try
                {
                    hr = TryInitialize();
                }
                catch
                {
                    ReleaseDuplication();
                    throw;
                }
                if (hr.Failed)
                {
                    ReleaseDuplication();
                    _consecutiveInitFailures++;
                    if (hr == HRESULT.DXGI_ERROR_UNSUPPORTED || _consecutiveInitFailures > 50)
                        throw new DxgiUnsupportedException($"DXGI çoğaltma oluşturulamadı (0x{hr.Value:X8}).");
                    // Güvenli masaüstü (UAC/kilit ekranı) veya geçici durum: biraz bekleyip tekrar dene.
                    Thread.Sleep((int)Math.Clamp(ms, 10, 250));
                    return null;
                }
                _consecutiveInitFailures = 0;
            }
            return AcquireFrame(ms);
        }
    }

    private CapturedFrame? AcquireFrame(uint timeoutMs)
    {
        DXGI_OUTDUPL_FRAME_INFO info;
        IDXGIResource* resource = null;
        var hr = _dupl->AcquireNextFrame(timeoutMs, &info, &resource);
        if (hr == HRESULT.DXGI_ERROR_WAIT_TIMEOUT)
            return null;
        if (hr.Failed)
        {
            // ACCESS_LOST: masaüstü/çözünürlük değişti, tam ekran uygulama vb. Çoğaltmayı yeniden oluştur.
            ReleaseDuplication();
            _needFull = true;
            return null;
        }

        ID3D11Texture2D* texture = null;
        try
        {
            var cursor = ProcessPointer(in info);
            var imageUpdated = info.LastPresentTime != 0 || info.AccumulatedFrames > 0;
            if (!imageUpdated && !_needFull)
            {
                return cursor == null ? null : new CapturedFrame
                {
                    Width = _width, Height = _height, Stride = _width * 4, Bgra = _buffer,
                    DirtyRects = [], FullFrame = false, Cursor = cursor,
                };
            }

            var iid = typeof(ID3D11Texture2D).GUID;
            if (((IUnknown*)resource)->QueryInterface(&iid, (void**)&texture).Failed || texture == null)
            {
                _needFull = true;
                return null;
            }

            D3D11_TEXTURE2D_DESC desc;
            texture->GetDesc(&desc);
            if (desc.Format != DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM)
                throw new DxgiUnsupportedException($"Beklenmeyen masaüstü biçimi: {desc.Format}.");
            EnsureStaging(in desc);

            var full = _needFull;
            List<PixelRect>? rects = null;
            if (!full)
            {
                rects = ReadDirtyRects(info.TotalMetadataBufferSize);
                if (rects == null) full = true;
            }

            _context->CopyResource((ID3D11Resource*)_staging, (ID3D11Resource*)texture);
            D3D11_MAPPED_SUBRESOURCE mapped;
            if (_context->Map((ID3D11Resource*)_staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped).Failed)
            {
                _needFull = true;
                return null;
            }
            try
            {
                var src = (byte*)mapped.pData;
                var pitch = (int)mapped.RowPitch;
                fixed (byte* dst = _buffer)
                {
                    var stride = _width * 4;
                    if (full)
                    {
                        for (var y = 0; y < _height; y++)
                            Buffer.MemoryCopy(src + (long)y * pitch, dst + (long)y * stride, stride, stride);
                    }
                    else
                    {
                        foreach (var r in rects!)
                        {
                            var bytes = r.Width * 4;
                            for (var y = r.Y; y < r.Bottom; y++)
                                Buffer.MemoryCopy(src + (long)y * pitch + r.X * 4, dst + (long)y * stride + r.X * 4, bytes, bytes);
                        }
                    }
                }
            }
            finally
            {
                _context->Unmap((ID3D11Resource*)_staging, 0);
            }

            _needFull = false;
            if (!full && rects!.Count == 0 && cursor == null)
                return null;

            // Tam karede (başlangıç, monitör değişimi, yeniden oluşturma) son imleç şeklini de yeniden gönder.
            if (full && cursor == null)
                cursor = CurrentCursor(includeShape: true);
            else if (full && cursor is { Shape: null })
                cursor = cursor with { Shape = _shape };

            return new CapturedFrame
            {
                Width = _width,
                Height = _height,
                Stride = _width * 4,
                Bgra = _buffer,
                DirtyRects = full ? [] : rects!,
                FullFrame = full,
                Cursor = cursor,
            };
        }
        finally
        {
            if (texture != null) texture->Release();
            if (resource != null) resource->Release();
            if (_dupl != null && _dupl->ReleaseFrame() == HRESULT.DXGI_ERROR_ACCESS_LOST)
            {
                ReleaseDuplication();
                _needFull = true;
            }
        }
    }

    /// <summary>Taşıma + kirli dikdörtgenleri okur (taşımaların hedefi kirli sayılır). Hata olursa null.</summary>
    private List<PixelRect>? ReadDirtyRects(uint totalSize)
    {
        var result = new List<PixelRect>();
        if (totalSize == 0) return result;
        if (_metadata.Length < totalSize) _metadata = new byte[totalSize];

        fixed (byte* p = _metadata)
        {
            uint required;
            if (_dupl->GetFrameMoveRects((uint)_metadata.Length, (DXGI_OUTDUPL_MOVE_RECT*)p, &required).Failed)
                return null;
            var moveCount = (int)(required / (uint)sizeof(DXGI_OUTDUPL_MOVE_RECT));
            var moves = (DXGI_OUTDUPL_MOVE_RECT*)p;
            for (var i = 0; i < moveCount; i++)
                AddClamped(result, moves[i].DestinationRect);

            if (_dupl->GetFrameDirtyRects((uint)_metadata.Length, (RECT*)p, &required).Failed)
                return null;
            var dirtyCount = (int)(required / (uint)sizeof(RECT));
            var dirty = (RECT*)p;
            for (var i = 0; i < dirtyCount; i++)
                AddClamped(result, dirty[i]);
        }
        return result;
    }

    private void AddClamped(List<PixelRect> list, RECT r)
    {
        var x0 = Math.Clamp(r.left, 0, _width);
        var y0 = Math.Clamp(r.top, 0, _height);
        var x1 = Math.Clamp(r.right, 0, _width);
        var y1 = Math.Clamp(r.bottom, 0, _height);
        if (x1 > x0 && y1 > y0) list.Add(new PixelRect(x0, y0, x1 - x0, y1 - y0));
    }

    private CursorState? ProcessPointer(in DXGI_OUTDUPL_FRAME_INFO info)
    {
        var changed = false;
        CursorShape? newShape = null;

        if (info.LastMouseUpdateTime != 0)
        {
            var visible = (bool)info.PointerPosition.Visible;
            if (visible != _ptrVisible) changed = true;
            _ptrVisible = visible;
            if (visible)
            {
                var pos = info.PointerPosition.Position;
                if (pos.X != _ptrX || pos.Y != _ptrY) changed = true;
                _ptrX = pos.X;
                _ptrY = pos.Y;
            }
        }

        if (info.PointerShapeBufferSize > 0)
        {
            newShape = ReadPointerShape(info.PointerShapeBufferSize);
            if (newShape != null)
            {
                _shape = newShape;
                changed = true;
            }
        }

        if (!changed) return null;
        var state = CurrentCursor(includeShape: false);
        return newShape != null ? state with { Shape = newShape } : state;
    }

    private CursorState CurrentCursor(bool includeShape)
    {
        var hotX = _shape?.HotX ?? 0;
        var hotY = _shape?.HotY ?? 0;
        return new CursorState(_ptrX + hotX, _ptrY + hotY, _ptrVisible, includeShape ? _shape : null);
    }

    private CursorShape? ReadPointerShape(uint size)
    {
        if (_shapeBuffer.Length < size) _shapeBuffer = new byte[size];
        DXGI_OUTDUPL_POINTER_SHAPE_INFO si;
        uint required;
        fixed (byte* p = _shapeBuffer)
        {
            if (_dupl->GetFramePointerShape((uint)_shapeBuffer.Length, p, &required, &si).Failed)
                return null;
        }
        return CursorConverter.FromDxgi(_shapeBuffer, (int)si.Type, (int)si.Width, (int)si.Height, (int)si.Pitch,
            si.HotSpot.X, si.HotSpot.Y, MaxCursorSide);
    }

    private void EnsureStaging(in D3D11_TEXTURE2D_DESC src)
    {
        if (_staging != null && _width == (int)src.Width && _height == (int)src.Height)
            return;

        if (_staging != null) { _staging->Release(); _staging = null; }
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = src.Width,
            Height = src.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = src.Format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
            MiscFlags = 0,
        };
        ID3D11Texture2D* staging;
        _device->CreateTexture2D(&desc, null, &staging); // başarısızsa istisna fırlatır
        _staging = staging;
        _width = (int)src.Width;
        _height = (int)src.Height;
        _buffer = new byte[checked(_width * _height * 4)];
        _needFull = true;
    }

    /// <summary>Seçili monitöre ait DXGI çıkışını bulur ve çoğaltmayı oluşturur.</summary>
    private HRESULT TryInitialize()
    {
        ReleaseDuplication();
        if (_selected < 0 || _selected >= _monitors.Count) _selected = PrimaryIndex(_monitors);
        if (_monitors.Count == 0) return HRESULT.DXGI_ERROR_NOT_FOUND;
        var target = _monitors[_selected].DeviceName;

        IDXGIFactory1* factory = null;
        IDXGIAdapter1* adapter = null;
        IDXGIOutput* output = null;
        IDXGIOutput1* output1 = null;
        try
        {
            var factoryIid = typeof(IDXGIFactory1).GUID;
            var hr = PInvoke.CreateDXGIFactory1(&factoryIid, (void**)&factory);
            if (hr.Failed) return hr;

            // Tüm adaptörler ve çıkışlar taranır; hedef monitörün aygıt adıyla eşleşen çıkış seçilir.
            var found = false;
            for (uint a = 0; !found; a++)
            {
                IDXGIAdapter1* ad;
                if (factory->EnumAdapters1(a, &ad).Failed) break; // DXGI_ERROR_NOT_FOUND = son
                for (uint o = 0; ; o++)
                {
                    IDXGIOutput* op;
                    if (((IDXGIAdapter*)ad)->EnumOutputs(o, &op).Failed) break;
                    var od = op->GetDesc();
                    if (od.AttachedToDesktop && string.Equals(od.DeviceName.ToString(), target, StringComparison.OrdinalIgnoreCase))
                    {
                        output = op;
                        adapter = ad;
                        found = true;
                        if (od.Rotation is not (DXGI_MODE_ROTATION.DXGI_MODE_ROTATION_IDENTITY or DXGI_MODE_ROTATION.DXGI_MODE_ROTATION_UNSPECIFIED))
                            throw new DxgiUnsupportedException("Döndürülmüş ekran DXGI ile desteklenmiyor.");
                        break;
                    }
                    op->Release();
                }
                if (!found) ad->Release();
            }
            if (!found) return HRESULT.DXGI_ERROR_NOT_FOUND;

            ID3D11Device* device;
            ID3D11DeviceContext* context;
            hr = PInvoke.D3D11CreateDevice((IDXGIAdapter*)adapter, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_UNKNOWN, default,
                0, null, 0, PInvoke.D3D11_SDK_VERSION, &device, null, &context);
            if (hr.Failed) return hr;
            _device = device;
            _context = context;

            var o1Iid = typeof(IDXGIOutput1).GUID;
            hr = ((IUnknown*)output)->QueryInterface(&o1Iid, (void**)&output1);
            if (hr.Failed) return HRESULT.DXGI_ERROR_UNSUPPORTED;

            IDXGIOutputDuplication* dupl;
            hr = output1->DuplicateOutput((IUnknown*)_device, &dupl);
            if (hr.Failed) return hr;
            _dupl = dupl;

            DXGI_OUTDUPL_DESC dd;
            _dupl->GetDesc(&dd);
            if (dd.Rotation is not (DXGI_MODE_ROTATION.DXGI_MODE_ROTATION_IDENTITY or DXGI_MODE_ROTATION.DXGI_MODE_ROTATION_UNSPECIFIED))
                throw new DxgiUnsupportedException("Döndürülmüş ekran DXGI ile desteklenmiyor.");

            _needFull = true;
            return (HRESULT)0;
        }
        finally
        {
            if (output1 != null) output1->Release();
            if (output != null) output->Release();
            if (adapter != null) adapter->Release();
            if (factory != null) factory->Release();
        }
    }

    private void ReleaseDuplication()
    {
        if (_staging != null) { _staging->Release(); _staging = null; }
        if (_dupl != null) { _dupl->Release(); _dupl = null; }
        if (_context != null) { _context->Release(); _context = null; }
        if (_device != null) { _device->Release(); _device = null; }
        _width = 0;
        _height = 0;
    }

    private static int PrimaryIndex(IReadOnlyList<MonitorEntry> monitors)
    {
        for (var i = 0; i < monitors.Count; i++)
            if (monitors[i].Info.Primary) return i;
        return 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseDuplication();
        }
    }
}
