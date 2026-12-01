using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FoxiDesk.Windows.Clipboard;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;
using Control = System.Windows.Forms.Control;
using FormsApplication = System.Windows.Forms.Application;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// Sistem panosu süreç (hatta oturum) genelinde paylaşılan tek bir kaynaktır. Bu koleksiyondaki testler
/// birbirleriyle ve diğer koleksiyonlarla paralel koşmaz (xUnit paralel olmayan koleksiyonları en sona bırakır).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SystemClipboardGroup
{
    public const string Name = "Sistem panosu (paylaşılan kaynak)";
}

/// <summary>
/// WinClipboard gidiş-dönüş: kendi yazdığımız metin panoda görünür ama <see cref="WinClipboard.TextChanged"/>
/// tetiklenmez (döngü önleme); başka uygulamanın yazdığı metin için tetiklenir.
/// Runner'da kullanılabilir bir pano yoksa test anlamlı mesajla atlanır (geçer).
///
/// Kararlılık (S3-10): "başka uygulama" rolünü OLE/WinForms panosu yerine kendi mesaj döngüsü olan
/// bir STA iş parçacığındaki ham Win32 çağrıları oynar. OpenClipboard çekişmesi süre sınırlı yeniden
/// denemeyle aşılır; bekleme yerine koşul/olay beklenir; her adımın üst sınırı vardır ve aşılırsa
/// panoyu tutan pencerenin süreci teşhis için yazılır.
/// </summary>
[Collection(SystemClipboardGroup.Name)]
public sealed class WinClipboardTests(ITestOutputHelper output)
{
    /// <summary>
    /// Tek bir pano adımının üst sınırı. Normalde milisaniyeler sürer; sınır yalnızca takılmayı yakalar.
    /// Paylaşılan Windows runner'ında (3 test süreci aynı anda) soğuk başlangıç + çekişme payı bırakır.
    /// </summary>
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    /// <summary>OpenClipboard başka bir süreç tarafından açık tutuluyorsa en fazla bu kadar yeniden denenir.</summary>
    private static readonly TimeSpan OpenBudget = TimeSpan.FromSeconds(10);

    [WindowsFact]
    public async Task SetText_round_trips_and_only_external_changes_raise_TextChanged()
    {
        var total = Stopwatch.StartNew();
        using var external = new ExternalApp();
        if (!external.Started)
        {
            output.WriteLine("ATLANDI: test penceresi oluşturulamadı (etkileşimli masaüstü yok?).");
            return;
        }

        // 0) Ön yoklama: pano bu ortamda kullanılabilir mi? (Geliştirici makinesinde eski içeriği sakla.)
        string? original = null;
        string? probeError;
        try
        {
            probeError = await Step("yoklama", external.Run(hwnd =>
            {
                original = Raw.ReadText(hwnd);
                string probe = "foxidesk-probe-" + Guid.NewGuid().ToString("N");
                if (!Raw.WriteText(hwnd, probe)) return "yazılamadı: " + Raw.Describe();
                return Raw.ReadText(hwnd) == probe ? null : "yazılan metin geri okunamadı";
            }));
        }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException)
        {
            // OpenClipboard alınamadı ya da panonun sahibi olan başka bir süreç yanıt vermiyor (EmptyClipboard/GetClipboardData ona
            // eşzamanlı mesaj gönderir): ortam sorunu, bizim kodumuz henüz devrede değil.
            probeError = e.Message;
        }
        if (probeError is not null)
        {
            output.WriteLine("ATLANDI: bu ortamda pano kullanılamıyor (etkileşimli masaüstü yok?): " + probeError);
            return;
        }

        try
        {
            var events = new ConcurrentQueue<string>();
            string external1 = "foxidesk-external-" + Guid.NewGuid().ToString("N");
            var externalSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var clip = new WinClipboard();
            clip.TextChanged += t =>
            {
                events.Enqueue(t);
                if (t == external1) externalSeen.TrySetResult();
            };

            // 1) Kendi yazdığımız metin panoda görünmeli.
            string ours = "foxidesk-ours-" + Guid.NewGuid().ToString("N") + " ğüşİöç";
            clip.SetText(ours);
            string? seen = null;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < StepTimeout)
            {
                seen = await Step("okuma", external.Run(Raw.ReadText));
                if (seen == ours) break;
                await Task.Delay(20);
            }
            Assert.True(seen == ours, $"WinClipboard.SetText panoya yazmadı ({StepTimeout.TotalSeconds:0} sn). Okunan: '{seen}'. {Raw.Describe()}");
            output.WriteLine($"kendi yazımımız {sw.ElapsedMilliseconds} ms'de göründü");

            // 2) Dış değişiklik: TextChanged bu metinle tetiklenmeli.
            bool wrote = await Step("dış yazım", external.Run(hwnd => Raw.WriteText(hwnd, external1)));
            Assert.True(wrote, "Dış pano yazımı başarısız: " + Raw.Describe());
            sw.Restart();
            var done = await Task.WhenAny(externalSeen.Task, Task.Delay(StepTimeout));
            Assert.True(done == externalSeen.Task,
                $"Başka uygulamanın pano değişikliği için TextChanged tetiklenmeli ({StepTimeout.TotalSeconds:0} sn). Olaylar: [{string.Join(", ", events)}]");
            output.WriteLine($"dış değişiklik olayı {sw.ElapsedMilliseconds} ms'de geldi");

            // 3) Döngü önleme. WM_CLIPBOARDUPDATE iletileri pano iş parçacığında sırayla işlenir: kendi
            //    yazımımızın bildirimi dış yazımınkinden önce kuyruğa girdi. Dış olay geldiyse kendi
            //    yazımımızın bildirimi çoktan işlenmiştir; ayrıca beklemeye (Task.Delay) gerek yok.
            Assert.False(events.Contains(ours), "Kendi SetText'imiz TextChanged tetiklememeli (pano döngüsü oluşur).");
            output.WriteLine($"TextChanged olayları: {events.Count}; toplam {total.ElapsedMilliseconds} ms");
        }
        finally
        {
            // Geliştirici makinesinde panoyu eski hâline getir (en iyi çaba, süre sınırlı).
            try
            {
                await Step("geri yükleme", external.Run(hwnd =>
                    original is not null ? Raw.WriteText(hwnd, original) : Raw.Clear(hwnd)));
            }
            catch (TimeoutException e) { output.WriteLine("Pano geri yüklenemedi: " + e.Message); }
        }
    }

    /// <summary>Bir pano adımını süre sınırıyla bekler; aşılırsa panoyu kimin tuttuğunu yazar.</summary>
    private async Task<T> Step<T>(string name, Task<T> task)
    {
        var sw = Stopwatch.StartNew();
        if (await Task.WhenAny(task, Task.Delay(StepTimeout)) != task)
            throw new TimeoutException($"Pano adımı '{name}' {StepTimeout.TotalSeconds:0} sn'de bitmedi. {Raw.Describe()}");
        if (sw.ElapsedMilliseconds > 1000) output.WriteLine($"yavaş adım '{name}': {sw.ElapsedMilliseconds} ms");
        return await task;
    }

    /// <summary>
    /// "Başka uygulama": kendi STA iş parçacığı, gizli penceresi ve mesaj döngüsü olan bir pano kullanıcısı.
    /// Mesaj döngüsü önemlidir: panonun sahibi olduğumuz sürece diğer süreçlerin EmptyClipboard çağrısı
    /// penceremize eşzamanlı WM_DESTROYCLIPBOARD gönderir; yanıt vermeyen sahip onları kilitler.
    /// </summary>
    private sealed class ExternalApp : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new();
        private Control? _control;
        private nint _hwnd;

        public ExternalApp()
        {
            _thread = new Thread(() =>
            {
                try
                {
                    _control = new Control();
                    _hwnd = _control.Handle; // pencereyi bu iş parçacığında oluşturur
                }
                catch (Exception)
                {
                    _control = null;
                }
                finally
                {
                    _ready.Set();
                }
                if (_control is not null) FormsApplication.Run();
            })
            { IsBackground = true, Name = "Test: dış pano uygulaması" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Started = _ready.Wait(StepTimeout) && _control is not null;
        }

        public bool Started { get; }

        public Task<T> Run<T>(Func<nint, T> f)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _control!.BeginInvoke(() =>
            {
                try { tcs.SetResult(f(_hwnd)); }
                catch (Exception e) { tcs.SetException(e); }
            });
            return tcs.Task;
        }

        public void Dispose()
        {
            if (_control is not null)
            {
                try { _control.BeginInvoke(() => { _control.Dispose(); FormsApplication.ExitThread(); }); }
                catch (InvalidOperationException) { }
                _thread.Join(StepTimeout); // arka plan iş parçacığı: takılırsa süreci tutmaz
            }
            _ready.Dispose();
        }
    }

    /// <summary>Ham Win32 pano işlemleri (OLE yok). Çağıran iş parçacığı penceresinin sahibidir.</summary>
    private static unsafe class Raw
    {
        private const uint CfUnicodeText = 13;

        private static bool Open(nint hwnd)
        {
            var sw = Stopwatch.StartNew();
            do
            {
                if (PInvoke.OpenClipboard((HWND)hwnd)) return true;
                Thread.Sleep(10);
            } while (sw.Elapsed < OpenBudget);
            return false;
        }

        public static string? ReadText(nint hwnd)
        {
            if (!Open(hwnd)) throw new InvalidOperationException("OpenClipboard alınamadı (okuma). " + Describe());
            try
            {
                if (!PInvoke.IsClipboardFormatAvailable(CfUnicodeText)) return null;
                var h = PInvoke.GetClipboardData(CfUnicodeText);
                if (h.IsNull) return null;
                var hg = (HGLOBAL)h.Value;
                var p = (char*)PInvoke.GlobalLock(hg);
                if (p == null) return null;
                try
                {
                    int maxChars = (int)((nuint)PInvoke.GlobalSize(hg) / 2);
                    var span = new ReadOnlySpan<char>(p, maxChars);
                    int len = span.IndexOf('\0');
                    return new string(span[..(len < 0 ? maxChars : len)]);
                }
                finally { PInvoke.GlobalUnlock(hg); }
            }
            finally { PInvoke.CloseClipboard(); }
        }

        public static bool WriteText(nint hwnd, string text)
        {
            if (!Open(hwnd)) return false;
            try
            {
                if (!PInvoke.EmptyClipboard()) return false;
                var hg = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)((text.Length + 1) * sizeof(char)));
                if (hg.IsNull) return false;
                var p = (char*)PInvoke.GlobalLock(hg);
                if (p == null) { PInvoke.GlobalFree(hg); return false; }
                text.AsSpan().CopyTo(new Span<char>(p, text.Length));
                p[text.Length] = '\0';
                PInvoke.GlobalUnlock(hg);
                if (PInvoke.SetClipboardData(CfUnicodeText, (HANDLE)hg.Value).IsNull)
                {
                    PInvoke.GlobalFree(hg);
                    return false;
                }
                return true;
            }
            finally { PInvoke.CloseClipboard(); }
        }

        public static bool Clear(nint hwnd)
        {
            if (!Open(hwnd)) return false;
            try { return PInvoke.EmptyClipboard(); }
            finally { PInvoke.CloseClipboard(); }
        }

        /// <summary>Teşhis: panoyu şu an açık tutan ve sahibi olan pencerelerin süreçleri.</summary>
        public static string Describe() =>
            $"Panoyu açık tutan: {Who(GetOpenClipboardWindow())}; sahibi: {Who(GetClipboardOwner())}; " +
            $"sıra no: {PInvoke.GetClipboardSequenceNumber()}";

        private static string Who(nint hwnd)
        {
            if (hwnd == 0) return "yok";
            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                return $"{p.ProcessName} (pid {pid}{(pid == Environment.ProcessId ? ", bu süreç" : "")})";
            }
            catch (ArgumentException) { return $"pid {pid}"; }
            catch (InvalidOperationException) { return $"pid {pid}"; }
        }

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint GetOpenClipboardWindow();

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint GetClipboardOwner();

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    }
}
