# Test ortamı kurulumu (SDK gerekmez)

Bu belge, FoxiDesk'i **hiçbir şey derlemeden** iki Windows sanal makinesinde (VM) denemen içindir.
.NET SDK veya Go kurman gerekmez. Hazır dosyaları GitHub'dan indireceksin.

Kısaca düzen şöyle:

```
Senin bilgisayarın (host PC)          VM-A (bağlanan)        VM-B (bağlanılan)
  foxidesk-relay  :8443   <───────────  FoxiDesk.App.exe       FoxiDesk.App.exe
```

- **Relay sunucusu** senin bilgisayarında çalışır. İki uygulamayı buluşturur. İçeriği göremez (uçtan uca şifreli).
- **VM-A** = bağlanan taraf (viewer). **VM-B** = ekranı paylaşılan taraf (host).

> Komutlar **PowerShell** içindir. Başlat menüsüne `PowerShell` yaz ve aç.
> Her kutudaki komutu ayrı ayrı kopyalayıp yapıştır, Enter'a bas.
> `192.168.1.10` gibi örnek değerleri **kendi değerinle** değiştir.

İçindekiler:
1. [Neye ihtiyacın var](#1-neye-ihtiyacın-var)
2. [Dosyaları GitHub'dan indir ve doğrula](#2-dosyaları-githubdan-indir-ve-doğrula)
3. [Relay sunucusunu başlat (host PC)](#3-relay-sunucusunu-başlat-host-pc)
4. [Uygulamayı iki VM'de çalıştır](#4-uygulamayı-iki-vmde-çalıştır)
5. [İlk bağlantı](#5-ilk-bağlantı)
6. [İsteğe bağlı: internet üzerinden test](#6-isteğe-bağlı-internet-üzerinden-test)
7. [Sorun giderme](#7-sorun-giderme)
8. [Kaldırma ve temizlik](#8-kaldırma-ve-temizlik)

---

## 1. Neye ihtiyacın var

- Hyper-V veya VirtualBox kurulu bir Windows bilgisayar.
- En az 16 GB RAM önerilir (her VM'e 4 GB).
- İki Windows 11 VM. İkisi de **senin bilgisayarına ağ üzerinden ulaşabilmeli**.
- GitHub hesabın (repo özel olduğu için indirmede giriş gerekir).

### 1.1 Windows 11 ISO'sunu indir

1. Tarayıcıda şu sayfayı aç: <https://www.microsoft.com/en-us/evalcenter/evaluate-windows-11-enterprise>
2. **ISO – Enterprise** seçeneğini seç, formu doldur.
3. Dil olarak **Türkçe** (veya İngilizce), **64-bit** ISO'yu indir.

Bu sürüm 90 gün ücretsizdir. Test için yeterli.

### 1.2 VM oluştur

Aşağıdakilerden **birini** kullan. İki VM'i de aynı ayarlarla kur: `VM-A` ve `VM-B`.
Her biri: 2 işlemci, 4 GB RAM, 64 GB disk.

**Hyper-V ile:**

1. Hyper-V kapalıysa aç (yönetici PowerShell, sonra bilgisayarı yeniden başlat):
   ```powershell
   Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V -All
   ```
2. **Hyper-V Yöneticisi** → **Yeni** → **Sanal Makine**.
3. **2. Nesil** seç. Ağ: **Default Switch**. ISO dosyasını yükleme kaynağı olarak seç.
4. VM'i oluşturduktan sonra (başlatmadan): VM'e sağ tık → **Ayarlar** → **Güvenlik** →
   **Güvenilir Platform Modülünü Etkinleştir** işaretle. (Windows 11 bunu ister.)
5. VM'i başlat, Windows'u kur.

**VirtualBox ile (7.0 veya üstü):**

1. **Yeni** → ad ver, ISO'yu seç, tür **Windows 11 (64-bit)**. (TPM ve Güvenli Önyükleme kendiliğinden açılır.)
2. VM oluşunca: **Ayarlar** → **Ağ** → Bağdaştırıcı 1: **Köprü Bağdaştırıcısı** (Bridged Adapter).
   Bu sayede VM'ler ev ağına doğrudan bağlanır.
3. VM'i başlat, Windows'u kur. Kurulumdan sonra **Aygıtlar** → **Konuk Eklentileri CD Görüntüsünü Yerleştir**
   ile Konuk Eklentilerini kur (pano ve klasör paylaşımı için).

> **Önemli:** İkinci VM'i klonlayarak yapacaksan, klonu **FoxiDesk'i hiç çalıştırmadan önce** al.
> Aksi halde iki VM aynı cihaz kimliğini taşıyabilir.

### 1.3 Anlık görüntü (snapshot) al

Windows kurulumu bitince, FoxiDesk'i çalıştırmadan önce her VM'in anlık görüntüsünü al.
Bir şey bozulursa bu temiz hâle dönersin.

- Hyper-V: VM'e sağ tık → **Denetim Noktası**.
- VirtualBox: VM seçili → **Anlık Görüntüler** → **Al**.

> Not: VM-B'yi FoxiDesk'i çalıştırdıktan **sonra** eski bir anlık görüntüye döndürürsen, VM-B'nin cihaz kimliği
> değişir. VM-A bir sonraki bağlantıda "CİHAZ KİMLİĞİ DEĞİŞTİ" uyarısı gösterir. Bu durumda bu uyarı beklenir.

---

## 2. Dosyaları GitHub'dan indir ve doğrula

Hazır dosyalar, GitHub Actions her çalıştığında üretilir ve **14 gün** saklanır.
Bu adımları **host PC'de** yap.

1. GitHub'da repo sayfasını aç ve giriş yap.
2. Üstteki **Actions** sekmesine tıkla.
3. Soldan **ci** iş akışını seç.
4. Listede, test edilecek dalın (ör. `faz/2-uygulama`) **en son yeşil (✓)** çalışmasına tıkla.
5. Sayfanın en altında **Artifacts** bölümü var. İkisini de indir:
   - `FoxiDesk-win-x64` → içinde `FoxiDesk.App.exe` ve `SHA256SUMS.txt`
   - `foxidesk-relay` → içinde `foxidesk-relay-windows-amd64.exe`, Linux sürümü ve `SHA256SUMS.txt`
6. İki `.zip` dosyası **İndirilenler** klasörüne iner.

> Relay ve uygulamayı **aynı çalışmadan** indir. Farklı sürümler uyumsuz olabilir.

### 2.1 Zip'leri aç

```powershell
New-Item -ItemType Directory -Force C:\FoxiDeskTest\relay, C:\FoxiDeskTest\app
```

```powershell
Expand-Archive "$env:USERPROFILE\Downloads\foxidesk-relay.zip" -DestinationPath C:\FoxiDeskTest\relay -Force
```

```powershell
Expand-Archive "$env:USERPROFILE\Downloads\FoxiDesk-win-x64.zip" -DestinationPath C:\FoxiDeskTest\app -Force
```

### 2.2 SHA-256 özetini doğrula

Bu kontrol, dosyanın indirirken bozulmadığını gösterir.
(Not: `SHA256SUMS.txt` aynı zip'ten gelir. Yani bu kontrol bozulmayı yakalar, sahte dosyayı değil.
İmzalı sürümler Faz 8'de gelecek.)

Relay klasöründe:

```powershell
cd C:\FoxiDeskTest\relay
```

```powershell
foreach ($satir in Get-Content .\SHA256SUMS.txt) { $beklenen, $dosya = $satir -split '\s+\*?', 2; $gercek = (Get-FileHash $dosya -Algorithm SHA256).Hash.ToLower(); if ($gercek -eq $beklenen) { "TAMAM  $dosya" } else { "HATA!  $dosya" } }
```

Uygulama klasöründe:

```powershell
cd C:\FoxiDeskTest\app
```

```powershell
foreach ($satir in Get-Content .\SHA256SUMS.txt) { $beklenen, $dosya = $satir -split '\s+\*?', 2; $gercek = (Get-FileHash $dosya -Algorithm SHA256).Hash.ToLower(); if ($gercek -eq $beklenen) { "TAMAM  $dosya" } else { "HATA!  $dosya" } }
```

Her satırda **TAMAM** görmelisin. **HATA!** görürsen dosyayı kullanma, yeniden indir.

Tek bir dosyaya elle bakmak istersen:

```powershell
Get-FileHash .\FoxiDesk.App.exe -Algorithm SHA256
```

Çıkan değeri `SHA256SUMS.txt` içindeki satırla karşılaştır (büyük/küçük harf önemli değil).

---

## 3. Relay sunucusunu başlat (host PC)

### 3.1 Başlat

```powershell
cd C:\FoxiDeskTest\relay
```

```powershell
.\foxidesk-relay-windows-amd64.exe -addr :8443 -state .\state
```

- `-addr :8443` → 8443 numaralı TCP portunu dinler.
- `-state .\state` → relay anahtarı, sertifikası ve ID listesi (`ids.json`) bu klasörde tutulur.

Ekranda şuna benzer bir satır çıkar:

```
Relay SPKI SHA-256 pin: 32f7ff1c...b051c8
```

Buradaki **64 karakterlik değer** relay'in **pin**'idir (Ayarlar'da "Relay pini").
Uygulama, doğru relay'e bağlandığını bu değerle anlar.

### 3.2 Pin'i kopyala

1. Pin değerini fareyle seç.
2. **Sağ tıkla.** Seçim panoya kopyalanır.
3. Not Defteri'ni aç, yapıştır, `C:\FoxiDeskTest\app\pin.txt` olarak kaydet.
   Bu dosyayı exe ile birlikte VM'lere taşıyacaksın.

> **Dikkat:** Relay penceresinde **seçim yokken Ctrl+C'ye basma**. Bu, relay'i durdurur.

Pin gizli değildir. Ama **`state` klasörü gizlidir**:
- İçindeki `relay-key.pem` relay'in özel anahtarıdır. **Kimseyle paylaşma, repoya koyma.**
- Bu klasörü silersen yeni anahtar ve **yeni pin** oluşur. O zaman iki VM'de de pin'i güncellemen gerekir.
  Cihaz ID'leri de değişir.

### 3.3 Windows Güvenlik Duvarı

İlk çalıştırmada Windows bir uyarı penceresi gösterebilir:
"Windows Güvenlik Duvarı bu uygulamanın bazı özelliklerini engelledi".

1. **Özel ağlar** kutusunu işaretle.
2. **Erişime izin ver**'e tıkla.

Pencere çıkmadıysa, yanlışlıkla **İptal** dediysen veya VM'ler bağlanamıyorsa,
**yönetici** PowerShell'de şu kuralı ekle. Kural yalnızca senin yerel ağından (ve VM'lerden) gelen bağlantılara izin verir:

```powershell
New-NetFirewallRule -DisplayName "FoxiDesk relay test (TCP 8443)" -Direction Inbound -Protocol TCP -LocalPort 8443 -RemoteAddress LocalSubnet -Profile Any -Action Allow
```

Uyarı penceresinde İptal'e basıldıysa Windows, relay için bir **engelleme** kuralı oluşturmuş olabilir.
Engelleme kuralı izin kuralından önce gelir. Varsa görmek için:

```powershell
Get-NetFirewallRule -Direction Inbound -Action Block | Where-Object DisplayName -like "*foxidesk*"
```

Listelenen kuralları silmek için:

```powershell
Get-NetFirewallRule -Direction Inbound -Action Block | Where-Object DisplayName -like "*foxidesk*" | Remove-NetFirewallRule
```

### 3.4 Bilgisayarının IP adresini bul

```powershell
ipconfig
```

Hangi satıra bakacağın, VM ağına göre değişir:

| VM ağı | Bakılacak bağdaştırıcı | Örnek |
|---|---|---|
| Hyper-V **Default Switch** | `vEthernet (Default Switch)` → **IPv4 Adresi** | `172.20.48.1` |
| VirtualBox **Köprü Bağdaştırıcısı** | Wi-Fi veya Ethernet bağdaştırıcın → **IPv4 Adresi** | `192.168.1.10` |

> Hyper-V Default Switch adresi bilgisayar yeniden başlayınca **değişebilir**. O zaman VM'lerdeki ayarı güncelle.

VM'in içinden relay'e ulaşılabildiğini kontrol et (VM-A ve VM-B'de, kendi IP'nle):

```powershell
Test-NetConnection 192.168.1.10 -Port 8443
```

`TcpTestSucceeded : True` görmelisin. `False` ise relay çalışmıyor, IP yanlış veya güvenlik duvarı engelliyor.

### 3.5 Relay açık kalmalı

Test boyunca relay penceresini **kapatma**. Kapatırsan uygulamalar bağlanamaz.
Relay'i durdurmak için pencerede (seçim yokken) **Ctrl+C**'ye bas.
Tekrar başlatmak için 3.1'deki komutu yeniden çalıştır. Aynı `state` klasörüyle pin **değişmez**.

---

## 4. Uygulamayı iki VM'de çalıştır

Bu adımları **hem VM-A'da hem VM-B'de** yap.

### 4.1 Dosyaları VM'e taşı

`FoxiDesk.App.exe` ve `pin.txt` dosyalarını VM'in içinde `C:\FoxiDeskTest` klasörüne koy. Yollar:

- **Hyper-V:** VM'e **Gelişmiş oturum** ile bağlan (VM penceresi → Görünüm → Gelişmiş Oturum).
  Dosyaları host'ta kopyala (Ctrl+C), VM'de yapıştır (Ctrl+V).
- **VirtualBox:** Konuk Eklentileri kurulu olmalı. **Ayarlar** → **Paylaşılan Klasörler** ile `C:\FoxiDeskTest\app`'i paylaş,
  ya da **Aygıtlar** → **Sürükle ve Bırak** → **Çift Yönlü** yapıp dosyayı sürükle.
- **Ya da:** VM'in içinde tarayıcıyla GitHub'a giriş yap ve 2. bölümdeki gibi indir.

> Hyper-V Gelişmiş oturum, Uzak Masaüstü (RDP) kullanır. **VM-B'yi test ederken** ekran yakalama bu modda
> daha yavaş olabilir (bkz. `TESTING.md` 11.3). Dosyayı kopyaladıktan sonra VM-B'ye **Temel oturum** ile
> geçmek (Görünüm → Gelişmiş Oturum işaretini kaldır) daha gerçekçi sonuç verir.

### 4.2 İlk çalıştırma ve SmartScreen uyarısı

`FoxiDesk.App.exe` dosyasına çift tıkla. Windows şu uyarıyı gösterebilir:

**"Windows kişisel bilgisayarınızı korudu"**

1. **Ek bilgi**'ye tıkla.
2. **Yine de çalıştır**'a tıkla.

Neden? Uygulama henüz **kod imzalı değil**. İmzalama Faz 8'de (dağıtım) yapılacak.
Bu uyarıyı yalnızca **kendi test ortamımızda, SHA-256'sını doğruladığın** dosya için geç.
Bilmediğin bir kaynaktan gelen exe'lerde bunu yapma.

### 4.3 Ayarlar

İlk açılışta ana pencerede "Relay sunucusu ayarlanmamış…" yazar ve **Ayarlar** penceresi açılır. Doldur:

| Alan | Değer |
|---|---|
| Relay sunucusu | Host PC'nin IP adresi (3.4), ör. `192.168.1.10` |
| Port | `8443` (varsayılan) |
| Relay pini | `pin.txt` içindeki 64 karakter |
| Görünen adınız | Karşı tarafta görünecek ad, ör. `VM-A` / `VM-B` |
| Klavye modu | Şimdilik **Fiziksel** kalsın |

**Kaydet**'e bas. Durum önce **"Relay sunucusuna bağlanıyor…"**, birkaç saniye sonra yeşil **"● Çevrimiçi"** olmalı.
"Benim ID'm" altında 9 haneli bir ID çıkar (ör. `482 913 075`).

Ayarlar `%AppData%\FoxiDesk\settings.json` dosyasına kaydedilir.

### 4.4 Komut satırıyla (isteğe bağlı)

Ayarlar penceresi yerine, değerleri komut satırından da verebilirsin. Bu değerler **dosyaya kaydedilmez**,
yalnızca o çalıştırma için geçerlidir:

```powershell
cd C:\FoxiDeskTest
```

```powershell
.\FoxiDesk.App.exe --relay 192.168.1.10:8443 --pin (Get-Content .\pin.txt)
```

Görünen adı da vermek için sona `--name VM-A` ekle.

---

## 5. İlk bağlantı

1. **VM-B'de** "Benim ID'm" altındaki 9 haneli ID'yi not al.
   Durum yeşil **"● Çevrimiçi"** olmalı.
2. **VM-A'da** "Uzak cihaza bağlan" kutusuna bu ID'yi yaz, **Bağlan**'a bas.
3. VM-A'da yeni pencere açılır: **"Onay bekleniyor… Güvenlik kodu: 123 456"**.
4. **VM-B'de** onay penceresi en üstte açılır. Bağlanan cihazın adını ve büyük bir **güvenlik kodu** gösterir.
5. **İki ekrandaki güvenlik kodunu karşılaştır.** Birebir aynı olmalı.
   Gerçek kullanımda bu karşılaştırma telefonda yapılır. Farklıysa **Reddet**.
6. VM-B'de izinleri seç (Kontrol / Pano) ve **Kabul et**'e bas.
   - "Kabul et" düğmesi ilk ~1,5 saniye pasiftir (yanlışlıkla tıklamayı önler).
   - **Enter** tuşu kabul etmez, reddeder. Bu bilerek böyledir.
   - 30 saniye içinde karar verilmezse istek kendiliğinden reddedilir.
7. VM-A'da VM-B'nin ekranı görünür.
8. VM-B'de ekranın üstünde koyu bir **bant** görünür: "FoxiDesk ile bağlı: VM-A · 00:12 · Bağlantıyı kes".
   Bu bant oturum boyunca hep görünür.
9. Bağlantıyı bitirmek için VM-A'da araç çubuğundaki veya VM-B'deki bantta **Bağlantıyı kes**'e bas.

İlk bağlantıda VM-A, VM-B'nin cihaz anahtarını hatırlar. Sonraki bağlantılarda anahtar değişirse uyarır.

Tüm test listesi: [`app/FoxiDesk.App/TESTING.md`](../app/FoxiDesk.App/TESTING.md).
Not: `TESTING.md` 0. bölümdeki derleme adımı yerine bu belgedeki indirilen exe'yi kullanabilirsin.

---

## 6. İsteğe bağlı: internet üzerinden test

Bu bölüm, VM'lerden biri **başka bir evde/ağda** iken test etmek içindir. Yerel testler bitmeden gerekmez.

### 6.1 Modemde port yönlendirme

1. Tarayıcıda modem arayüzünü aç (genelde `192.168.1.1` veya `192.168.0.1`; modemin altındaki etikete bak).
2. **NAT**, **Port Yönlendirme** veya **Sanal Sunucu** menüsünü bul.
3. Yeni kural ekle:
   - Protokol: **TCP**
   - Dış port: **8443**
   - İç IP: host PC'nin IP'si (ör. `192.168.1.10`)
   - İç port: **8443**
4. Kaydet.

Host PC'nin IP'si değişmesin diye modemde bu bilgisayar için **DHCP rezervasyonu** (sabit IP) yapman iyi olur.

### 6.2 Güvenlik duvarı

3.3'teki kural yalnızca yerel ağa izin verir. İnternetten gelen bağlantı için ayrı bir kural gerekir (**yönetici** PowerShell):

```powershell
New-NetFirewallRule -DisplayName "FoxiDesk relay test (internet)" -Direction Inbound -Protocol TCP -LocalPort 8443 -Profile Private -Action Allow
```

Bu kural, ev ağın **Özel** ağ olarak ayarlıysa çalışır (Ayarlar → Ağ ve İnternet → ağın → Ağ profili türü: **Özel**).

### 6.3 Dış IP adresin

Uzaktaki VM'de **Relay sunucusu** alanına evinin **dış (genel) IP adresini** yaz.
Bunu modem arayüzünün durum sayfasında "WAN IP" / "İnternet IP" olarak görebilirsin.

Dikkat edilecekler:
- Ev internet IP'leri genelde **dinamiktir**. Modem yeniden başlayınca değişebilir. O zaman uzaktaki ayarı güncelle.
- Modemdeki WAN IP, internetteki IP'nden farklıysa (operatör **CGNAT** kullanıyorsa) port yönlendirme **çalışmaz**.
  Bu durumda internet testi için relay'i bir sunucuya (VPS) kurmak gerekir (bkz. `relay/README.md`).
- Aynı ev ağındaki bir VM'den dış IP'ye bağlanmak bazı modemlerde çalışmaz. Gerçek testi dışarıdan yap.

### 6.4 Güvenlik notu

- Port yönlendirmeyi **yalnızca test süresince** açık tut.
- Test bitince **modemdeki kuralı sil** ve güvenlik duvarı kuralını kaldır:
  ```powershell
  Remove-NetFirewallRule -DisplayName "FoxiDesk relay test (internet)"
  ```
- Relay içerik göremez, yalnızca meta veri (IP, ID, süre, bayt sayısı) loglar. Hız sınırları vardır.
  Yine de internete açık her port bir saldırı yüzeyidir.
- Bağlanmak her zaman VM-B'deki onay penceresinden geçer. Tanımadığın bir istek gelirse **Reddet**.

---

## 7. Sorun giderme

### 7.1 Mesajlar

| Gördüğün mesaj | Nerede | Olası neden | Çözüm |
|---|---|---|---|
| "Relay sunucusu ayarlanmamış. Lütfen Ayarlar'dan relay sunucusunu ve pinini girin." | Ana pencere | Ayarlar boş veya eksik | **Ayarlar**'ı aç, 4.3'teki alanları doldur |
| "Relay sunucusuna bağlanıyor…" | Ana pencere | İlk deneme sürüyor. Relay'e ulaşılamıyorsa en geç ~15 sn içinde kırmızı bir hata mesajına döner | Bekle; kırmızı mesaj çıkarsa aşağıdaki ilgili satıra bak. 15 sn'den uzun sürerse `app.log`'u gönder (7.2) |
| Kırmızı "… Arka planda yeniden deneniyor…" | Ana pencere | Bu bilgisayar relay'e kayıt olamıyor; mesajın ilk satırı nedeni söyler (aşağıdaki satırlarla aynı metinler) | İlgili satırdaki çözümü uygula. Uygulama arka planda denemeyi sürdürür; sorun düzelince kendiliğinden "● Çevrimiçi" olur |
| "Relay sunucusuyla bağlantı koptu, yeniden bağlanılıyor…" | Ana pencere | Relay kapandı, ağ koptu veya host PC'nin IP'si değişti | Relay'i yeniden başlat (3.1). IP değiştiyse Ayarlar'ı güncelle |
| "Relay sunucusuna ulaşılamadı. Relay'in çalıştığını, adresi/portu ve güvenlik duvarını kontrol edin." | Bağlantı penceresi veya ana pencere (kırmızı) | Relay çalışmıyor, IP/port yanlış, güvenlik duvarı engelliyor (`app.log`: `kod=unreachable`) | Relay penceresi açık mı bak. VM'de `Test-NetConnection` (3.4) dene. Port `8443` mü? |
| "Relay sunucusuyla bağlantı kurulamadı veya koptu. Relay adresini ve portunu kontrol edin." | Bağlantı penceresi veya ana pencere (kırmızı) | Bağlantı kuruldu ama hemen koptu: adreste relay değil başka bir program dinliyor, ya da ağ koptu (`kod=io`) | Ayarlar'daki adres/port relay'in adresi mi kontrol et; relay'i yeniden başlat |
| "Relay sunucusu veya karşı cihaz zamanında yanıt vermedi." / ana pencerede "Relay sunucusu zamanında yanıt vermedi." | Bağlantı penceresi / ana pencere | Relay bağlantıyı kabul etti ama yanıt vermedi **veya** (bağlantı penceresinde) VM-B yanıt vermedi | Relay'i yeniden başlat. Sonra VM-B'de uygulamanın açık ve "Çevrimiçi" olduğuna bak |
| "Relay sunucusunun kimliği doğrulanamadı. Ayarlardaki relay pinini kontrol edin." | Bağlantı penceresi veya ana pencere (kırmızı) | Pin yanlış yazıldı **veya** relay'in `state` klasörü silindi (yeni pin oluştu) **veya** başka bir sunucuya bağlanıyorsun | Relay penceresindeki pin'i yeniden kopyala, **iki VM'de de** Ayarlar'a yapıştır |
| "Cihaz çevrimiçi değil." | Bağlantı penceresi | ID yanlış yazıldı **veya** VM-B'de uygulama kapalı / "Çevrimiçi" değil | ID'yi kontrol et. VM-B'de durum yeşil mi bak |
| "Çok fazla deneme yapıldı. Lütfen biraz bekleyip tekrar deneyin." | Bağlantı penceresi | Relay'in hız sınırı (kısa sürede çok fazla bağlantı denemesi) | 1–2 dakika bekle, tekrar dene |
| "Cihaz şu anda meşgul. Daha sonra tekrar deneyin." | Bağlantı penceresi | VM-B'de zaten açık bir oturum veya bekleyen bir istek var | Diğer oturumu kapat, tekrar dene |
| "Karşı taraf bağlantıyı reddetti." | Bağlantı penceresi | VM-B'de **Reddet**/Enter/çarpıya basıldı veya 30 sn doldu. Art arda 3 retten sonra VM-B istekleri 10 dk sessizce reddeder | Tekrar dene ve VM-B'de **Kabul et**'e bas. 3 ret sınırına takıldıysan VM-B'de uygulamayı kapatıp aç |
| "Relay sunucusunun sürümü uyumsuz. Uygulamayı güncelleyin." | Bağlantı penceresi | Relay ve uygulama farklı çalışmalardan indirildi | İkisini de **aynı** Actions çalışmasından indir (bölüm 2) |
| "Karşı cihazla güvenli bağlantı kurulamadı." | Bağlantı penceresi | İki cihaz arasındaki şifreli bağlantı kurulamadı | İki VM'deki `app.log` dosyasını geliştiriciye gönder (7.2) |
| "Karşı cihaz beklenmeyen veri gönderdi." | Bağlantı penceresi | Uygulama sürümleri uyumsuz veya karşı taraf protokole uymadı | İki VM'de de **aynı** Actions çalışmasının uygulamasını kullan; olmazsa `app.log` gönder |
| "Bağlantı hatası (…)." | Bağlantı penceresi | Beklenmeyen bir hata kodu | İki VM'deki `app.log` dosyasını geliştiriciye gönder (7.2); kod orada "Bağlantı kurulamadı: kod=…" satırında |
| "Bağlanılamadı. Ağ bağlantınızı ve ayarları kontrol edin (ayrıntı: app.log)." | Bağlantı penceresi | Beklenmeyen bir ağ hatası | Ayarları kontrol et; olmazsa `app.log` gönder |
| **"⚠ CİHAZ KİMLİĞİ DEĞİŞTİ"** penceresi | VM-A | VM-B'nin cihaz anahtarı değişti: VM-B eski anlık görüntüye döndü, anahtar silindi, Windows yeniden kuruldu… **veya** biri araya girmeye çalışıyor | Bunu sen yapmadıysan **İptal**. Sen yaptıysan "Riski anlıyorum…" kutusunu işaretle → **Yeni anahtara güven ve bağlan** |
| "Lütfen 9 haneli bir ID girin (ör. 482 913 075)." | Ana pencere | ID eksik veya yanlış | 9 haneyi gir; boşluklar önemli değil |
| "Kendi cihazınıza bağlanamazsınız." | Ana pencere | Kendi ID'ni yazdın | Karşı VM'in ID'sini yaz |
| "FoxiDesk zaten çalışıyor." | Açılışta | Uygulama zaten açık | Açık pencereyi kullan (görev çubuğuna bak) |
| "Pin tam olarak 64 onaltılık karakter (0-9, a-f) olmalı." | Ayarlar | Pin eksik/fazla kopyalandı | `pin.txt`'deki değerin tamamını yapıştır, başında/sonunda başka yazı olmasın |
| "--relay biçimi: sunucu:port …" / "--pin 64 karakterlik …" / "Bilinmeyen parametre: …" | Açılışta | Komut satırı yanlış | 4.4'teki komutu aynen kullan |
| "Cihaz kimliği oluşturulamadı. Ayrıntı için app.log dosyasına bakın." | Açılışta | Windows anahtar deposuna erişilemedi | `app.log` dosyasını gönder |
| "Bağlantı kabul etme başlatılamadı. …" | Ana pencere | Ekran paylaşımı tarafı başlatılamadı | Uygulamayı yeniden başlat; olmazsa `app.log` gönder |

### 7.2 Log dosyaları

| Dosya | Yer | İçerik |
|---|---|---|
| Uygulama logu | `%AppData%\FoxiDesk\app.log` (büyüyünce eskisi `app.log.1` olur) | Hatalar ve olaylar |
| Denetim logu | `%ProgramData%\FoxiDesk\audit.log` (yazılamazsa `%AppData%\FoxiDesk\audit.log`) | Bağlantı isteği / kabul / ret / başlangıç / bitiş |
| Relay çıktısı | Relay'in PowerShell penceresi | Bağlantı meta verisi (IP, ID, süre) |

Klasörü açmak için (VM'de):

```powershell
explorer "$env:APPDATA\FoxiDesk"
```

Loglarda ekran görüntüsü, tuş vuruşu, pano içeriği veya parola **bulunmaz**.

### 7.3 Geliştiriciye ne gönderilir

- **İki VM'deki** `app.log` dosyaları (ve varsa `app.log.1`).
- Relay penceresinin son satırlarının ekran görüntüsü veya metni.
- Ne yaptın, ne bekledin, ne oldu (varsa `TESTING.md` adım numarası, ör. "2.11").
- Saat (loglarda aramak için).
- Ekrandaki hata mesajının ekran görüntüsü.

**Gönderme:** `state` klasörü ve içindeki `relay-key.pem`.

---

## 8. Kaldırma ve temizlik

### 8.1 Her VM'de

Önce uygulamayı kapat (oturum açıksa önce **Bağlantıyı kes**).

1. Exe'yi ve test klasörünü sil:
   ```powershell
   Remove-Item -Recurse -Force C:\FoxiDeskTest
   ```
2. Ayarlar, loglar, bilinen cihazlar ve sertifika önbelleğini sil:
   ```powershell
   Remove-Item -Recurse -Force "$env:APPDATA\FoxiDesk"
   ```
3. Denetim logunu sil (**yönetici** PowerShell gerekebilir):
   ```powershell
   Remove-Item -Recurse -Force "$env:ProgramData\FoxiDesk"
   ```
4. Cihaz anahtarını sil. Anahtar Windows'un anahtar deposunda (CNG) `FoxiDesk-Device` adıyla, **kullanıcıya özel** tutulur.
   Silinince bu VM'in cihaz kimliği kalıcı olarak gider (sonraki çalıştırmada yeni kimlik ve yeni ID oluşur):
   ```powershell
   if ([System.Security.Cryptography.CngKey]::Exists("FoxiDesk-Device")) { [System.Security.Cryptography.CngKey]::Open("FoxiDesk-Device").Delete(); "Anahtar silindi." } else { "Anahtar yok." }
   ```

> Ürün adı değişirse klasör ve anahtar adları da değişir (`<ÜrünAdı>`, `<ÜrünAdı>-Device`).

En kolay yol: VM'i 1.3'te aldığın **temiz anlık görüntüye geri döndürmek**.

### 8.2 Host PC'de

1. Relay penceresinde **Ctrl+C** ile relay'i durdur.
2. Güvenlik duvarı kurallarını kaldır (**yönetici** PowerShell):
   ```powershell
   Remove-NetFirewallRule -DisplayName "FoxiDesk relay test (TCP 8443)"
   ```
   ```powershell
   Remove-NetFirewallRule -DisplayName "FoxiDesk relay test (internet)"
   ```
   ("Kural bulunamadı" hatası, o kuralı hiç eklemediysen normaldir.)
3. Uyarı penceresinden oluşan relay kurallarını da kaldır:
   ```powershell
   Get-NetFirewallRule -Direction Inbound | Where-Object DisplayName -like "*foxidesk-relay*" | Remove-NetFirewallRule
   ```
4. Modemde port yönlendirme yaptıysan **kuralı sil**.
5. Relay klasörünü sil. **Dikkat:** `state` klasörü de silinir; sonra yeni pin ve yeni ID'ler oluşur.
   ```powershell
   Remove-Item -Recurse -Force C:\FoxiDeskTest
   ```

---

## 9. Servis modu (S4-2): oturum açma ekranı, UAC, katılımsız erişim

Servis kurulunca bağlantıları **Windows servisi** (SYSTEM) kabul eder: oturum açma ekranı ve UAC penceresi uzaktan
görülebilir/kontrol edilebilir. Onay paneli ve üstteki bant yine kullanıcının ekranında görünür. **Katılımsız erişim kurulumdan
sonra da KAPALIDIR.** Elle test adımları: `docs/SERVIS-TEST.md`.

### 9.1 Kurulum (servis kurulacak bilgisayarda, yönetici)

1. Actions → Artifacts → **FoxiDesk-Service-win-x64** → zip'i bir klasöre açın.
   (Tek dosyalı `FoxiDesk-Desktop-win-x64` ile servis kurulamaz: servis exe'si içinde yok.)
2. Başlat → "cmd" → sağ tık → **Yönetici olarak çalıştır**, sonra:
   ```bat
   cd /d "%USERPROFILE%\Downloads\FoxiDesk-Service-win-x64"
   FoxiDesk.exe --install-service
   ```
   - Dosyalar `C:\Program Files\FoxiDesk`'e kopyalanır (yalnızca yöneticinin yazabildiği yer), servis "FoxiDesk Servisi" adıyla
     **LocalSystem / otomatik başlatma / çökerse yeniden başlatma** ile kaydedilir ve başlatılır.
   - "Uzaktan Ctrl+Alt+Del…" sorusu: **Evet** = `SoftwareSASGeneration` ilkesi servisler için açılır (Ctrl+Alt+Del düğmesi için gerekli).
   - Sessiz kurulum: `FoxiDesk.exe --install-service --quiet` (Ctrl+Alt+Del ile: `--allow-sas` ekleyin).
3. Ayarlar ve denetim kaydı: `%ProgramData%\FoxiDesk\Service\` (yalnızca SYSTEM + Administrators). Herkesin okuyabildiği durum
   dosyası: `%ProgramData%\FoxiDesk\ServiceStatus\status.json` (ID, mod; sır içermez).
4. Yerel ağ modunda (varsayılan) gelen bağlantılar için güvenlik duvarı kuralı (yönetici PowerShell):
   ```powershell
   New-NetFirewallRule -DisplayName "FoxiDesk servis (LAN)" -Direction Inbound -Program "C:\Program Files\FoxiDesk\FoxiDesk.Service.exe" -Action Allow -Profile Private
   ```
5. Relay modu: `%ProgramData%\FoxiDesk\Service\service.json` dosyasını yönetici olarak düzenleyin
   (`"mode":"relay","relayHost":"…","relayPort":8443,"relayPin":"<64 hex>"`); servis birkaç saniye içinde yeniden bağlanır.

### 9.2 Katılımsız erişimi açma (isteğe bağlı, yönetici)

1. `FoxiDesk.exe` → **Ayarlar › Güvenlik › Katılımsız erişim** → **Yönet… (yönetici)** (UAC sorar).
2. Önce izin verilecek cihaz gerekir: o cihazdan normal (onaylı) bağlanın ve onay panelinde
   **"Bu cihaza katılımsız erişim izni ver"**i işaretleyin (ya da yönetici penceresine parmak izini elle girin).
3. Yönetici penceresinde **Katılımsız erişimi aç** + en az 12 karakterlik şifre (iki kez) → **Kaydet**.
4. Bağlanan tarafta: Bağlan sayfasında **"Katılımsız bağlan"** → şifre → Bağlan. Şifre saklanmaz.
5. 3 yanlış denemeden sonra her denemede bekleme ikiye katlanır, 10 yanlışta 1 saat kilit (yönetici penceresinde "Kilidi sıfırla").

### 9.3 Kaldırma (yönetici)

```bat
cd /d "%USERPROFILE%\Downloads\FoxiDesk-Service-win-x64"
FoxiDesk.exe --uninstall-service --purge
```
`--purge` servis kimliğini (makine anahtarı `FoxiDesk-ServiceDevice`), ayarları ve denetim kaydını da siler; yazılmazsa yalnızca servis ve
`Program Files\FoxiDesk` kaldırılır. Ctrl+Alt+Del ilkesi geri alınmaz (gerekirse `docs/SERVIS-TEST.md` §5).
