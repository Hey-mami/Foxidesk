# Duman testi: gerçek FoxiDesk.exe iki kopya (iki ayrı Windows kullanıcısı = iki ayrı cihaz) yerel ağ modunda.
# Akış (her adımda ekran görüntüsü):
#  1) Ret: viewer bağlanır, host onay penceresinde "Reddet" → viewer ret mesajı gösterir, oturum başlamaz, denetimde "reject".
#  2) Kabul: viewer yeniden bağlanır; host "Fare ve klavyeyi kullanabilir" + "Dosya gönderebilir" izinlerini açıp "Kabul et"
#     → viewer'da uzak ekran, denetimde izinleriyle "start".
#  3) Fare: viewer'ın uzak ekranına gerçek fare hareketi (SendInput) → host imleci not defterinin ortasına taşır;
#     gerçek tıklama → host'un enjekte ettiği tıklama not defterini öne getirir.
#  4) Dosya: viewer'ın dosya yöneticisinden host'a dosya → host İndirilenler klasöründe aynı SHA256, denetimde "file_received".
# Klavye bilerek test EDİLMEZ: iki kopya aynı masaüstünde; host'un enjekte ettiği tuşlar odaktaki viewer penceresine
# geri düşer, viewer onları yeniden host'a gönderir (sonsuz döngü). Klavye uçtan uca testi ayrı makine/oturum ister.
# Ürüne arka kapı yok: her şey, kullanıcının yapacağı gibi Windows UI Automation ve gerçek fare girdisiyle yapılır.
param(
    [Parameter(Mandatory)] [string] $AppDir,   # FoxiDesk.exe'nin bulunduğu klasör (self-contained publish)
    [Parameter(Mandatory)] [string] $Out       # ekran görüntüleri / günlükler
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Out | Out-Null
$AE = [System.Windows.Automation.AutomationElement]
$root = $AE::RootElement
$script:step = 0
$audit = Join-Path $env:LOCALAPPDATA 'FoxiDesk\audit.log'

# Gerçek fare girdisi (SendInput), imleç/ön plan sorguları ve pencere yerleşimi (Win32). Yalnızca bu test betiğinde.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FxWin {
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    const uint MOVE = 0x0001, LDOWN = 0x0002, LUP = 0x0004, VDESK = 0x4000, ABS = 0x8000;

    static INPUT Mouse(int x, int y, uint flags) {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        var i = new INPUT { type = 0 };
        i.mi.dx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        i.mi.dy = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        i.mi.dwFlags = flags | MOVE | ABS | VDESK;
        return i;
    }
    static void Send(params INPUT[] inputs) {
        uint n = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        if (n != inputs.Length) throw new InvalidOperationException("SendInput " + n + "/" + inputs.Length + " hata=" + Marshal.GetLastWin32Error());
    }
    public static void MoveTo(int x, int y) { Send(Mouse(x, y, 0)); }
    // Tek çağrıda git + bas + bırak: üç olay aynı konumla sıraya girer; karşı tarafın imleci taşıması araya giremez.
    public static void ClickAt(int x, int y) { Send(Mouse(x, y, 0), Mouse(x, y, LDOWN), Mouse(x, y, LUP)); }
    public static POINT Cursor() { POINT p; GetCursorPos(out p); return p; }
    public static int ForegroundPid() { uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return (int)pid; }
    public static void Place(IntPtr h, int x, int y, int w, int hh) {
        ShowWindow(h, 9); // SW_RESTORE (büyütülmüşse)
        if (!SetWindowPos(h, IntPtr.Zero, x, y, w, hh, 0x0014)) throw new InvalidOperationException("SetWindowPos hata=" + Marshal.GetLastWin32Error());
    }
}
'@

function Shot([string]$name) {
    try {
        $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
        $script:step++
        $bmp.Save((Join-Path $Out ('{0:D2}-{1}.png' -f $script:step, $name)))
        $g.Dispose(); $bmp.Dispose()
    } catch { Write-Host "ekran görüntüsü alınamadı: $_" }
}

function WaitFor([scriptblock]$probe, [int]$seconds, [string]$what) {
    $until = [DateTime]::UtcNow.AddSeconds($seconds)
    while ([DateTime]::UtcNow -lt $until) {
        $r = $null
        try { $r = & $probe } catch { }
        if ($r) { return $r }
        Start-Sleep -Milliseconds 500
    }
    Shot "zaman-asimi-$what"
    throw "Zaman aşımı ($seconds sn): $what"
}

function WindowsOf([int]$processId) {
    $c = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $processId)
    @($root.FindAll([System.Windows.Automation.TreeScope]::Children, $c))
}

function FindIn($windows, [string]$automationId) {
    $c = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $automationId)
    foreach ($w in $windows) {
        $e = $w.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
        if ($e) { return $e }
    }
    $null
}

function Invoke-Element($e) {
    $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Toggle-On($e, [string]$what) {
    if (-not $e) { throw "Onay kutusu yok: $what" }
    $tp = $e.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($tp.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { $tp.Toggle() }
    $st = $tp.Current.ToggleState
    Write-Host "izin '$what': $st"
    if ($st -ne [System.Windows.Automation.ToggleState]::On) { throw "Onay kutusu açılamadı: $what" }
}

# Viewer: kenar çubuğunda "Bağlan" sekmesi → ID'yi yaz → "Bağlan" (kullanıcının yapacağı gibi).
function Connect-Viewer([string]$id) {
    $nav = WaitFor { FindIn (WindowsOf $viewP.Id) 'NavConnect' } 60 'viewer-ana-pencere'
    $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $t = WaitFor { FindIn (WindowsOf $viewP.Id) 'Target' } 20 'viewer-baglan-sayfasi'
    $t.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($id)
    Start-Sleep -Milliseconds 500
    Invoke-Element (FindIn (WindowsOf $viewP.Id) 'ConnectButton')
    Write-Host 'Bağlan basıldı'
}

# Viewer'ın oturum penceresi: "Surface" (uzak ekran) öğesini içeren üst düzey pencere.
function ViewerSessionWindow {
    $c = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, 'Surface')
    foreach ($w in WindowsOf $viewP.Id) {
        if ($w.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)) { return $w }
    }
    $null
}

function AuditLines {
    if (-not (Test-Path $audit)) { return @() }
    @(Get-Content $audit | Where-Object { $_ } | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } })
}
function AuditHas([string]$evt) { @(AuditLines | Where-Object { $_.event -eq $evt }).Count -gt 0 }

function Rect([System.Windows.Rect]$r) { '({0:N0},{1:N0} {2:N0}x{3:N0})' -f $r.X, $r.Y, $r.Width, $r.Height }

# 1) Uygulamayı ikinci kullanıcının da okuyabileceği yere kopyala.
$dst = 'C:\fxduman'
robocopy $AppDir $dst /E /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Kopyalama başarısız ($LASTEXITCODE)" }
$global:LASTEXITCODE = 0
icacls $dst /grant '*S-1-5-32-545:(OI)(CI)RX' /T /Q | Out-Null   # Users
$exe = Join-Path $dst 'FoxiDesk.exe'
if (-not (Test-Path $exe)) { throw "FoxiDesk.exe yok: $exe" }

# 2) İkinci yerel kullanıcı (rastgele, yalnızca bu koşuda; koşucu atılınca yok olur).
$bytes = New-Object byte[] 18
[System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
$pw = [Convert]::ToBase64String($bytes) + 'aA1!'
$sec = ConvertTo-SecureString $pw -AsPlainText -Force
New-LocalUser -Name 'fxduman' -Password $sec -PasswordNeverExpires -AccountNeverExpires | Out-Null
$cred = New-Object System.Management.Automation.PSCredential('fxduman', $sec)

$hostP = $null; $viewP = $null; $padP = $null; $sendFile = $null
try {
    # 3) Host: koşucu kullanıcısı. Viewer: fxduman. İkisi de --lan (ilk kurulum sihirbazı açılmaz).
    $hostP = Start-Process $exe -ArgumentList '--lan', '--name', 'DumanHost' -WorkingDirectory $dst -PassThru
    $viewP = Start-Process $exe -ArgumentList '--lan', '--name', 'DumanViewer' -WorkingDirectory $dst -Credential $cred -LoadUserProfile -UseNewEnvironment -PassThru
    Write-Host "host pid=$($hostP.Id) viewer pid=$($viewP.Id)"

    $hostId = WaitFor {
        $e = FindIn (WindowsOf $hostP.Id) 'MyIdText'
        if ($e) { $d = $e.Current.Name -replace '\D', ''; if ($d.Length -eq 9) { $d } }
    } 60 'host-id'
    Write-Host "Host ID: $hostId"
    $null = WaitFor { FindIn (WindowsOf $viewP.Id) 'NavConnect' } 60 'viewer-ana-pencere'
    Shot 'iki-kopya-acik'

    # ── Adım 1: RET ── (art arda 3 ret 10 dk bekleme başlatır; burada yalnızca 1 ret)
    Connect-Viewer $hostId
    $reject = WaitFor { FindIn (WindowsOf $hostP.Id) 'RejectButton' } 60 'onay-penceresi-ret'
    Shot 'onay-penceresi-ret'
    Invoke-Element $reject
    Write-Host 'Reddet basıldı'
    # Viewer penceresi bağlanırken açılır (durum kartı); ret sonrası "bitti" kartı ret mesajını gösterir.
    $endTitle = WaitFor { $e = FindIn (WindowsOf $viewP.Id) 'EndTitleText'; if ($e -and $e.Current.Name) { $e } } 30 'viewer-ret-mesaji'
    $endBody = FindIn (WindowsOf $viewP.Id) 'EndBodyText'
    $bodyText = if ($endBody) { $endBody.Current.Name } else { '' }
    Write-Host "viewer ret mesajı: başlık='$($endTitle.Current.Name)' metin='$bodyText'"
    if ($endTitle.Current.Name -notmatch 'redd') { throw "Viewer ret mesajı beklenmiyordu: '$($endTitle.Current.Name)'" }
    $null = WaitFor { AuditHas 'reject' } 15 'denetim-reject'
    if (AuditHas 'start') { throw 'Ret sonrası oturum başlamamalıydı (denetimde "start" var)' }
    if (FindIn (WindowsOf $viewP.Id) 'ToolFileButton' | Where-Object { $_.Current.IsEnabled }) { throw 'Ret sonrası viewer oturum araçları etkin olmamalı' }
    Shot 'ret-sonrasi-viewer'
    # Ret kartındaki "Kapat" ile pencereyi kapat (yoksa pencereyi kapat).
    $close = FindIn (WindowsOf $viewP.Id) 'CardCloseButton'
    if ($close) { Invoke-Element $close } else {
        (ViewerSessionWindow).GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    }
    $null = WaitFor { -not (ViewerSessionWindow) } 15 'ret-penceresi-kapandi'
    Write-Host 'ADIM 1 GEÇTİ: ret → viewer ret mesajı gösterdi, oturum başlamadı, denetimde "reject".'

    # ── Adım 2: KABUL + izinler ──
    Connect-Viewer $hostId
    # Host: onay penceresi → izinleri aç → "Kabul et" (düğme 1,5 sn sonra etkinleşir: clickjacking koruması).
    $accept = WaitFor { FindIn (WindowsOf $hostP.Id) 'AcceptButton' } 60 'onay-penceresi'
    Toggle-On (FindIn (WindowsOf $hostP.Id) 'ControlBox') 'Fare ve klavyeyi kullanabilir'
    Toggle-On (FindIn (WindowsOf $hostP.Id) 'FilesBox') 'Dosya gönderebilir'
    Shot 'onay-penceresi-izinler'
    $null = WaitFor { $accept.Current.IsEnabled } 10 'kabul-dugmesi-etkin'
    Invoke-Element $accept
    Write-Host 'Kabul et basıldı'

    # Viewer: uzak ekran penceresi ve host denetim kaydında izinleriyle "start".
    $vwin = WaitFor { ViewerSessionWindow } 60 'viewer-uzak-ekran-penceresi'
    $null = WaitFor { AuditHas 'start' } 30 'denetim-start'
    $start = @(AuditLines | Where-Object { $_.event -eq 'start' })[-1]
    Write-Host "denetim start izinleri: $($start.permissions | ConvertTo-Json -Compress)"
    if (-not $start.permissions.control -or -not $start.permissions.file) { throw 'start kaydında control/file izni yok' }
    # Oturum araçları etkinleşince (dosya düğmesi) oturum gerçekten açıktır.
    $null = WaitFor { -not (FindIn (WindowsOf $viewP.Id) 'EndTitleText') -and (FindIn (WindowsOf $viewP.Id) 'Surface') } 20 'viewer-oturum-acik'
    Start-Sleep -Seconds 3
    Shot 'oturum-acik'
    foreach ($w in WindowsOf $viewP.Id) { Write-Host "viewer penceresi: '$($w.Current.Name)'" }
    Write-Host 'ADIM 2 GEÇTİ: izinler açıldı, onay verildi, oturum başladı.'

    # ── Adım 3: FARE ──
    # İkisi aynı ekranda: geri besleme döngüsü olmasın diye not defteri (host tarafı) solda, viewer sağda.
    # Viewer'daki P noktası host ekranında not defterinin ortasındaki Q'ya karşılık gelir; host imleci Q'ya taşıyınca
    # imleç viewer'ın dışında kalır (viewer yeni hareket görmez).
    $scr = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    Write-Host ("ekran {0}x{1}, çalışma alanı {2}x{3}, DPI {4}" -f $scr.Width, $scr.Height, $wa.Width, $wa.Height, [FxWin]::GetDpiForSystem())
    $top = $wa.Top + 80   # üstte host oturum bandı (her zaman üstte) var: altında kal
    $vW = [Math]::Max(660, [int]($wa.Width / 2))
    $vX = $wa.Right - $vW
    $vH = $wa.Bottom - $top
    [FxWin]::Place([IntPtr]$vwin.Current.NativeWindowHandle, $vX, $top, $vW, $vH)
    $padP = Start-Process notepad.exe -PassThru
    # Klasik not defteri: sürecin ana penceresi. Yeni (paketli) not defteri başka süreçte açılabilir: sınıf adıyla bul.
    $padWin = WaitFor {
        $padP.Refresh()
        if (-not $padP.HasExited -and $padP.MainWindowHandle -ne [IntPtr]::Zero) { $AE::FromHandle($padP.MainWindowHandle) }
        else {
            $nc = New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, 'Notepad')
            $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $nc)
        }
    } 20 'not-defteri'
    $padH = [IntPtr]$padWin.Current.NativeWindowHandle
    $padPid = $padWin.Current.ProcessId
    Write-Host "not defteri pid=$padPid ad='$($padWin.Current.Name)'"
    [FxWin]::Place($padH, $wa.Left, $top, $vX - $wa.Left - 8, $vH)
    Start-Sleep -Seconds 2
    $qx = [int]($wa.Left + ($vX - $wa.Left - 8) / 2); $qy = [int]($top + $vH / 2)

    $surf = FindIn @($vwin) 'Surface'
    $sr = $surf.Current.BoundingRectangle
    # Sığdır (Viewbox Uniform, yalnızca küçültür): ortalanmış, kenarlarda boşluk.
    $s = [Math]::Min(1.0, [Math]::Min($sr.Width / $scr.Width, $sr.Height / $scr.Height))
    $ox = $sr.X + ($sr.Width - $scr.Width * $s) / 2
    $oy = $sr.Y + ($sr.Height - $scr.Height * $s) / 2
    $px = [int][Math]::Round($ox + ($qx - $scr.X + 0.5) * $s)
    $py = [int][Math]::Round($oy + ($qy - $scr.Y + 0.5) * $s)
    $tol = [int][Math]::Ceiling(2 / $s) + 3
    Write-Host ("viewer {0}; yüzey {1}; ölçek {2:N3}; Q=({3},{4}) → P=({5},{6}); tolerans {7} px" -f (Rect $vwin.Current.BoundingRectangle), (Rect $sr), $s, $qx, $qy, $px, $py, $tol)
    Shot 'fare-yerlesim'

    $hit = $null
    foreach ($try in 1..3) {
        [FxWin]::MoveTo($px, $py)
        $hit = $null
        $until = [DateTime]::UtcNow.AddSeconds(5)
        while ([DateTime]::UtcNow -lt $until -and -not $hit) {
            Start-Sleep -Milliseconds 100
            $c = [FxWin]::Cursor()
            if ([Math]::Abs($c.X - $qx) -le $tol -and [Math]::Abs($c.Y - $qy) -le $tol) { $hit = $c }
        }
        $c = [FxWin]::Cursor()
        Write-Host ("fare hareketi deneme {0}: imleç=({1},{2}) beklenen≈({3},{4})" -f $try, $c.X, $c.Y, $qx, $qy)
        if ($hit) { break }
        # Uzaklaş ve yeniden dene (ilk kareler gecikmiş olabilir).
        [FxWin]::MoveTo($vX + 20, $top + 20)
        Start-Sleep -Seconds 1
    }
    Shot 'fare-hareket'
    if (-not $hit) { throw "Host imleci not defterine (≈Q) taşınmadı" }
    Write-Host ("FARE HAREKETİ GEÇTİ: host imleci ({0},{1}), fark ({2},{3}) px" -f $hit.X, $hit.Y, ($hit.X - $qx), ($hit.Y - $qy))

    # Tıklama: önce viewer'ı öne getir (başlık alanına gerçek tıklama; uzağa gitmez), sonra P'ye tıkla.
    # Host'un enjekte ettiği tıklama not defterine düşer ve onu öne getirmeli.
    $title = FindIn @($vwin) 'PeerTitleText'
    $tr = if ($title) { $title.Current.BoundingRectangle } else { $null }
    if ($tr -and -not $tr.IsEmpty) { [FxWin]::ClickAt([int]($tr.X + 4), [int]($tr.Y + $tr.Height / 2)) }
    else { [FxWin]::ClickAt($vX + 12, $top + 26) }
    $null = WaitFor { [FxWin]::ForegroundPid() -eq $viewP.Id } 5 'viewer-on-planda'
    Write-Host "tıklama öncesi ön plan: pid=$([FxWin]::ForegroundPid()) (viewer=$($viewP.Id), not defteri=$padPid)"
    [FxWin]::ClickAt($px, $py)
    $null = WaitFor { [FxWin]::ForegroundPid() -eq $padPid } 10 'not-defteri-on-planda'
    $c = [FxWin]::Cursor()
    Write-Host ("FARE TIKLAMA GEÇTİ: ön plan not defteri (pid={0}), imleç=({1},{2})" -f $padPid, $c.X, $c.Y)
    Shot 'fare-tiklama'

    # ── Adım 4: DOSYA GÖNDER (viewer → host) ──
    # Dosya yöneticisinin yerel bölmesi viewer kullanıcısının İndirilenler klasöründe açılır: dosyayı oraya koy.
    $sid = (Get-LocalUser fxduman).SID.Value
    $vProfile = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'").LocalPath
    if (-not $vProfile) { $vProfile = 'C:\Users\fxduman' }
    $vDl = Join-Path $vProfile 'Downloads'
    New-Item -ItemType Directory -Force $vDl | Out-Null
    $data = New-Object byte[] 65537
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($data)
    $fname = 'duman-{0}.txt' -f ([Guid]::NewGuid().ToString('N').Substring(0, 8))
    $sendFile = Join-Path $vDl $fname
    [System.IO.File]::WriteAllBytes($sendFile, $data)
    $hash = (Get-FileHash $sendFile -Algorithm SHA256).Hash
    Write-Host "gönderilecek: $sendFile ($($data.Length) B) SHA256=$hash"

    # Araç çubuğu dar pencerede "Dosyalar"ı taşma menüsüne alır: pencereyi genişlet.
    [FxWin]::Place([IntPtr]$vwin.Current.NativeWindowHandle, $wa.Left, $top, $wa.Width, $vH)
    Start-Sleep -Seconds 1
    $fileBtn = WaitFor { $b = FindIn (WindowsOf $viewP.Id) 'ToolFileButton'; if ($b -and $b.Current.IsEnabled) { $b } } 10 'dosyalar-dugmesi'
    Invoke-Element $fileBtn
    $list = WaitFor { FindIn (WindowsOf $viewP.Id) 'LocalList' } 20 'dosya-yoneticisi'
    $nameCond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $fname)
    $cell = WaitFor { $list.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCond) } 15 'dosya-listede'
    $item = $cell
    while ($item -and $item.Current.ControlType -ne [System.Windows.Automation.ControlType]::ListItem) {
        $item = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($item)
    }
    if (-not $item) { throw "Dosya satırı bulunamadı: $fname" }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $upload = WaitFor { $b = FindIn (WindowsOf $viewP.Id) 'UploadButton'; if ($b -and $b.Current.IsEnabled) { $b } } 10 'gonder-dugmesi'
    Shot 'dosya-yoneticisi'
    Invoke-Element $upload
    Write-Host 'Gönder basıldı'

    # Host dosyaları İndirilenler\<Ürün> klasörüne kaydeder (DownloadsFileReceiver).
    $hDl = $null
    try { $hDl = (New-Object -ComObject Shell.Application).Namespace('shell:Downloads').Self.Path } catch { }
    if (-not $hDl) { $hDl = Join-Path $env:USERPROFILE 'Downloads' }
    $product = (Get-Content (Join-Path $PSScriptRoot '..\..\brand\brand.json') -Raw | ConvertFrom-Json).productName
    $got = Join-Path (Join-Path $hDl $product) $fname
    $null = WaitFor { Test-Path -LiteralPath $got } 60 'host-dosya-geldi'
    $null = WaitFor { AuditHas 'file_received' } 15 'denetim-file_received'
    $gotHash = (Get-FileHash -LiteralPath $got -Algorithm SHA256).Hash
    Write-Host "host'ta: $got ($((Get-Item -LiteralPath $got).Length) B) SHA256=$gotHash"
    $fr = @(AuditLines | Where-Object { $_.event -eq 'file_received' })[-1]
    Write-Host "denetim file_received: $($fr.detail)"
    Shot 'dosya-gonderildi'
    if ($gotHash -ne $hash) { throw 'Gelen dosyanın SHA256 değeri farklı' }
    Write-Host 'DOSYA GÖNDERME GEÇTİ: aynı SHA256, denetimde "file_received".'

    Write-Host 'DUMAN TESTİ GEÇTİ: ret, izinli kabul, fare (hareket + tıklama) ve dosya gönderme.'
}
finally {
    # Tanılama (CI günlüğünde görünsün): süreç durumları, tüm üst düzey pencereler, günlük kuyrukları.
    foreach ($p in @($hostP, $viewP)) {
        if ($p) { $p.Refresh(); Write-Host ("süreç {0}: çıktı={1} {2}" -f $p.Id, $p.HasExited, $(if ($p.HasExited) { "kod=$($p.ExitCode)" } else { '' })) }
    }
    try {
        $c = [FxWin]::Cursor()
        Write-Host ("imleç=({0},{1}) ön plan pid={2}" -f $c.X, $c.Y, [FxWin]::ForegroundPid())
    } catch { }
    try {
        foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
            Write-Host ("pencere pid={0} ad='{1}' sınıf={2} {3}" -f $w.Current.ProcessId, $w.Current.Name, $w.Current.ClassName, (Rect $w.Current.BoundingRectangle))
            if ($w.Current.ClassName -eq '#32770') {   # ileti kutusu: metnini yaz
                foreach ($t in $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                    if ($t.Current.Name) { Write-Host "    ileti: $($t.Current.Name)" }
                }
            }
        }
        # Viewer pencerelerindeki görünür metinler (durum kartı, dosya kuyruğu durumları vb.).
        if ($viewP) {
            $tc = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
            foreach ($w in WindowsOf $viewP.Id) {
                $texts = @($w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $tc) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 40)
                Write-Host "viewer '$($w.Current.Name)' metinleri: $($texts -join ' | ')"
            }
        }
    } catch { Write-Host "pencere listesi alınamadı: $_" }
    Write-Host '--- host denetim kaydı'
    if (Test-Path $audit) { Get-Content $audit | ForEach-Object { Write-Host "  $_" } } else { Write-Host '  yok' }
    foreach ($f in @((Join-Path $env:APPDATA 'FoxiDesk\app.log'), 'C:\Users\fxduman\AppData\Roaming\FoxiDesk\app.log')) {
        if (Test-Path $f) { Write-Host "--- $f"; Get-Content $f -Tail 25 | ForEach-Object { Write-Host "  $_" } } else { Write-Host "--- yok: $f" }
    }
    Get-ChildItem C:\Users -Directory -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "profil: $($_.FullName)" }
    Get-ChildItem C:\Users -Recurse -Force -Filter app.log -ErrorAction SilentlyContinue | Where-Object FullName -like '*FoxiDesk*' |
        ForEach-Object { Write-Host "--- $($_.FullName)"; Get-Content $_.FullName -Tail 30 | ForEach-Object { Write-Host "  $_" } }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 2; StartTime = (Get-Date).AddMinutes(-10) } -MaxEvents 5 -ErrorAction SilentlyContinue |
        ForEach-Object { Write-Host "olay: $($_.ProviderName) $($_.Message.Split([char]10)[0..6] -join ' | ')" }
    foreach ($p in @($viewP, $hostP, $padP)) {
        if ($p -and -not $p.HasExited) { try { Stop-Process -Id $p.Id -Force } catch { } }
    }
    if (Test-Path $audit) { Copy-Item $audit (Join-Path $Out 'host-audit.log') }
    $log = Join-Path $env:APPDATA 'FoxiDesk\app.log'
    if (Test-Path $log) { Copy-Item $log (Join-Path $Out 'host-app.log') }
    $vlog = 'C:\Users\fxduman\AppData\Roaming\FoxiDesk\app.log'
    if (Test-Path $vlog) { Copy-Item $vlog (Join-Path $Out 'viewer-app.log') }
    if ($sendFile -and (Test-Path -LiteralPath $sendFile)) { Remove-Item -LiteralPath $sendFile -Force -ErrorAction SilentlyContinue }
    try { Remove-LocalUser -Name 'fxduman' } catch { }
}
