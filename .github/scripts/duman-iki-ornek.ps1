# Duman testi: gerçek FoxiDesk.exe iki kopya (iki ayrı Windows kullanıcısı = iki ayrı cihaz) yerel ağ modunda.
# Host kopyası ID'sini gösterir; viewer kopyası bu ID'ye bağlanır; host'taki onay penceresinde "Kabul et"e basılır;
# viewer'da uzak ekran penceresi açılmalı ve host denetim kaydına "start" düşmeli. Her adımda ekran görüntüsü.
# Ürüne arka kapı yok: onay, kullanıcının yapacağı gibi Windows UI Automation ile düğmeye basılarak verilir.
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

# Tanılama: ikinci kullanıcı olarak klasör yolları ve CNG anahtarı oluşturma denemesi.
$probeDir = 'C:\fxprobe'; New-Item -ItemType Directory -Force $probeDir | Out-Null
icacls $probeDir /grant '*S-1-5-32-545:(OI)(CI)M' /Q | Out-Null
$probe = @'
$o = 'C:\fxprobe\probe.txt'
"user=$([Security.Principal.WindowsIdentity]::GetCurrent().Name)" | Out-File $o
"appdata(env)=$env:APPDATA" | Out-File $o -Append
"appdata(api)=$([Environment]::GetFolderPath('ApplicationData', 'Create'))" | Out-File $o -Append
"localappdata(api)=$([Environment]::GetFolderPath('LocalApplicationData', 'Create'))" | Out-File $o -Append
try {
  $p = New-Object Security.Cryptography.CngKeyCreationParameters
  $p.Provider = [Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider
  $k = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, 'FoxiDeskProbe', $p)
  "cng=ok" | Out-File $o -Append; $k.Delete()
} catch { "cng=HATA $($_.Exception.GetType().FullName): $($_.Exception.Message)" | Out-File $o -Append }
'@
Set-Content (Join-Path $probeDir 'probe.ps1') $probe
$pp = Start-Process powershell.exe -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $probeDir 'probe.ps1') `
    -Credential $cred -LoadUserProfile -UseNewEnvironment -WorkingDirectory $probeDir -PassThru -Wait
Write-Host "probe çıkış kodu: $($pp.ExitCode)"
if (Test-Path (Join-Path $probeDir 'probe.txt')) { Get-Content (Join-Path $probeDir 'probe.txt') | ForEach-Object { Write-Host "probe: $_" } }

$hostP = $null; $viewP = $null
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
    # Viewer: kenar çubuğunda "Bağlan" sekmesine geç.
    $nav = WaitFor { FindIn (WindowsOf $viewP.Id) 'NavConnect' } 60 'viewer-ana-pencere'
    $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $null = WaitFor { FindIn (WindowsOf $viewP.Id) 'Target' } 20 'viewer-baglan-sayfasi'
    Shot 'iki-kopya-acik'

    # 4) Viewer: ID'yi yaz, Bağlan.
    $target = FindIn (WindowsOf $viewP.Id) 'Target'
    $target.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($hostId)
    Start-Sleep -Milliseconds 500
    Invoke-Element (FindIn (WindowsOf $viewP.Id) 'ConnectButton')
    Write-Host 'Bağlan basıldı'

    # 5) Host: onay penceresi → "Kabul et" (düğme 1,5 sn sonra etkinleşir: clickjacking koruması).
    $accept = WaitFor { FindIn (WindowsOf $hostP.Id) 'AcceptButton' } 60 'onay-penceresi'
    Shot 'onay-penceresi'
    $null = WaitFor { $accept.Current.IsEnabled } 10 'kabul-dugmesi-etkin'
    Invoke-Element $accept
    Write-Host 'Kabul et basıldı'

    # 6) Viewer: uzak ekran penceresi (ikinci üst düzey pencere) ve host denetim kaydında "start".
    $null = WaitFor { (WindowsOf $viewP.Id).Count -ge 2 } 60 'viewer-uzak-ekran-penceresi'
    $audit = Join-Path $env:LOCALAPPDATA 'FoxiDesk\audit.log'
    $null = WaitFor { (Test-Path $audit) -and (Select-String -Path $audit -Pattern '"start"' -Quiet) } 30 'denetim-start'
    Start-Sleep -Seconds 5
    Shot 'oturum-acik'
    foreach ($w in WindowsOf $viewP.Id) { Write-Host "viewer penceresi: '$($w.Current.Name)'" }
    Write-Host 'DUMAN TESTİ GEÇTİ: iki kopya bağlandı, onay verildi, oturum başladı.'
}
finally {
    # Tanılama (CI günlüğünde görünsün): süreç durumları, tüm üst düzey pencereler, günlük kuyrukları.
    foreach ($p in @($hostP, $viewP)) {
        if ($p) { $p.Refresh(); Write-Host ("süreç {0}: çıktı={1} {2}" -f $p.Id, $p.HasExited, $(if ($p.HasExited) { "kod=$($p.ExitCode)" } else { '' })) }
    }
    try {
        foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
            Write-Host ("pencere pid={0} ad='{1}' sınıf={2}" -f $w.Current.ProcessId, $w.Current.Name, $w.Current.ClassName)
            if ($w.Current.ClassName -eq '#32770') {   # ileti kutusu: metnini yaz
                foreach ($t in $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                    if ($t.Current.Name) { Write-Host "    ileti: $($t.Current.Name)" }
                }
            }
        }
    } catch { Write-Host "pencere listesi alınamadı: $_" }
    foreach ($f in @((Join-Path $env:APPDATA 'FoxiDesk\app.log'), 'C:\Users\fxduman\AppData\Roaming\FoxiDesk\app.log')) {
        if (Test-Path $f) { Write-Host "--- $f"; Get-Content $f -Tail 25 | ForEach-Object { Write-Host "  $_" } } else { Write-Host "--- yok: $f" }
    }
    Get-ChildItem C:\Users -Directory -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "profil: $($_.FullName)" }
    Get-ChildItem C:\Users -Recurse -Force -Filter app.log -ErrorAction SilentlyContinue | Where-Object FullName -like '*FoxiDesk*' |
        ForEach-Object { Write-Host "--- $($_.FullName)"; Get-Content $_.FullName -Tail 30 | ForEach-Object { Write-Host "  $_" } }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 2; StartTime = (Get-Date).AddMinutes(-10) } -MaxEvents 5 -ErrorAction SilentlyContinue |
        ForEach-Object { Write-Host "olay: $($_.ProviderName) $($_.Message.Split([char]10)[0..6] -join ' | ')" }
    foreach ($p in @($viewP, $hostP)) {
        if ($p -and -not $p.HasExited) { try { Stop-Process -Id $p.Id -Force } catch { } }
    }
    $audit = Join-Path $env:LOCALAPPDATA 'FoxiDesk\audit.log'
    if (Test-Path $audit) { Copy-Item $audit (Join-Path $Out 'host-audit.log') }
    $log = Join-Path $env:APPDATA 'FoxiDesk\app.log'
    if (Test-Path $log) { Copy-Item $log (Join-Path $Out 'host-app.log') }
    $vlog = 'C:\Users\fxduman\AppData\Roaming\FoxiDesk\app.log'
    if (Test-Path $vlog) { Copy-Item $vlog (Join-Path $Out 'viewer-app.log') }
    try { Remove-LocalUser -Name 'fxduman' } catch { }
}
