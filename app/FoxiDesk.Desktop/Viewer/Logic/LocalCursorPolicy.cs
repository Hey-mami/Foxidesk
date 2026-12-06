namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>
/// S7 (P3): uzak imleç nerede çizilsin? Kontrol açıkken ve fare uzak yüzeyin üstündeyken uzak imleç ŞEKLİ yerel fare
/// konumunda çizilir (gidiş-dönüş gecikmesi yok). Host'tan gelen konum yalnızca şu durumlarda kullanılır:
/// <list type="bullet">
/// <item>yalnızca izleme (kontrol yok), çizim kipi veya fare yüzeyin dışında;</item>
/// <item>host imleci kendisi taşıdı (ör. uygulama <c>SetCursorPos</c> çağırdı): gelen konum son
///   <see cref="EchoWindowMs"/> içinde gönderdiğimiz hiçbir konuma (±<see cref="TolerancePx"/>) uymuyor. Bu durumda yerel
///   fare yeniden hareket edene kadar host konumu gösterilir (≤ 1 gidiş-dönüşte eşitlenir).</item>
/// </list>
/// Saf mantık; UI iş parçacığından kullanılır.
/// </summary>
internal sealed class LocalCursorPolicy
{
    /// <summary>Host'tan gelen konum gönderdiğimiz bir konumun yankısı sayılırsa en fazla bu kadar eski olabilir.</summary>
    public const long EchoWindowMs = 3000;
    /// <summary>Normalizasyon (0..65535) yuvarlaması için tolerans (uzak piksel).</summary>
    public const int TolerancePx = 3;
    private const int MaxSent = 256;

    private readonly Queue<(int X, int Y, long Ms)> _sent = new();
    private bool _hostOverride;

    /// <summary>Son yerel konum (uzak piksel); yoksa null.</summary>
    public (int X, int Y)? Local { get; private set; }

    /// <summary>Host imleci programla taşıdı ve yerel fare o zamandan beri kıpırdamadı.</summary>
    public bool HostOverride => _hostOverride;

    /// <summary>Yerel fare hareket etti ve konum uzağa gönderildi (veya gönderilecek).</summary>
    public void OnLocalMove(int x, int y, long nowMs)
    {
        Local = (x, y);
        _hostOverride = false;
        _sent.Enqueue((x, y, nowMs));
        while (_sent.Count > MaxSent) _sent.Dequeue();
    }

    /// <summary>Fare yüzeyden çıktı veya kontrol kapandı: yerel konum unutulur.</summary>
    public void Reset()
    {
        Local = null;
        _hostOverride = false;
        _sent.Clear();
    }

    /// <summary>Host'tan imleç konumu geldi (CURSOR). Yankı değilse "host taşıdı" kabul edilir.</summary>
    public void OnHostPosition(int x, int y, long nowMs)
    {
        while (_sent.Count > 0 && nowMs - _sent.Peek().Ms > EchoWindowMs) _sent.Dequeue();
        if (Local is null) return; // yerel fare yok: zaten host konumu çizilir
        if (Math.Abs(Local.Value.X - x) <= TolerancePx && Math.Abs(Local.Value.Y - y) <= TolerancePx) return; // yerinde (ör. yalnızca şekil değişti)
        foreach (var s in _sent)
        {
            if (Math.Abs(s.X - x) <= TolerancePx && Math.Abs(s.Y - y) <= TolerancePx) return; // kendi hareketimizin yankısı
        }
        _hostOverride = true;
    }

    /// <summary>İmleç yerel konumda mı çizilmeli?</summary>
    public bool UseLocal(bool controlling) => controlling && Local is not null && !_hostOverride;
}
