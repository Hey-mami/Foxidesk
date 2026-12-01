using System.Collections.Concurrent;
using System.Windows.Forms;
using FoxiDesk.Core.Platform;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;

namespace FoxiDesk.Windows.Clipboard;

/// <summary>
/// Pano metni (CF_UNICODETEXT) izleme ve yazma. Kendi STA iş parçacığında, yalnızca mesaj alan
/// gizli bir pencere (HWND_MESSAGE) ile <c>AddClipboardFormatListener</c> kullanır.
/// Döngü önleme: kendi yazdığımız değişikliğin sıra numarası (GetClipboardSequenceNumber) yok sayılır.
/// <see cref="TextChanged"/> bu iş parçacığından tetiklenir; arayüz tarafında marshal edilmelidir.
/// Gizlilik:
/// - Pano yalnızca <see cref="TextChanged"/>'e abone varken izlenir (host'ta: pano izinli oturum süresince).
///   Son abone ayrılınca dinleyici kaldırılır ve hatırlanan son metin silinir.
/// - Parola yöneticilerinin "izleme/geçmiş/bulut dışı tut" işaretleri dikkate alınır: pano
///   ExcludeClipboardContentFromMonitorProcessing içeriyorsa veya CanIncludeInClipboardHistory /
///   CanUploadToCloudClipboard değeri 0 ise içerik okunmaz ve karşı tarafa gönderilmez.
/// </summary>
public sealed class WinClipboard : IClipboard, IDisposable
{
    /// <summary>En fazla 1 MiB UTF-8 (protokol sınırı).</summary>
    public const int MaxBytes = 1024 * 1024;

    private const uint CfUnicodeText = 13;
    private const uint WmApp = 0x8000;
    private const uint WmSetText = WmApp + 1;
    private const uint WmShutdown = WmApp + 2;
    private const uint WmSyncListening = WmApp + 3;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly ConcurrentQueue<string> _pendingWrites = new();
    private volatile ListenerWindow? _window;
    private volatile bool _disposed;
    private volatile bool _threadEnded;  // pano iş parçacığı bitti (veya pencere oluşturulamadı)
    private uint _ownSequence;
    private string? _lastText;           // yalnızca pano iş parçacığında
    private bool _listening;             // yalnızca pano iş parçacığında
    private readonly object _subscribersGate = new();
    private Action<string>? _textChanged;
    private volatile bool _wantListening;
    private uint _fmtExclude, _fmtHistory, _fmtCloud; // kayıtlı biçimler (0 = kaydedilemedi)

    /// <summary>Yerel pano metni değişince tetiklenir. İlk abone izlemeyi başlatır, son abonenin ayrılması durdurur.</summary>
    public event Action<string>? TextChanged
    {
        add
        {
            lock (_subscribersGate)
            {
                _textChanged += value;
                SetListening(_textChanged != null);
            }
        }
        remove
        {
            lock (_subscribersGate)
            {
                _textChanged -= value;
                SetListening(_textChanged != null);
            }
        }
    }

    private void SetListening(bool on)
    {
        if (_wantListening == on) return;
        _wantListening = on;
        var w = _window;
        if (w != null && !_disposed) PInvoke.PostMessage((HWND)w.Handle, WmSyncListening, default, default);
        // Pencere henüz yoksa iş parçacığı açılışta SyncListening() ile durumu uygular.
    }

    public WinClipboard()
    {
        _thread = new Thread(ThreadMain) { IsBackground = true, Name = "Pano" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_disposed || _threadEnded || System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes) return;
        // Önce kuyruğa al: pencere henüz oluşmadıysa (yapıcı 5 sn'de dönmüş, iş parçacığı yük altında
        // geç kalmış olabilir) iş parçacığı açılışta kuyruğu kendisi işler; yazım sessizce kaybolmaz.
        _pendingWrites.Enqueue(text);
        var w = _window;
        if (w != null) PInvoke.PostMessage((HWND)w.Handle, WmSetText, default, default);
    }

    private void ThreadMain()
    {
        try
        {
            _fmtExclude = PInvoke.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            _fmtHistory = PInvoke.RegisterClipboardFormat("CanIncludeInClipboardHistory");
            _fmtCloud = PInvoke.RegisterClipboardFormat("CanUploadToCloudClipboard");
            _window = new ListenerWindow(this);
            SyncListening();
            ProcessWrites(); // pencere oluşmadan gelen SetText çağrıları (bkz. SetText)
            _ready.Set();
            Application.Run();
        }
        catch (Exception)
        {
            // Pencere oluşturulamadıysa pano senkronu devre dışı kalır; süreç çökmemeli.
        }
        finally
        {
            _ready.Set();
            var w = _window;
            _window = null;
            if (w != null && w.Handle != 0)
            {
                if (_listening) PInvoke.RemoveClipboardFormatListener((HWND)w.Handle);
                w.DestroyHandle();
            }
            _listening = false;
            _lastText = null;
            _threadEnded = true;
            _pendingWrites.Clear(); // işlenmeyecek metinler bellekte tutulmaz
        }
    }

    /// <summary>Pano iş parçacığında: dinleyiciyi istenen duruma getirir.</summary>
    private void SyncListening()
    {
        var w = _window;
        if (w == null) return;
        var want = _wantListening && !_disposed;
        if (want && !_listening)
        {
            _listening = PInvoke.AddClipboardFormatListener((HWND)w.Handle);
        }
        else if (!want && _listening)
        {
            PInvoke.RemoveClipboardFormatListener((HWND)w.Handle);
            _listening = false;
            _lastText = null; // oturum bitti: son pano içeriği bellekte tutulmaz
        }
    }

    private void OnClipboardUpdate()
    {
        var handler = _textChanged;
        if (!_listening || handler == null) return; // abone yoksa pano okunmaz
        if (PInvoke.GetClipboardSequenceNumber() == _ownSequence) return;
        var text = TryRead();
        if (text == null || text == _lastText) return;
        _lastText = text;
        try
        {
            handler(text);
        }
        catch (Exception)
        {
            // Abone hatası pano iş parçacığını düşürmemeli.
        }
    }

    private void ProcessWrites()
    {
        string? last = null;
        while (_pendingWrites.TryDequeue(out var t)) last = t; // yalnızca en sonuncusu önemli
        if (last == null) return;
        if (TryWrite(last))
        {
            _ownSequence = PInvoke.GetClipboardSequenceNumber();
            if (_listening) _lastText = last; // izleme yoksa içerik bellekte tutulmaz
        }
    }

    private unsafe string? TryRead()
    {
        if (!PInvoke.IsClipboardFormatAvailable(CfUnicodeText)) return null;
        // Parola yöneticisi vb. "izlenmesin" demişse açmadan çık.
        if (_fmtExclude != 0 && PInvoke.IsClipboardFormatAvailable(_fmtExclude)) return null;
        if (!OpenWithRetry()) return null;
        try
        {
            if (IsFlagZero(_fmtHistory) || IsFlagZero(_fmtCloud)) return null;
            var h = PInvoke.GetClipboardData(CfUnicodeText);
            if (h.IsNull) return null;
            var hg = (HGLOBAL)h.Value;
            var size = (long)(nuint)PInvoke.GlobalSize(hg);
            // UTF-16 baytı: UTF-8 sınırının en fazla 3 katı (ör. BMP karakterleri) kabul edilir, sonra kesin kontrol.
            if (size <= 0 || size > MaxBytes * 2L) return null;
            var p = (char*)PInvoke.GlobalLock(hg);
            if (p == null) return null;
            try
            {
                var maxChars = (int)(size / 2);
                var len = new ReadOnlySpan<char>(p, maxChars).IndexOf('\0');
                if (len < 0) len = maxChars;
                var text = new string(p, 0, len);
                return System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes ? null : text;
            }
            finally
            {
                PInvoke.GlobalUnlock(hg);
            }
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    /// <summary>
    /// Pano açıkken: kayıtlı biçim varsa ve DWORD değeri 0 ise true (CanIncludeInClipboardHistory /
    /// CanUploadToCloudClipboard = 0 → içerik hassas). Okunamazsa temkinli davranılır (true).
    /// </summary>
    private static unsafe bool IsFlagZero(uint format)
    {
        if (format == 0 || !PInvoke.IsClipboardFormatAvailable(format)) return false;
        var h = PInvoke.GetClipboardData(format);
        if (h.IsNull) return true;
        var hg = (HGLOBAL)h.Value;
        if ((nuint)PInvoke.GlobalSize(hg) < sizeof(uint)) return true;
        var p = (uint*)PInvoke.GlobalLock(hg);
        if (p == null) return true;
        try
        {
            return *p == 0;
        }
        finally
        {
            PInvoke.GlobalUnlock(hg);
        }
    }

    private unsafe bool TryWrite(string text)
    {
        if (!OpenWithRetry()) return false;
        try
        {
            if (!PInvoke.EmptyClipboard()) return false;
            var bytes = (nuint)((text.Length + 1) * sizeof(char));
            var hg = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, bytes);
            if (hg.IsNull) return false;
            var p = (char*)PInvoke.GlobalLock(hg);
            if (p == null)
            {
                PInvoke.GlobalFree(hg);
                return false;
            }
            text.AsSpan().CopyTo(new Span<char>(p, text.Length));
            p[text.Length] = '\0';
            PInvoke.GlobalUnlock(hg);
            if (PInvoke.SetClipboardData(CfUnicodeText, (HANDLE)hg.Value).IsNull)
            {
                PInvoke.GlobalFree(hg); // sahiplik aktarılmadı
                return false;
            }
            return true; // sahiplik sisteme geçti
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    private bool OpenWithRetry()
    {
        // Pano başka bir uygulama tarafından açık olabilir: kısa aralıklarla birkaç kez dene.
        for (var i = 0; i < 10; i++)
        {
            if (PInvoke.OpenClipboard((HWND)_window!.Handle)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var w = _window;
        if (w != null)
        {
            PInvoke.PostMessage((HWND)w.Handle, WmShutdown, default, default);
            if (!_thread.Join(TimeSpan.FromSeconds(2))) return; // iş parçacığı hâlâ olayı kullanıyor olabilir
        }
        _ready.Dispose();
    }

    private sealed class ListenerWindow : NativeWindow
    {
        private static readonly nint HwndMessage = -3;
        private readonly WinClipboard _owner;

        public ListenerWindow(WinClipboard owner)
        {
            _owner = owner;
            CreateHandle(new CreateParams { Parent = HwndMessage, Caption = string.Empty });
        }

        protected override void WndProc(ref Message m)
        {
            switch ((uint)m.Msg)
            {
                case PInvoke.WM_CLIPBOARDUPDATE:
                    _owner.OnClipboardUpdate();
                    return;
                case WmSetText:
                    _owner.ProcessWrites();
                    return;
                case WmSyncListening:
                    _owner.SyncListening();
                    return;
                case WmShutdown:
                    Application.ExitThread();
                    return;
            }
            base.WndProc(ref m);
        }
    }
}
