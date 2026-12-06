# Kurumsal dağıtım (Active Directory, GPO, Intune, SCCM)

Bu belge BT yöneticisi içindir: FoxiDesk'i etki alanındaki bilgisayarlara **MSI** ile kurmak ve ayarlarını
**Grup İlkesi (ADMX)** ile merkezden kilitlemek. (S6-1, S6-2; karar: [ADR-008](adr/008-wix-msi.md))

---

## 1. MSI paketi

CI her push'ta `FoxiDesk-msi-x64` artifact'ini üretir: `FoxiDesk-<sürüm>-x64.msi` + `SHA256SUMS.txt`.
İndirdikten sonra özeti kontrol edin (PowerShell):

```powershell
Get-FileHash .\FoxiDesk-0.2.0-x64.msi -Algorithm SHA256
```

> Şimdilik MSI **imzasızdır** (kod imzası sertifikası gelince imzalanacak). Bazı kurumlar imzasız MSI'ı engeller.

### Ne kurar?
| Öğe | Ayrıntı |
|---|---|
| Dosyalar | `C:\Program Files\FoxiDesk\` (uygulama + servis, .NET dahil; ayrıca .NET kurmak gerekmez) |
| Servis | `FoxiDeskService` — LocalSystem, otomatik başlar. **Katılımsız erişim KAPALI** (her bağlantıda onay sorulur) |
| Güvenlik duvarı | TCP 45000–45009 + UDP 45100, yalnızca **Etki alanı** ve **Özel** ağ profilleri, yalnızca FoxiDesk programları (8 kural) |
| Kısayol | Başlat menüsü › FoxiDesk |

Kaldırınca: servis durur ve silinir, kurallar ve dosyalar silinir. **Bırakılanlar:** kullanıcı ayarları
(`%AppData%\FoxiDesk`) ve servis verisi (`%ProgramData%\FoxiDesk`: cihaz kimliği ve denetim kaydı — denetim için
saklanır; gerekmiyorsa elle silinebilir).

### Elle / betikle sessiz kurulum
Yönetici olarak açılmış komut isteminde:

```bat
msiexec /i FoxiDesk-0.2.0-x64.msi /qn /norestart /l*v C:\Windows\Temp\foxidesk-kur.log
```

Kaldırma:

```bat
msiexec /x FoxiDesk-0.2.0-x64.msi /qn /norestart
```

Yeni sürüm: yeni MSI'ı aynı şekilde kurun; eski sürüm otomatik kaldırılır (ayarlar korunur). Eski sürümü yeninin
üzerine kurmak engellenir.

### GPO ile yazılım dağıtımı
1. MSI'ı tüm bilgisayar hesaplarının **okuyabildiği** bir paylaşıma koyun, ör. `\\dc01\Yazilim\FoxiDesk\`.
   (Paylaşım + NTFS izni: `Domain Computers` → Okuma.)
2. **Grup İlkesi Yönetimi** (`gpmc.msc`) → bilgisayarların bulunduğu OU → *Bu etki alanında GPO oluştur ve buraya bağla* → ad: `FoxiDesk`.
3. GPO'yu düzenle → **Bilgisayar Yapılandırması › İlkeler › Yazılım Ayarları › Yazılım yükleme** → sağ tık › *Yeni › Paket* →
   MSI'ı **UNC yolu** ile seçin (`\\dc01\...`, yerel `C:\` değil) → **Atanmış**.
4. Bilgisayarlar bir sonraki yeniden başlatmada kurar. Hızlandırmak için istemcide: `gpupdate /force` ve yeniden başlatın.
5. Yeni sürüm: GPO'ya yeni paketi ekleyin, *Yükseltmeler* sekmesinde eski paketi seçin.

### Intune / SCCM
- **Intune:** *Uygulamalar › Windows › Ekle › İş kolu uygulaması (Line-of-business)* → MSI'ı yükleyin → *Gerekli* olarak atayın.
  Komut satırı gerekmez (Intune `/qn` kullanır).
- **SCCM/MECM:** *Uygulama › Windows Installer (*.msi)* türü; algılama yöntemi MSI ürün kodudur (otomatik).
  Kurulum komutu: `msiexec /i "FoxiDesk-0.2.0-x64.msi" /qn /norestart`.

---

## 2. Grup İlkesi (ADMX) ile merkezi ayarlar

İlkeler `HKLM\Software\Policies\FoxiDesk` altına yazılır. **İlke, kullanıcının ayarından üstündür**: arayüzde ayar
kilitli görünür ve altında *"Bu ayar kurumunuz tarafından yönetiliyor."* yazar. Yaptırım arayüzde değil, **bağlantıyı
kabul eden programdadır** (servis veya uygulama her gelen bağlantıda ilkeyi yeniden okur); kullanıcı arayüzü atlatsa
bile ilke geçerlidir. `gpupdate` sonrası yeniden başlatma gerekmez (yeni bağlantılar için geçerli olur; süren oturum
etkilenmez).

İlkeler yalnızca **kısıtlar**: hiçbir ilke onay penceresini kaldırmaz, gizli bağlantı açmaz (PLAN.md §5).

### Şablonu içe aktarma
Dosyalar: `deploy/gpo/FoxiDesk.admx`, `deploy/gpo/tr-TR/FoxiDesk.adml`, `deploy/gpo/en-US/FoxiDesk.adml`.

**Merkezi Depo (önerilen — tüm yöneticiler aynı şablonu görür):** etki alanı denetleyicisinde

```bat
copy FoxiDesk.admx        \\contoso.local\SYSVOL\contoso.local\Policies\PolicyDefinitions\
copy tr-TR\FoxiDesk.adml  \\contoso.local\SYSVOL\contoso.local\Policies\PolicyDefinitions\tr-TR\
copy en-US\FoxiDesk.adml  \\contoso.local\SYSVOL\contoso.local\Policies\PolicyDefinitions\en-US\
```

(`contoso.local` yerine kendi etki alanı adınız. `PolicyDefinitions` klasörü yoksa önce Windows'un
`C:\Windows\PolicyDefinitions` klasörünü oraya kopyalayın.)
**Tek bilgisayar:** aynı dosyaları `C:\Windows\PolicyDefinitions\` (ve `tr-TR\`, `en-US\`) altına kopyalayın.

Sonra `gpmc.msc` → GPO'yu düzenle → **Bilgisayar Yapılandırması › İlkeler › Yönetim Şablonları › FoxiDesk**.

**Intune:** *Cihazlar › Yapılandırma › Oluştur › Şablonlar › İçeri aktarılan Yönetim şablonları* ile ADMX + ADML yüklenir
(veya OMA-URI/ayar kataloğu yerine doğrudan kayıt defteri değerleri bir betikle yazılabilir).

### İlke listesi
Hepsi `HKLM\Software\Policies\FoxiDesk` altında **REG_DWORD**. "Yapılandırılmadı" = değer yok = kullanıcının/yerel
yöneticinin ayarı geçerli.

| ADMX adı | Değer adı | Değer | Etkisi |
|---|---|---|---|
| Bu bilgisayara gelen bağlantıları kapat | `DisableIncoming` | 1 = kapalı | Gelen her istek **sorulmadan reddedilir**, denetim kaydına `reject / policy` yazılır, ID yerel ağda duyurulmaz. Kullanıcı başka bilgisayarlara yine bağlanabilir. |
| Katılımsız erişime izin ver | `AllowUnattended` | 0 = yasak, 1 = izinli | 0: yerel yönetici açmış olsa bile katılımsız erişim çalışmaz; yönetici penceresinde kutu kilitli. 1: yerel yönetici açabilir (ilke **kendiliğinden açmaz**; varsayılan kapalı). |
| "Dosya gönderebilir" iznine izin ver | `AllowFileTransfer` | 0 = yasak | Onay penceresinde seçenek gizlenir; izin verilse bile host reddeder. |
| "Dosya alabilir" iznine izin ver | `AllowFileRead` | 0 = yasak | Onay penceresinde gizlenir, oturum sırasında açılamaz. |
| Aynı anda en fazla bağlantı | `MaxViewers` | 1–4 | Kullanıcının seçiminin yerine geçer; Ayarlar'da kilitli. (Servis modu teknik olarak tek oturumdur; ilke onu artırmaz.) |
| Sohbete izin ver | `AllowChat` | 0 = kapalı | Sohbet düğmesi karşı tarafta pasif. |
| Ekranda çizime izin ver | `AllowAnnotation` | 0 = kapalı | Çizim kapalı. |
| Oturum araçlarına izin ver | `AllowSessionTools` | 0 = kapalı | Sistem bilgisi, kilitle, yeniden başlat, MAC — hiçbiri yok. |
| Uzaktan yeniden başlatmaya izin ver | `AllowRemoteRestart` | 0 = kapalı | Yeniden başlatma isteği kullanıcıya bile sorulmadan reddedilir. |
| Bilgisayar adını yerel ağda yayınla | `AllowLanNameBroadcast` | 1 = açık | **Varsayılan KAPALI.** Açılırsa yerel ağ duyurusuna bilgisayar adı eklenir (S6-4: bilgisayar adıyla bağlanma). |

`0/1` dışındaki sayılar "açık" sayılır; `MaxViewers` 4'ten büyükse 4, 0 veya negatifse yok sayılır. Yanlış türde değer
(ör. metin) yapılandırılmamış sayılır.

Kontrol (istemcide, PowerShell):

```powershell
gpupdate /force
Get-ItemProperty HKLM:\Software\Policies\FoxiDesk
```

Programda: **Ayarlar › Güvenlik › Kurum ilkeleri** kartı geçerli ilkeleri listeler.

### Geliştiriciler için: yeni ilke eklemek (S6-3, S6-4 ve sonrası)
1. `app/FoxiDesk.Core/Policy/HostPolicy.cs` → `PolicyNames`'e sabit ekleyin (değer adı = kayıt defteri adı).
2. `HostPolicy`'ye `bool?`/`int?`/`string?` özellik + `Read()`'e bir satır; gerekiyorsa etkin karar özelliği
   (ör. `XAllowed`) ve `Describe()` satırı. Metin ilkeleri için `IPolicySource.GetString` hazırdır (REG_SZ,
   ör. S6-3 "izinli AD grubu").
3. Yaptırımı **host tarafında** yapın (`HostAgent`/`HostSession` veya servis); arayüz yalnızca gösterir.
4. `deploy/gpo/FoxiDesk.admx` + iki ADML'ye ilkeyi ekleyin. `PolicyTests.Policy_names_match_admx` her sabitin ADMX'te
   olduğunu ve her metnin iki dilde tanımlı olduğunu denetler.
5. Bu tabloya satır ekleyin.

Okuyucu: Core'da `IPolicySource` (platformdan bağımsız), Windows'ta `FoxiDesk.Windows.Policy.RegistryPolicySource`
(HKLM, 64 bit görünüm, her çağrıda yeniden okur), kısa yol `HostPolicyReader.Current()`.

---

## 3. Domain kimliği, Olay Günlüğü, adla bağlanma (S6-3, S6-4)

Bu belge BT yöneticileri ve MSI/ADMX işi (S6-1/S6-2) içindir. Ürün adı burada **FoxiDesk** yazılmıştır; marka değişirse
kayıt defteri yolu ve olay kaynağı `brand/brand.json`'daki adla değişir (`Brand.ProductName`).

### 3.1. Grup İlkesi değerleri
Yol: `HKLM\Software\Policies\FoxiDesk` (yalnızca yöneticiler/GPO yazar; servis her denemede okur, yeniden başlatma gerekmez).
Değer yoksa "yapılandırılmamış" sayılır; DWORD `0` = kapalı, sıfırdan farklı her sayı = açık (yukarıdaki genel ilkelerle
aynı kural); yanlış tür (ör. metin) = yapılandırılmamış. 64 bit kayıt defteri görünümü okunur.

| Değer | Tür | Varsayılan | Anlamı |
|---|---|---|---|
| `DomainAuthEnabled` | DWORD | kapalı | 1: domain hesabıyla katılımsız erişim açık; 0: kapalı (yerel ayarı ezer) |
| `DomainAuthGroups` | MULTI_SZ (veya `;`/`,` ile ayrılmış SZ) | — | İzinli grupların **SID**'leri (`S-1-5-21-…-RID`) veya `ALAN\Grup` (SID'e çevrilir). En fazla 32. Geniş gruplar (Domain Users -513, Domain Computers -515, Domain Guests -514, Domain Controllers -516, Everyone, Authenticated Users …) yok sayılır. Yapılandırılmışsa yerel listeyi tamamen ezer |
| `DomainAuthRequireKnownDevice` | DWORD | kapalı | 1: teknisyen cihazı ayrıca katılımsız izin listesinde olmalı |
| `DomainAuthAllowNtlm` | DWORD | kapalı | 1: Kerberos alınamazsa NTLM kabul (host'ta **ve** teknisyen bilgisayarında ayrı ayrı gerekir). Önerilmez (ADR-009) |
| `AllowLanNameBroadcast` | DWORD | kapalı | 1: yerel ağ duyurusunda bilgisayar adı yayınlanır (doğrulanmaz; ID yanında gösterilir) |
| `EventLogEnabled` | DWORD | açık | 0: Olay Günlüğü'ne yazma kapalı (audit.log sürer) |

Kod: değer adları `PolicyNames` (`app/FoxiDesk.Core/Policy/HostPolicy.cs`); okuyucu
`app/FoxiDesk.Windows/Policy/ManagedPolicyRegistrySource.cs`. ADMX'te de aynı adlar vardır (testle denetlenir).

Örnek (yönetici PowerShell):
```powershell
$sid = (New-Object System.Security.Principal.NTAccount('CORP\IT-Destek')).Translate([System.Security.Principal.SecurityIdentifier]).Value
New-Item -Path 'HKLM:\Software\Policies\FoxiDesk' -Force | Out-Null
Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' DomainAuthEnabled 1 -Type DWord
Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' DomainAuthGroups @($sid) -Type MultiString
```

### 3.2. Domain kimliği (S6-3) — ön koşullar
- Kapsam: teknisyen **müşterinin domain'inde/VPN'inde**, DC'ye ulaşabiliyor (Kerberos bileti). İnternet/başka domain
  teknisyenleri için ileride teknisyen sertifikaları gelecek (ADR-009).
- Host: servis kurulu (SYSTEM = bilgisayar hesabı), bilgisayar domain üyesi; SPN `HOST/<ad>.<dns soneki>` AD'de zaten
  kayıtlıdır (ek SPN kaydı gerekmez).
- Teknisyen: domain hesabıyla oturum açmış; uygulamada "Katılımsız bağlan" → "Windows hesabımla bağlan".
- Grup yönetimi: izinli gruba iç içe eklenen her grup yetki alır. Grubu küçük tutun, değişiklikleri denetleyin.
- Hesap devre dışı/gruptan çıkarılınca etki en geç Kerberos bilet ömrü (varsayılan 10 saat) sonra kesinleşir;
  acil durumda teknisyen bilgisayarında `klist purge` veya ilkeden grubu kaldırın (anında).

### 3.3. Olay Günlüğü (S6-4)
- Günlük: **Application**; kaynak: **FoxiDesk** (= `Brand.ProductName`).
- İleti: ilk satır Türkçe özet, ardından `anahtar=değer` satırları: `event, time, session, peer, peerId, fingerprint, user,
  userSid, perms, durationMs, detail`. Yalnızca meta veri; ekran/tuş/pano/dosya içeriği, şifre, belirteç **asla**.
  Denetim karakterleri atılır (sahte satır eklenemez), değer başına en fazla 512 karakter.

#### Olay kimlikleri (KARARLI — SIEM kuralları buna yazılır; bir numara asla başka anlam almaz)
| ID | Düzey | Olay |
|---|---|---|
| 1000 | Bilgi | Servis başladı |
| 1001 | Bilgi | Servis durdu |
| 1100 | Bilgi | Bağlantı isteği (`request`) |
| 1101 | Bilgi | Kabul (`accept`; katılımsızda `detail=unattended`/`unattended_domain`) |
| 1102 | Bilgi | Ret (`reject`) |
| 1103 | Bilgi | Oturum başladı (`start`) |
| 1104 | Bilgi | Oturum bitti (`end`, `durationMs`) |
| 1105 | Bilgi | İzinler değişti (`permissions`) |
| 1110 | Bilgi | Katılımsız istek (`unattended_request`; `detail=domain` domain yolu) |
| 1111 | Bilgi | Katılımsız başarılı (`unattended_ok`; domain yolunda `user`, `userSid`) |
| 1112 | Uyarı | Katılımsız başarısız (`unattended_fail`; `detail` neden kodu, ör. `domain_not_member`, `domain_locked`) |
| 1113 | Bilgi | Cihaz katılımsız izin listesine eklendi (`unattended_allow`) |
| 1120 | Bilgi | Dosya alındı |
| 1121 | Uyarı | Dosya reddedildi |
| 1122 | Bilgi | Dosya gönderildi (indirme) |
| 1123 | Uyarı | Dosya gönderimi başarısız |
| 1124 | Bilgi | Dosya göz atma |
| 1130 | Bilgi | Yeniden başlatma isteği |
| 1131 | Bilgi | Yeniden başlatıldı |
| 1132 | Bilgi | Yeniden başlatma reddedildi |
| 1133 | Bilgi | Kilitle |
| 1134 | Bilgi | Ctrl+Alt+Del |
| 1135 | Bilgi | Sistem bilgisi istendi |
| 1190 | Uyarı | Hata (`error`) |
| 1199 | Bilgi | Diğer (yeni/bilinmeyen olay adı) |

Kod: `app/FoxiDesk.Core/Diagnostics/AuditEventIds.cs` (test: `AuditEventIdsTests`).

#### MSI için kaynak kaydı (S6-1)
Olay kaynağını **MSI kaydeder** (`util:EventSource`) (servis SYSTEM olarak eksikse kendisi de oluşturur; kullanıcı uygulaması
oluşturmaz, kaynak yoksa yalnızca dosyaya yazar). Kayıt defteri:
```
HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Application\FoxiDesk
    EventMessageFile (REG_EXPAND_SZ) = %SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll
```
(`EventLogMessages.dll`, .NET'in `EventLog.WriteEntry` ile yazılan serbest metin iletileri için Windows'la gelen ileti
dosyasıdır; bizim ayrı bir ileti DLL'imiz yok.) WiX: `util:EventSource Log="Application" Name="FoxiDesk"
EventMessageFile="[NETFRAMEWORK40FULLINSTALLROOTDIR64]EventLogMessages.dll"`. Kaldırmada anahtar silinir.

### 3.4. Bilgisayar adıyla bağlanma (S6-4)
- Varsayılan: yerel ağ duyurusunda ad **yok** (W-6). `AllowLanNameBroadcast=1` ile `name` eklenir.
- Ad doğrulanmaz (aynı ağdaki herkes her adı duyurabilir): uygulama adı her zaman ID'nin yanında gösterir, aynı ad
  birden fazla cihazdaysa uyarır, yazılan ad belirsizse ID ile seçtirir. Bağlantıda ID iç TLS'te doğrulanır.
- Teknisyen ID alanına DNS adı veya IP de yazabilir: ad DNS ile çözülür, 45000–45009 denenir, anahtar doğrulanır ve
  türetilen ID gösterilir.
