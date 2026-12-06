# Kurumsal dağıtım: Grup İlkesi, Olay Günlüğü, domain kimliği (S6-3, S6-4)

Bu belge BT yöneticileri ve MSI/ADMX işi (S6-1/S6-2) içindir. Ürün adı burada **FoxiDesk** yazılmıştır; marka değişirse
kayıt defteri yolu ve olay kaynağı `brand/brand.json`'daki adla değişir (`Brand.ProductName`).

## 1. Grup İlkesi değerleri
Yol: `HKLM\Software\Policies\FoxiDesk` (yalnızca yöneticiler/GPO yazar; servis her denemede okur, yeniden başlatma gerekmez).
Değer yoksa "yapılandırılmamış" sayılır; DWORD yalnızca `0` veya `1` kabul edilir (başka değer/tür = yapılandırılmamış).

| Değer | Tür | Varsayılan | Anlamı |
|---|---|---|---|
| `DomainAuthEnabled` | DWORD | kapalı | 1: domain hesabıyla katılımsız erişim açık; 0: kapalı (yerel ayarı ezer) |
| `DomainAuthGroups` | MULTI_SZ (veya `;`/`,` ile ayrılmış SZ) | — | İzinli grupların **SID**'leri (`S-1-5-21-…-RID`) veya `ALAN\Grup` (SID'e çevrilir). En fazla 32. Geniş gruplar (Domain Users -513, Domain Computers -515, Domain Guests -514, Domain Controllers -516, Everyone, Authenticated Users …) yok sayılır. Yapılandırılmışsa yerel listeyi tamamen ezer |
| `DomainAuthRequireKnownDevice` | DWORD | kapalı | 1: teknisyen cihazı ayrıca katılımsız izin listesinde olmalı |
| `DomainAuthAllowNtlm` | DWORD | kapalı | 1: Kerberos alınamazsa NTLM kabul (host'ta **ve** teknisyen bilgisayarında ayrı ayrı gerekir). Önerilmez (ADR-009) |
| `LanAnnounceComputerName` | DWORD | kapalı | 1: yerel ağ duyurusunda bilgisayar adı yayınlanır (doğrulanmaz; ID yanında gösterilir) |
| `EventLogEnabled` | DWORD | açık | 0: Olay Günlüğü'ne yazma kapalı (audit.log sürer) |

Kod: `app/FoxiDesk.Windows/Policy/RegistryPolicySource.cs` (değer adları sabit olarak orada). S6-2'nin ADMX şablonu
**aynı adları** kullanmalıdır.

Örnek (yönetici PowerShell):
```powershell
$sid = (New-Object System.Security.Principal.NTAccount('CORP\IT-Destek')).Translate([System.Security.Principal.SecurityIdentifier]).Value
New-Item -Path 'HKLM:\Software\Policies\FoxiDesk' -Force | Out-Null
Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' DomainAuthEnabled 1 -Type DWord
Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' DomainAuthGroups @($sid) -Type MultiString
```

## 2. Domain kimliği (S6-3) — ön koşullar
- Kapsam: teknisyen **müşterinin domain'inde/VPN'inde**, DC'ye ulaşabiliyor (Kerberos bileti). İnternet/başka domain
  teknisyenleri için ileride teknisyen sertifikaları gelecek (ADR-009).
- Host: servis kurulu (SYSTEM = bilgisayar hesabı), bilgisayar domain üyesi; SPN `HOST/<ad>.<dns soneki>` AD'de zaten
  kayıtlıdır (ek SPN kaydı gerekmez).
- Teknisyen: domain hesabıyla oturum açmış; uygulamada "Katılımsız bağlan" → "Windows hesabımla bağlan".
- Grup yönetimi: izinli gruba iç içe eklenen her grup yetki alır. Grubu küçük tutun, değişiklikleri denetleyin.
- Hesap devre dışı/gruptan çıkarılınca etki en geç Kerberos bilet ömrü (varsayılan 10 saat) sonra kesinleşir;
  acil durumda teknisyen bilgisayarında `klist purge` veya ilkeden grubu kaldırın (anında).

## 3. Olay Günlüğü (S6-4)
- Günlük: **Application**; kaynak: **FoxiDesk** (= `Brand.ProductName`).
- İleti: ilk satır Türkçe özet, ardından `anahtar=değer` satırları: `event, time, session, peer, peerId, fingerprint, user,
  userSid, perms, durationMs, detail`. Yalnızca meta veri; ekran/tuş/pano/dosya içeriği, şifre, belirteç **asla**.
  Denetim karakterleri atılır (sahte satır eklenemez), değer başına en fazla 512 karakter.

### Olay kimlikleri (KARARLI — SIEM kuralları buna yazılır; bir numara asla başka anlam almaz)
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

### MSI için kaynak kaydı (S6-1)
Olay kaynağını **kurulum** kaydetmelidir (servis SYSTEM olarak eksikse kendisi de oluşturur; kullanıcı uygulaması
oluşturmaz, kaynak yoksa yalnızca dosyaya yazar). Kayıt defteri:
```
HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Application\FoxiDesk
    EventMessageFile (REG_EXPAND_SZ) = %SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll
```
(`EventLogMessages.dll`, .NET'in `EventLog.WriteEntry` ile yazılan serbest metin iletileri için Windows'la gelen ileti
dosyasıdır; bizim ayrı bir ileti DLL'imiz yok.) WiX: `util:EventSource Log="Application" Name="FoxiDesk"
EventMessageFile="[NETFRAMEWORK40FULLINSTALLROOTDIR64]EventLogMessages.dll"`. Kaldırmada anahtar silinir.

## 4. Bilgisayar adıyla bağlanma (S6-4)
- Varsayılan: yerel ağ duyurusunda ad **yok** (W-6). `LanAnnounceComputerName=1` ile `name` eklenir.
- Ad doğrulanmaz (aynı ağdaki herkes her adı duyurabilir): uygulama adı her zaman ID'nin yanında gösterir, aynı ad
  birden fazla cihazdaysa uyarır, yazılan ad belirsizse ID ile seçtirir. Bağlantıda ID iç TLS'te doğrulanır.
- Teknisyen ID alanına DNS adı veya IP de yazabilir: ad DNS ile çözülür, 45000–45009 denenir, anahtar doğrulanır ve
  türetilen ID gösterilir.
