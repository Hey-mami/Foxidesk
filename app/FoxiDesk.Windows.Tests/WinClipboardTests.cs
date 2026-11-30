using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FoxiDesk.Windows.Clipboard;
using FormsClipboard = System.Windows.Forms.Clipboard;

namespace FoxiDesk.Windows.Tests;

/// <summary>
/// WinClipboard gidiş-dönüş: kendi yazdığımız metin panoda görünür ama <see cref="WinClipboard.TextChanged"/>
/// tetiklenmez (döngü önleme); başka uygulamanın yazdığı metin için tetiklenir.
/// Runner'da kullanılabilir bir pano yoksa test anlamlı mesajla atlanır (geçer).
/// </summary>
public sealed class WinClipboardTests(ITestOutputHelper output)
{
    [WindowsFact]
    public async Task SetText_round_trips_and_only_external_changes_raise_TextChanged()
    {
        string? original = null;
        string? probeError = Sta(() =>
        {
            try
            {
                original = FormsClipboard.ContainsText() ? FormsClipboard.GetText() : null;
                string probe = "foxidesk-probe-" + Guid.NewGuid().ToString("N");
                FormsClipboard.SetText(probe);
                return FormsClipboard.GetText() == probe ? null : "yazılan metin geri okunamadı";
            }
            catch (ExternalException e) { return e.Message; }
            catch (ThreadStateException e) { return e.Message; }
        });
        if (probeError is not null)
        {
            output.WriteLine("ATLANDI: bu ortamda pano kullanılamıyor (etkileşimli masaüstü yok?): " + probeError);
            return;
        }

        try
        {
            var events = new ConcurrentQueue<string>();
            using var clip = new WinClipboard();
            clip.TextChanged += t => events.Enqueue(t);

            // 1) Kendi yazdığımız metin: panoda görünmeli, TextChanged tetiklenmemeli.
            string ours = "foxidesk-ours-" + Guid.NewGuid().ToString("N") + " ğüşİöç";
            clip.SetText(ours);
            string? seen = null;
            for (int i = 0; i < 100 && seen != ours; i++)
            {
                await Task.Delay(30);
                seen = Sta(() => { try { return FormsClipboard.GetText(); } catch (ExternalException) { return null; } });
            }
            Assert.True(seen == ours, $"WinClipboard.SetText panoya yazmadı (3 sn). Okunan: '{seen}'");
            await Task.Delay(500); // WM_CLIPBOARDUPDATE işlenmesi için zaman tanı
            Assert.False(events.Contains(ours), "Kendi SetText'imiz TextChanged tetiklememeli (pano döngüsü oluşur).");

            // 2) Dış değişiklik: TextChanged bu metinle tetiklenmeli.
            string external = "foxidesk-external-" + Guid.NewGuid().ToString("N");
            string? setErr = Sta(() => { try { FormsClipboard.SetText(external); return null; } catch (ExternalException e) { return e.Message; } });
            Assert.True(setErr is null, "Dış pano yazımı başarısız: " + setErr);
            for (int i = 0; i < 100 && !events.Contains(external); i++)
                await Task.Delay(30);
            Assert.True(events.Contains(external),
                $"Başka uygulamanın pano değişikliği için TextChanged tetiklenmeli (3 sn). Olaylar: [{string.Join(", ", events)}]");
            output.WriteLine($"TextChanged olayları: {events.Count}");
        }
        finally
        {
            // Geliştirici makinesinde panoyu eski hâline getir.
            Sta(() =>
            {
                try
                {
                    if (original is not null) FormsClipboard.SetText(original);
                    else FormsClipboard.Clear();
                }
                catch (ExternalException) { }
                return (string?)null;
            });
        }
    }

    /// <summary>Forms panosu STA iş parçacığı ister.</summary>
    private static T Sta<T>(Func<T> f)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { result = f(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("STA pano çağrısı 10 sn'de bitmedi.");
        if (error is not null) throw new InvalidOperationException("STA pano çağrısı başarısız.", error);
        return result;
    }
}
