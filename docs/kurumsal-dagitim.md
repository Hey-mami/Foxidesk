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
