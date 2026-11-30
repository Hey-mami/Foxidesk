# FoxiDesk — Teknik Araştırma ve Uygulama Rehberi

> **Bu dosya ne?** `PLAN.md` projenin *ne* ve *neden* sorularını cevaplar. Bu dosya ise her fazın **nasıl yapılacağını** anlatır: hangi Windows/Go API'leri kullanılacak, kod iskeletleri, bilinen tuzaklar, testler ve kaynaklar.
> **Claude Code için:** Bir faza başlamadan önce o fazın bölümünü oku. Burada yazan bir kararı değiştirmek istiyorsan önce kullanıcıya sor ve gerekirse bir ADR yaz.
> Araştırma tarihi: **30 Kasım 2026.** Sürümler ve yasal bilgiler zamanla değişebilir. Her fazın başında ilgili kaynağı yeniden kontrol et.

---

## İçindekiler
0. [Araştırmanın değiştirdiği kararlar](#0-araştırmanın-değiştirdiği-kararlar)
1. [Teknoloji yığını ve sürümler](#1-teknoloji-yığını-ve-sürümler)
2. [Yol haritası ve takvim](#2-yol-haritası-ve-takvim)
3. [Birlikte nasıl çalışacağız](#3-birlikte-nasıl-çalışacağız)
4. Fazlar: [0](#faz-0--hazırlık) · [1](#faz-1--relay-sunucusu) · [2](#faz-2--ekranı-görme) · [3](#faz-3--kontrol) · [4](#faz-4--güvenlik-sertleştirme) · [5](#faz-5--servis-modu-katılımsız-erişim-dosya-transferi) · [6](#faz-6--kontrol-düzlemi) · [7](#faz-7--performans) · [8](#faz-8--dağıtım-güncelleme-imzalama) · [9](#faz-9--şirket-hukuk-para) · [10](#faz-10--beta--v10)
5. [Kaynaklar](#kaynaklar)

---

## 0. Araştırmanın değiştirdiği kararlar

| # | Bulgu | Plana etkisi |
|---|---|---|
| 1 | **.NET 8 desteği 10 Kasım 2026'da bitti.** .NET 10 LTS, Kasım 2028'e kadar destekleniyor. | Proje **.NET 10** ile başlar. PLAN'daki ".NET 8" ifadeleri ".NET 10" olarak okunmalı. |
| 2 | Go'nun güncel sürümü **1.26**. `crypto/tls`, hibrit **post-kuantum** anahtar değişimini (ML-KEM) varsayılan olarak açıyor. | Relay TLS'i, karşı taraf destekliyorsa kendiliğinden kuantum sonrası korumalı olur. Ek bir iş gerekmez. |
| 3 | Windows 10'un TLS katmanı (SChannel) **TLS 1.3'ü resmi olarak desteklemiyor**. Windows 11'de 1.3 var ve son güncellemelerle ML-KEM hibrit desteği de geldi (yalnızca TLS 1.3'te). | İç TLS'te en düşük sürüm 1.2 olur, sürüm seçimi işletim sistemine bırakılır. İki Windows 11 makine kendiliğinden 1.3 kullanır. |
| 4 | .NET'teki **QUIC** yalnızca Windows 11 / Server 2022 ve sonrasında çalışıyor. | Faz 7'de doğrudan bağlantı **TCP** ile yapılır. QUIC ileride, Windows 11'e özel bir seçenek olabilir. |
| 5 | Oturum açma ve UAC ekranları (güvenli masaüstü) **yalnızca LocalSystem** tarafından yakalanabilir. Masaüstü değişince DXGI yakalama nesnesi geçersiz olur. | Faz 5'te "kullanıcı oturumunda SYSTEM olarak çalışan ajan" mimarisi kullanılır. Bazı açık kaynak projelerin yaptığı gibi **UAC'yi kapatmak yasaktır.** |
| 6 | `SendSAS` (Ctrl+Alt+Del), servis içinden çalışır ve `SoftwareSASGeneration` ilkesinin açık olmasını gerektirir. | Kurulum sırasında kullanıcıya sorulur. Açık değilse viewer'daki düğme pasif kalır. |
| 7 | `uiAccess` (yönetici pencerelerine girdi gönderme izni) imzalı exe ve Program Files konumu gerektirir. Microsoft bunu yalnızca erişilebilirlik araçları için önerir. | **Kullanılmaz.** Yönetici pencereleri sorunu Faz 5'teki SYSTEM ajanıyla çözülür. |
| 8 | Haziran 2023'ten beri kod imzalama anahtarlarının donanımda (HSM) tutulması zorunlu. 2024'ten beri EV sertifikası SmartScreen itibarını anında vermiyor. Azure Artifact Signing, **bireyler için yalnızca ABD/Kanada'da**, şirketler için sınırlı ülkelerde kullanılabiliyor (listelerde Türkiye görünmüyor). | Faz 8'de klasik bir sertifika otoritesinden **OV sertifikası + bulut HSM/token** alınır. EV'ye ekstra para ödemeye gerek yok. |
| 9 | **AnyDesk, Şubat 2024'te** üretim sistemlerine sızılması üzerine kod imzalama sertifikasını iptal etmek ve tüm şifreleri sıfırlamak zorunda kaldı. | Güvenlik kuralı 8 (imza anahtarları) somut bir örneğe dayanıyor. Faz 10'daki olay müdahale planı bu senaryoyu içerir. |
| 10 | **KVKK:** 2024'ten beri yurt dışına veri aktarımında standart sözleşme imzalanması ve **5 iş günü içinde Kurul'a bildirim** zorunlu. Bildirmemenin 2026'daki cezası 90.308 TL ile 1.806.377 TL arası. | Sunucular **Türkiye'de** tutulur. Dikkat: Yurt dışındaki bir e-posta veya analitik hizmeti kullanmak da "aktarım" sayılır. |
| 11 | **Genç girişimci istisnası** (GVK mükerrer 20): 29 yaşından önce ilk kez mükellef olan gerçek kişiler, 3 yıl boyunca kazançlarının yılda 400.000 TL'lik kısmı (2026) için gelir vergisi ödemez. Yalnızca **şahıs şirketleri** yararlanabilir. | Faz 9'da limited şirket yerine **şahıs şirketiyle** başlamak mantıklı olabilir. Mali müşavirle teyit edilmeli. |
| 12 | **WiX Toolset** (MSI üretici), v6'dan beri gelir elde eden projelerden "Open Source Maintenance Fee" adlı bir ücret istiyor. v7'de yıllık 10.000 $ gelirin altında muafiyet var. | Faz 8'de MSI için WiX v7 kullanılır, gelir eşiği aşılınca ücret ödenir. Ücret bütçeye yazılır. |
| 13 | WinForms uygulamaları **Native AOT ile derlenemiyor** ve küçültme (trimming) desteği eksik. Kendi içinde çalışan (self-contained) tek exe büyük oluyor (onlarca MB). | Normal uygulama için kabul edilebilir. QuickSupport exe'sinin küçük olması gerekirse ileride WinForms'suz, Native AOT ile derlenen ayrı bir sürüm yazılır (Aşama 4). |
| 14 | NAT delme (hole punching) başarısı, ölçümlerde TCP ve UDP için benzer çıkıyor (~%64–70). | Doğrudan bağlantıda önce **aynı LAN** desteklenir (en kolay ve en büyük kazanç), sonra TCP ile NAT delme. Hiçbiri olmazsa relay kullanılır. |
| 15 | Yazılım girişimleri için TÜBİTAK BiGG (1812) ve KOSGEB destekleri var. | Faz 9'da başvuru seçenekleri değerlendirilir (zorunlu değil). |

---

## 1. Teknoloji yığını ve sürümler

| Alan | Seçim | Not |
|---|---|---|
| Relay ve kontrol düzlemi | **Go 1.26** | Yalnızca standart kütüphane. İstisnalar ADR ile yapılır (ör. SQLite). |
| Masaüstü uygulaması | **.NET 10 (LTS)**, C#, WinForms | `net10.0-windows` |
| Protokol çekirdeği | `FoxiDesk.Core` → **`net10.0`** (platformdan bağımsız) | Testler Linux'ta da çalışır. Claude, bulut ortamında bu kodu derleyip test edebilir. |
| Windows API erişimi | **Microsoft.Windows.CsWin32** (Microsoft, MIT) | Yalnızca kullandığın Win32 ve COM imzalarını üretir (DXGI, D3D11, SendInput, WTS…). |
| Servis altyapısı | Microsoft.Extensions.Hosting.WindowsServices (MIT) | Faz 5 |
| Test | xUnit (Apache-2.0) | |
| Görüntü kodlama | GDI+ JPEG → (gerekirse) WIC → Media Foundation H.264 | **ImageSharp kullanılmaz** (ticari kullanımda lisans ücreti gerektirebilir). |
| MSI | WiX Toolset v7 | OSMF ücreti (bkz. bulgu 12) |
| Hedef sistemler | Windows 10 22H2 ve Windows 11 (x64) | ARM64 sonra |

**Bağımlılık listesi (ADR-006 kapsamında baştan onaylı):** `Microsoft.Windows.CsWin32`, `Microsoft.Extensions.Hosting.WindowsServices`, `xunit` (+ runner). Bunların dışındaki her paket için ADR yazılır.

---

## 2. Yol haritası ve takvim

Haftada ~4 akşam çalışma varsayılmıştır. **Yeni başlayan biri için tahminleri 1,5 ile çarp.** Bu oran gerçekçi bir tampon sağlar.

| Aşama | Fazlar | Sürüm | Akşam | Takvim (×1,5 ile) |
|---|---|---|---|---|
| **1 — Temel** | 0 Hazırlık · 1 Relay · 2 Ekran · 3 Kontrol · 4 Güvenlik | v0.1 | ~24 | ~2–2,5 ay |
| **2 — Ürün çekirdeği** | 5 Servis/katılımsız/dosya · 6 Kontrol düzlemi · 7 Performans · 8 Dağıtım | v0.5 | ~31 | ~3 ay |
| **3 — Ticari** | 9 Şirket/hukuk (Aşama 2 ile paralel) · 10 Beta → v1.0 | v1.0 | — | 2–3 ay |
| **4 — Büyüme** | NAT delme, küçük QuickSupport, macOS viewer, oturum kaydı, entegrasyonlar | v1.x | — | — |

**Toplam:** v1.0'a kadar gerçekçi olarak **8–10 ay**.

```
Ay:   1    2    3    4    5    6    7    8    9   10
      [F0][F1─][F2────][F3─][F4]
                              [F5───][F6─────][F7───][F8─]
                     [F9: şirket, marka, KVKK ── paralel ──────]
                                                       [F10 beta ──────]
```

Kod dışı işler **ilk haftada başlar**, çünkü uzun sürerler: iş sözleşmesinin kontrolü, TÜRKPATENT marka araştırması.

---

## 3. Birlikte nasıl çalışacağız

**İş bölümü**
| Ben (Claude Code) | Sen |
|---|---|
| Kodu yazarım, Go testlerini ve `FoxiDesk.Core` testlerini (Linux'ta) çalıştırırım, PR açarım | Windows VM'lerinde uygulamayı çalıştırıp test adımlarını uygularsın |
| Her fazın sonunda güvenlik özeti ve test listesi veririm | Sonuçları (ekran görüntüsü, hata mesajı) bana iletirsin |
| Belirsizlikte sorarım | Kararları verirsin |

**Neden `FoxiDesk.Core` platformdan bağımsız?** Bulut ortamım Linux. Ekran yakalama ve klavye kodunu orada çalıştıramam, ama protokol, şifreli kanal ve çerçeveleme kodunu orada test edebilirim. Windows'a özel kod `FoxiDesk.Windows` projesine konur ve GitHub Actions'taki Windows runner'ında test edilir.

**Faz akışı**
1. Sen: `Faz N'ye başla.` yazarsın.
2. Ben: Bu dosyadaki ilgili bölümü okur, işi madde madde özetler ve onayını beklerim.
3. Ben: `faz/N-ad` branch'inde kodu yazar, testleri çalıştırır, PR açarım.
4. Sen: Test adımlarını VM'lerde uygularsın.
5. Birlikte: `/code-review`, `/security-review`, birleştirme, `CHANGELOG` ve `NEXT.md` güncellemesi.

---

## FAZ 0 — Hazırlık
**Süre:** 1–2 akşam · **Sonuç:** Repo iskeleti + yeşil CI

### 0.1 Senin bilgisayarına kurulacaklar (Windows, PowerShell)
```powershell
winget install --id Git.Git -e
winget install --id Microsoft.DotNet.SDK.10 -e
winget install --id GoLang.Go -e
winget install --id Microsoft.VisualStudioCode -e
winget install --id GitHub.cli -e
```
Kurulumdan sonra terminali kapatıp aç ve kontrol et:
```powershell
dotnet --version
go version
git --version
```

### 0.2 Test VM'leri
- **Windows Pro'daysan:** Hyper-V'yi aç: `Denetim Masası → Windows özelliklerini aç veya kapat → Hyper-V`
- **Windows Home'daysan:** VirtualBox kullan.
- **İşletim sistemi:** Microsoft Evaluation Center'dan **Windows 11 Enterprise Evaluation** ISO'sunu indir (90 gün ücretsiz, ürün anahtarı gerekmez). Süre dolunca yeni bir VM kurulur. Kurulumdan hemen sonra bir **checkpoint/snapshot** al, böylece her test temiz bir sistemde başlar.
- **VM-A ("teknisyen"):** TR-Q klavye, %100 ölçek
- **VM-B ("müşteri"):** TR-Q klavye, **%150 ölçek** (DPI hatalarını yakalamak için). İleride bir de EN-US klavyeli VM eklenebilir.
- İki VM aynı sanal ağda olmalı (Hyper-V'de "Default Switch" yeterli).
- İşyeri ESXi'si **kullanılmaz.**

### 0.3 Repo iskeleti (bunu ben oluşturacağım)
```
foxidesk/
├── global.json                 ← .NET SDK sürümü sabitlenir
├── Directory.Build.props       ← ortak .NET ayarları
├── FoxiDesk.sln
├── app/
│   ├── FoxiDesk.Core/          (net10.0)          protokol, kimlik, güvenli kanal
│   ├── FoxiDesk.Windows/       (net10.0-windows)  yakalama, girdi, pano, DPAPI
│   ├── FoxiDesk.App/           (net10.0-windows)  WinForms arayüzü
│   └── FoxiDesk.Tests/         (net10.0)
├── relay/   (go.mod: module foxidesk/relay, go 1.26)
├── brand/brand.json
├── docs/ (protocol.md, adr/, threat-model.md, test-plan.md, NEXT.md)
└── .github/workflows/ci.yml
```

`Directory.Build.props`:
```xml
<Project>
  <PropertyGroup>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <AnalysisLevel>latest-recommended</AnalysisLevel>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <EnableWindowsTargeting>true</EnableWindowsTargeting> <!-- Linux'ta da derlenebilsin -->
  </PropertyGroup>
</Project>
```

`brand/brand.json` derleme sırasında `FoxiDesk.Core` projesine gömülü kaynak olarak eklenir ve `Brand.ProductName` gibi özelliklerle okunur. Kodun hiçbir yerinde ürün adı elle yazılmaz.

### 0.4 CI (`.github/workflows/ci.yml`) — özet
- **go işi** (ubuntu): `go vet ./...` → `go test -race ./...`
- **dotnet-core işi** (ubuntu): `dotnet test app/FoxiDesk.Tests`
- **windows işi** (windows-latest, **yalnızca PR'da**): `dotnet build -c Release` + Windows testleri
- Özel repolarda Windows dakikaları 2 kat sayılır. Ücretsiz kotayı aşmamak için Windows işi yalnızca PR'larda çalışır.

### 0.5 GitHub ayarları
- Özel repo oluştur → `Settings → Branches → main` için koruma kuralı ekle: PR zorunlu, CI geçmeden birleştirme yok.
- Hesabında 2FA açık olsun. Kurtarma kodlarını şifre yöneticisinde sakla.

**Bitti sayılır:** `dotnet build`, `go build ./...` ve CI yeşil. `docs/adr/001`–`006` yazıldı.

---

## FAZ 1 — Relay sunucusu
**Süre:** 4–6 akşam · **Sonuç:** Test istemcileri relay üzerinden şifreli bağlantıyla mesajlaşıyor.

### 1.1 Önce protokol (`docs/protocol.md`)
Handshake mesajları **satır sonuyla biten JSON** biçimindedir (en fazla 4 KB). Eşleştirmeden sonra relay yalnızca ham bayt taşır.

```
HOST kontrol bağlantısı
  H→R {"t":"hello","v":1,"role":"host","pub":"<base64 SPKI DER>"}
  R→H {"t":"challenge","n":"<base64 32 bayt>"}
  H→R {"t":"proof","sig":"<base64 DER ECDSA imzası>"}
        imzalanan veri = "foxidesk-register-v1" || n || relaySPKIhash
  R→H {"t":"registered","id":"482913075"}
  ... her 30 sn: H→R {"t":"ping"}  R→H {"t":"pong"}

VIEWER bağlantısı
  V→R {"t":"hello","v":1,"role":"viewer"}
  V→R {"t":"connect","id":"482913075"}
  R→H (kontrol bağlantısı) {"t":"incoming","sid":"<32 hex>"}
HOST veri bağlantısı
  H→R {"t":"hello","v":1,"role":"data"}
  H→R {"t":"join","sid":"<32 hex>"}
  R→V {"t":"paired"}   R→H {"t":"paired"}
  ── bundan sonra relay yalnızca bayt taşır (içeride iç TLS başlar) ──

Hatalar: {"t":"error","code":"offline|rate_limited|bad_request|timeout|version"}
```

**Neden imzaya relay'in parmak izi de katılıyor?** Kötü niyetli bir relay, aldığı imzayı başka bir relay'e "tekrar oynatamasın" diye.

**Neden ID'yi relay veriyor?** v1'de ID'yi host seçiyordu. Artık relay, host'un açık anahtarının hash'ine bağlı rastgele bir ID atıyor. Aynı anahtar her zaman aynı ID'yi alır, başkası o ID'yi alamaz. `ids.json` dosyasında `id → sha256(SPKI)` eşlemesi tutulur.

### 1.2 Nasıl yapılır (Go)
| Konu | Nasıl |
|---|---|
| TLS dinleyici | `tls.Listen("tcp", ":443", cfg)`, `MinVersion: tls.VersionTLS12`. **Port 443** seçilir, çünkü firma ağları çoğu zaman yalnızca 443'e izin verir. |
| Sertifika | Sertifika yoksa `ecdsa.GenerateKey(elliptic.P256())` + `x509.CreateCertificate` ile üretilir. Dosya izni 0600. |
| Sabitleme | Uygulama **sertifikanın tamamını değil, açık anahtarın (SPKI) SHA-256'sını** sabitler. Böylece sertifika yenilense bile anahtar aynı kaldığı sürece sabitleme bozulmaz. |
| Satır okuma | `bufio.NewReaderSize(conn, 4096)` + `ReadSlice('\n')`. `ErrBufferFull` gelirse bağlantı kapatılır. |
| Zaman aşımı | Handshake öncesinde `conn.SetDeadline(now+10s)`, eşleştirmeden sonra deadline sıfırlanır. Boşta kalma süresi için okuma ve yazma deadline'ını sürekli ileri alan bir sarmalayıcı kullanılır. |
| İmza doğrulama | `x509.ParsePKIXPublicKey` → `ecdsa.VerifyASN1(pub, sha256(data), sig)` |
| ID üretimi | `crypto/rand` ile 9 haneli sayı (ilk hane 0 olmaz). Çakışırsa yeniden denenir. |
| Eşleştirme | `pending map[sid]*viewerConn` (mutex ile korunur), 15 sn içinde `join` gelmezse silinir. |
| Bayt aktarımı | İki goroutine'de `io.Copy`. Biri bitince iki bağlantı da kapatılır. Bayt sayaçları tutulur (yalnızca sayı, içerik yok). |
| Hız sınırı | Kendi token-bucket yapımız (`map[string]*bucket` + periyodik temizlik). `x/time/rate` standart kütüphanede olmadığı için kullanılmaz. Anahtarlar: IP başına, hedef ID başına. |
| Log | `log/slog` JSON. Alanlar: `ts, event, id, ip, sid, bytes_up, bytes_down, duration`. İçerik **asla** loglanmaz. |
| Kapanış | `signal.NotifyContext(SIGTERM)` → dinleyici kapanır, aktif oturumların bitmesi için 30 sn beklenir. |
| ids.json | Geçici dosyaya yaz → `f.Sync()` → `os.Rename` (atomik yazma) |

**Eşleştirme iskeleti:**
```go
func pipe(a, b net.Conn) (up, down int64) {
    var wg sync.WaitGroup
    wg.Add(2)
    go func() { defer wg.Done(); up, _ = io.Copy(b, a); b.Close(); a.Close() }()
    go func() { defer wg.Done(); down, _ = io.Copy(a, b); a.Close(); b.Close() }()
    wg.Wait()
    return
}
```

### 1.3 Testler
- **Birim testleri:** handshake ayrıştırma, hız sınırı, ID atama, ids.json'un yeniden yüklenmesi
- **Entegrasyon testi:** `127.0.0.1:0` üzerinde gerçek TLS. Sahte host kayıt olur, sahte viewer bağlanır, 1 MB rastgele veri iki yönde de bozulmadan aktarılır.
- **Negatif testler:** 5 KB'lık satır → bağlantı kesilir · yanlış imza → reddedilir · 11. bağlantı denemesi → `rate_limited` · cevap vermeyen host → 15 sn sonra `timeout`
- **Fuzz testi:** `func FuzzHandshake(f *testing.F)`. CI'da kısa süre çalıştırılır, elle 5 dakika çalıştırılır.
- `go test -race ./...`

### 1.4 Kurulum (`relay/deploy/foxidesk-relay.service`)
```ini
[Service]
ExecStart=/usr/local/bin/foxidesk-relay -addr :443 -state /var/lib/foxidesk-relay
DynamicUser=yes
StateDirectory=foxidesk-relay
AmbientCapabilities=CAP_NET_BIND_SERVICE
NoNewPrivileges=yes
ProtectSystem=strict
ProtectHome=yes
PrivateTmp=yes
Restart=on-failure
```
Testler sırasında relay kendi bilgisayarında çalışır: `go run ./relay -addr :8443`

**Bitti sayılır:** Tüm testler yeşil, fuzz testi 5 dakika boyunca hata bulmadı, `docs/protocol.md` güncel.

---

## FAZ 2 — Ekranı görme
**Süre:** 6–8 akşam · **Sonuç:** VM-A, VM-B'nin ekranını uçtan uca şifreli bir kanaldan görüyor.

### 2.1 Cihaz kimliği (`FoxiDesk.Windows/DeviceIdentity`)
- **Anahtar:** Windows'un kendi anahtar deposunda kalıcı bir CNG anahtarı oluşturulur (`CngKey.Create(CngAlgorithm.ECDsaP256, "FoxiDesk-Device", ...)`). `ExportPolicy = None` ayarı sayesinde **özel anahtar dışarı çıkarılamaz.**
- **Sertifika:** `new CertificateRequest("CN=FoxiDesk Device", ecdsa, HashAlgorithmName.SHA256).CreateSelfSigned(...)` ile 10 yıllık, kendinden imzalı sertifika üretilir.
- ⚠️ **Tuzak:** Windows'ta `SslStream`, geçici (ephemeral) anahtarlı sertifikalarla "No credentials are available in the security package" hatası verebilir. Kalıcı CNG anahtarı bu sorunu önler.
- **Parmak izi:** `SHA256(cert.PublicKey.ExportSubjectPublicKeyInfo())`
- Relay `proof` imzası: `ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)`. Bu biçim Go'daki `VerifyASN1` ile birebir uyumludur.

### 2.2 Relay istemcisi
- `TcpClient` → `SslStream`. `RemoteCertificateValidationCallback` içinde zincir hataları yok sayılır (sertifika kendinden imzalı), ama **SPKI hash'i, `brand.json`'daki sabitlenmiş değerle birebir eşleşmek zorundadır.** Eşleşmezse bağlantı kesilir.
- Handshake satırları `System.Text.Json` ile okunur ve yazılır.

### 2.3 İç TLS (`FoxiDesk.Core/SecureChannel`) — ADR-001
Relay `paired` gönderdikten sonra aynı stream'in üzerine **ikinci bir `SslStream`** kurulur:

```csharp
// VIEWER (TLS istemcisi)
var inner = new SslStream(relayStream, leaveInnerStreamOpen: false);
await inner.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
    TargetHost = "foxidesk-peer",
    ClientCertificates = new X509CertificateCollection { viewerCert },
    RemoteCertificateValidationCallback = (_, cert, _, _) => {
        peerSpki = SpkiHash(cert!);                 // kaydet
        return knownHosts.CheckOrTrustOnFirstUse(targetId, peerSpki); // TOFU
    },
    // EnabledSslProtocols verilmez → işletim sistemi seçer (Win11'de 1.3)
}, ct);

// HOST (TLS sunucusu)
await inner.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
    ServerCertificateContext = SslStreamCertificateContext.Create(hostCert, null, offline: true),
    ClientCertificateRequired = true,
    RemoteCertificateValidationCallback = (_, cert, _, _) => {
        if (cert is null) return false;             // viewer sertifikası zorunlu
        peerSpki = SpkiHash(cert); return true;     // kimliği onay penceresi kontrol eder
    },
}, ct);
```
- **Güvenlik kodu:** `h = SHA256(min(spkiA, spkiB) || max(spkiA, spkiB))` → `BinaryPrimitives.ReadUInt32BigEndian(h) % 1_000_000` → "482 913" biçiminde gösterilir.
- **Bilinen cihazlar (TOFU):** `%AppData%\FoxiDesk\known_hosts.json` dosyasında `id → spki` tutulur. Kayıtlı değer değişmişse büyük kırmızı bir uyarı gösterilir ve bağlantı **varsayılan olarak durdurulur.**
- ⚠️ **Tuzak:** SChannel bazı durumlarda istemci sertifikasını göndermeyebilir. Böyle olursa `LocalCertificateSelectionCallback` ile sertifika açıkça seçilir. Bu durumun testi Windows CI'da yazılır.

### 2.4 Çerçeveleme ve mesajlar
`[4 bayt uzunluk (big-endian, tip baytı dahil)][1 bayt tip][içerik]`. En büyük çerçeve 8 MB'tır, daha büyüğü gelirse bağlantı kesilir. Yazma işlemleri `SemaphoreSlim` ile sıraya konur (aynı anda iki thread yazamaz).

| Tip | Yön | İçerik |
|---|---|---|
| `HELLO` (0x01) | ↔ | JSON: sürüm, ad, yetenekler (`codecs:["jpeg-tiles"]`) |
| `CONSENT` (0x02) | H→V | JSON: kabul/ret, verilen izinler |
| `SCREEN_INFO` (0x10) | H→V | monitör listesi, çözünürlük |
| `TILES` (0x11) | H→V | ikili: kare_no, karo sayısı, her karo için `x,y,w,h,len,jpeg` |
| `CURSOR` (0x12) | H→V | konum + (değiştiyse) şekil |
| `ACK` (0x13) | V→H | kare_no |
| `INPUT_KEY` (0x20), `INPUT_MOUSE` (0x21) | V→H | Faz 3 |
| `CLIPBOARD` (0x30) | ↔ | Faz 3 |
| `PING` (0x7E), `CLOSE` (0x7F) | ↔ | |

### 2.5 Ekran yakalama (DXGI Desktop Duplication)
Adımlar (CsWin32 ile COM çağrıları):
1. `D3D11CreateDevice` → `IDXGIDevice` → `GetAdapter` → `EnumOutputs(i)` → `IDXGIOutput1` (mümkünse `IDXGIOutput5.DuplicateOutput1`, BGRA formatıyla)
2. Döngü: `AcquireNextFrame(100ms)`
   - `DXGI_ERROR_WAIT_TIMEOUT` → ekranda değişiklik yok, devam et.
   - `DXGI_ERROR_ACCESS_LOST` → masaüstü değişti, çözünürlük değişti veya bir tam ekran uygulama açıldı. Duplication nesnesini **yeniden oluştur.**
3. `GetFrameDirtyRects` ve `GetFrameMoveRects` ile değişen bölgeleri al.
4. Çerçeveyi CPU'nun okuyabileceği bir "staging" dokusuna kopyala (`CopyResource`) → `Map` → satırları kendi tamponuna kopyala → `Unmap` → `ReleaseFrame`
5. İmleç: `GetFramePointerShape` ile alınır ve ayrı `CURSOR` mesajıyla gönderilir. Böylece fare hareketi karo göndermeyi tetiklemez.

⚠️ **Tuzaklar:**
- Uygulama manifest'inde `PerMonitorV2` DPI farkındalığı yoksa koordinatlar yanlış çıkar.
- Hibrit GPU'lu dizüstü bilgisayarlarda (Intel + NVIDIA) ekran farklı bir adaptöre bağlı olabilir. **Tüm adaptörler** taranmalıdır.
- DXGI başarısız olursa yedek olarak GDI `BitBlt` kullanılır (bazı VM ve uzak masaüstü durumlarında gerekir).

### 2.6 Karo farkı ve JPEG
- Ekran 64×64 karolara bölünür. Yalnızca dirty rect'lere denk gelen karolar, bir önceki tamponla `Span<byte>.SequenceEqual` ile karşılaştırılır. Bu karşılaştırma vektörleştirilmiş olduğu için hızlıdır ve hash kütüphanesine gerek kalmaz.
- Değişen karolar yatayda bitişik gruplar halinde birleştirilip JPEG'e çevrilir (önce GDI+ ile, kalite 70). Çok küçük JPEG'ler verimsizdir, bu yüzden birleştirme önemlidir.

### 2.7 Geri basınç (çok önemli)
- Host yolda en fazla **2 onaylanmamış kare** tutar.
- Onay beklenirken yakalama döngüsü durmaz. Değişen bölgeler bir **"kirli bölge birikimi"** içinde birleştirilir. Onay gelince birikimin tamamı tek karede gönderilir.
- Sonuç: Ağ yavaşlayınca fps düşer ama **gecikme birikmez.** Viewer her zaman güncel ekranı görür.

### 2.8 Arayüz
- **Ana pencere:** "Benim ID'm: 482 913 075" · "Bağlan" kutusu · durum çubuğu · bilinen cihazlar listesi
- **Onay penceresi (host):** `TopMost` olarak açılır. Bağlanan kişinin adı, güvenlik kodu ve uyarı metni gösterilir. **Odak "Reddet" düğmesindedir.** 30 saniyelik geri sayım bitince istek reddedilir.
- **Viewer penceresi:** Çift tamponlu bir panel. Gelen karolar bir arka plan `Bitmap`'ine çizilir, sonra `Invalidate` çağrılır. "Sığdır" ve "1:1" ölçekleme seçenekleri ile F11 ile tam ekran vardır.

### 2.9 Test
1. VM-B'de relay çalışır (veya senin bilgisayarında). VM-A, VM-B'ye bağlanır.
2. VM-B'de onay penceresi çıkar. İki ekranda da **aynı güvenlik kodu** görünür.
3. VM-B'de bir video veya pencere sürükleme yapılır, VM-A'da akıcı görünür (≥15 fps).
4. Relay makinesinde **Wireshark** açılır: Yalnızca TLS kayıtları görünür, düz metin yoktur.
5. Relay sertifikası değiştirilir → bağlantı reddedilir.
6. VM-B'nin cihaz anahtarı silinir → VM-A'da "cihaz kimliği değişti" uyarısı çıkar.

---

## FAZ 3 — Kontrol
**Süre:** 4–5 akşam · **Sonuç:** Uzak makinede Türkçe yazılabiliyor, fare tam çalışıyor.

### 3.1 Klavye — iki mod
| Mod | Nasıl çalışır | Ne zaman? |
|---|---|---|
| **Fiziksel (varsayılan)** | Viewer, tuşun scancode'unu gönderir. Host `SendInput` + `KEYEVENTF_SCANCODE` ile basar. **Karakteri host'un klavye düzeni belirler.** | İki taraf aynı düzendeyse (TR-Q ↔ TR-Q) mükemmel çalışır. Kısayollar her durumda doğru çalışır. |
| **Metin** | Yazdırılabilir karakterler `KEYEVENTF_UNICODE` ile gönderilir. Kısayollar yine scancode ile gönderilir. | Düzenler farklıysa (TR-Q → EN-US) Türkçe karakterler doğru yazılır. |

**Viewer tarafı:** `WndProc` içinde `WM_KEYDOWN`, `WM_KEYUP`, `WM_SYSKEYDOWN` ve `WM_SYSKEYUP` yakalanır. `lParam`'ın 16–23. bitleri scancode'u, 24. biti extended bayrağını verir. Metin modunda `WM_CHAR` kullanılır.

⚠️ **Tuzaklar:**
- **AltGr** (TR-Q'da `@` = AltGr+Q): Windows, AltGr basıldığında önce sahte bir **LCtrl**, ardından RAlt (extended) olayı üretir. Sahte LCtrl ayıklanmazsa host'ta Ctrl+Alt basılı kalır. Çözüm: Aynı zaman damgalı LCtrl + RAlt çiftini tek bir AltGr olarak ele al.
- **Takılı tuşlar:** Viewer basılı tuşların listesini tutar. Pencere odağı kaybolunca veya bağlantı kopunca hepsi için "bırak" olayı gönderilir. Host da oturum kapanınca kendi listesindeki tüm tuşları bırakır.
- **Win tuşu ve Alt+Tab:** Bu kısayollar viewer'ın kendi makinesinde çalışır. İsteğe bağlı olarak, pencere odaktayken düşük seviyeli bir klavye kancası (`WH_KEYBOARD_LL`) ile yakalanıp uzak makineye gönderilir. Bu bir ayar olarak sunulur.

### 3.2 Fare
- Koordinat, viewer görüntüsündeki konumdan host'un sanal masaüstü koordinatına çevrilir. Sonra `0..65535` aralığına normalize edilir: `MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK`
- Sol, sağ, orta tık ve tekerlek (`MOUSEEVENTF_WHEEL`, `HWHEEL`) desteklenir. Hareket olayları birleştirilir: saniyede en fazla ~120 olay gönderilir.

### 3.3 Yönetici pencereleri (UIPI)
Normal kullanıcı yetkisiyle çalışan host, **yönetici olarak açılmış pencerelere girdi gönderemez** ve `SendInput` bu durumda sessizce başarısız olur. Faz 3'te çözüm şudur: Host, ön plandaki pencerenin yetkisi daha yüksekse viewer'a "Bu pencere yönetici yetkisinde, kontrol için FoxiDesk'i yönetici olarak çalıştırın" bildirimi gönderir. Kalıcı çözüm Faz 5'tedir.

### 3.4 Pano
- `AddClipboardFormatListener` → `WM_CLIPBOARDUPDATE` → yalnızca `CF_UNICODETEXT` alınır, en fazla 1 MB.
- **Döngü önleme:** Panoya kendimiz yazdığımızda `GetClipboardSequenceNumber` değeri kaydedilir. O değerle gelen bildirim yok sayılır.
- Pano işlemleri STA thread'inde yapılmalıdır (WinForms UI thread'i uygundur).

### 3.5 Çoklu monitör ve izinler
- `SCREEN_INFO` mesajı monitör listesini gönderir. Viewer monitörü seçer, host o çıktıyı yakalar.
- Onay penceresinde izin kutuları bulunur: ☑ Ekranı görebilir · ☑ Kontrol edebilir · ☐ Pano. Kontrol izni verilmemişse host gelen `INPUT_*` mesajlarını yok sayar (yalnızca izleme modu).

### 3.6 Test matrisi
| Viewer → Host | Mod | Beklenen |
|---|---|---|
| TR-Q → TR-Q | Fiziksel | `ğüşıöçİĞÜŞÖÇ @ € { } [ ] \ |` doğru yazılır |
| TR-Q → EN-US | Fiziksel | Fiziksel tuşlar EN düzenine göre yazılır (bu beklenen davranıştır, belgelenir) |
| TR-Q → EN-US | Metin | Türkçe karakterler doğru yazılır |
| Tümü | — | Ctrl+C / Ctrl+V, Alt+F4, Shift ile seçim çalışır. Bağlantı kopunca hiçbir tuş basılı kalmaz. |

---

## FAZ 4 — Güvenlik sertleştirme
**Süre:** 3–5 akşam · **Sonuç:** v0.1.0

### 4.1 Her zaman görünen bant
- Ayrı bir form kullanılır: `TopMost`, `WS_EX_TOOLWINDOW` (görev çubuğunda görünmez), `WS_EX_NOACTIVATE` (odak çalmaz). Ekranın üst ortasında durur.
- İçeriği: "🔴 FoxiDesk ile bağlı: Ali (X Bilişim) · 12:34 · [Bağlantıyı kes]"
- Taşınamaz, küçültülemez. Bir zamanlayıcı her saniye `TopMost` durumunu yeniden uygular ve bant gizlenmişse geri getirir.
- Bildirim alanında ayrıca bir simge bulunur.

### 4.2 Yerel denetim logu
`%ProgramData%\FoxiDesk\audit.log` dosyasına her satıra bir JSON kaydı yazılır: `zaman, olay (istek/kabul/ret/başla/bitti), karşı tarafın adı ve SPKI'si, izinler, süre`. Dosya izinleri: SYSTEM ve Administrators yazabilir, Users yalnızca okuyabilir.

### 4.3 Spam ve kötüye kullanım
- Host'ta "Bu cihazı engelle" düğmesi (SPKI kara listesi)
- Art arda 3 reddedilen istekten sonra yeni istekler 10 dakika boyunca sessizce reddedilir (relay'e `busy` cevabı gider).
- Onay penceresindeki uyarı metni ayarlardan kapatılamaz.

### 4.4 Tehdit modeli (`docs/threat-model.md`)
| Varlık | Tehdit (STRIDE) | Önlem |
|---|---|---|
| Ekran içeriği | Relay ele geçirilmesi → okuma (I) | İç TLS. Relay yalnızca şifreli bayt görür. |
| Bağlantı | Relay'in araya girmesi (S, T) | Karşılıklı sertifika, TOFU, güvenlik kodu |
| Host kullanıcısı | Dolandırıcının bağlanması (S) | Onay, uyarı metni, (Faz 6) doğrulanmış firma |
| Cihaz anahtarı | Yerel zararlının çalması (I) | CNG'de dışa aktarılamaz anahtar, DPAPI |
| Relay | Hizmet engelleme (D) | Hız sınırları, boyut sınırları, zaman aşımları |
| Host | Ağdan gelen bozuk mesaj (T, E) | Boyut ve biçim doğrulama, fuzz testleri |
| Güncelleme (Faz 8) | Sahte güncelleme (T, E) | İmzalı manifest + Authenticode + rollback koruması |

### 4.5 Taramalar
```bash
go vet ./... && go run golang.org/x/vuln/cmd/govulncheck@latest ./...
go run honnef.co/go/tools/cmd/staticcheck@latest ./...
dotnet list package --vulnerable --include-transitive
```
Not: GitHub CodeQL, özel repolarda ücretli (GitHub Advanced Security). Repo açık kaynak yapılırsa ücretsiz olur.

**Bitti sayılır:** `docs/security-checklist.md` dosyasında her kural için "nasıl doğrulandı" satırı var. `v0.1.0` etiketi atıldı.

---

## FAZ 5 — Servis modu, katılımsız erişim, dosya transferi
**Süre:** 6–9 akşam · **Sonuç:** Oturum açma ekranı ve UAC uzaktan kullanılabiliyor.

### 5.1 Mimari
```
 Oturum 0                               Kullanıcı oturumu (konsol)
 ┌───────────────────────────┐          ┌──────────────────────────────────┐
 │ FoxiDesk.Service (SYSTEM) │─ başlat ─▶ FoxiDesk.Agent (SYSTEM, bu oturumda) │
 │ - relay kontrol bağlantısı│◀─ named ─▶ - giriş masaüstünü takip eder      │
 │ - oturum değişikliklerini │   pipe   │ - DXGI yakalama + SendInput       │
 │   izler, ajanı yönetir    │ (yalnız  │ - bant + onay penceresi           │
 │ - SendSAS                 │  SYSTEM) │                                   │
 └───────────────────────────┘          └──────────────────────────────────┘
```
- **Servis:** `Host.CreateApplicationBuilder().Services.AddWindowsService()`. `SERVICE_CONTROL_SESSIONCHANGE` bildirimleri dinlenir (oturum açma, kapatma, kullanıcı değiştirme).
- **Ajanı kullanıcı oturumunda SYSTEM olarak başlatma:**
  1. `WTSGetActiveConsoleSessionId()`
  2. `OpenProcessToken(kendi süreci)` → `DuplicateTokenEx(TokenPrimary)`
  3. `SetTokenInformation(TokenSessionId, sessionId)`
  4. `CreateProcessAsUser(token, "...\\FoxiDesk.Agent.exe", lpDesktop = "winsta0\\default")`
- **Ajan:** Yakalama ve girdi thread'i her döngüde `OpenInputDesktop()` ile aktif masaüstünü kontrol eder. Değişmişse (Default ↔ Winlogon) `SetThreadDesktop` ile o masaüstüne geçer ve DXGI duplication'ı yeniden oluşturur. Böylece oturum açma ekranı ve UAC penceresi görülebilir ve kontrol edilebilir.
- **UAC kapatılmaz.** Bu kesin bir kuraldır.

⚠️ **Güvenlik:** SYSTEM olarak çalışan ajan çok değerli bir hedeftir.
- Named pipe'ın ACL'i yalnızca SYSTEM'e izin verir.
- Exe ve DLL'ler yalnızca `Program Files` içinden yüklenir (DLL arama yolu kısıtlanır: `SetDefaultDllDirectories`).
- Ajan, ağdan gelen hiçbir mesajı doğrulamadan işlemez.

### 5.2 Ctrl+Alt+Del
- Servis, `sas.dll` içindeki `SendSAS(FALSE)` fonksiyonunu çağırır.
- Bunun için `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\SoftwareSASGeneration = 1` ayarı gerekir. Kurulum sırasında kullanıcıya sorulur ("Uzaktan Ctrl+Alt+Del gönderilmesine izin ver").
- Ayar kapalıysa viewer'daki düğme pasif kalır ve üzerine gelince nedeni gösterilir.

### 5.3 Katılımsız erişim (varsayılan: KAPALI)
- **Açmak için:** Ayarlar ekranı UAC ile yönetici yetkisi ister. Şifre en az 12 karakter olmalıdır.
- **Saklama:** `Rfc2898DeriveBytes.Pbkdf2(şifre, 16 bayt salt, 600_000, SHA256, 32)` → `%ProgramData%` altında yalnızca SYSTEM'in okuyabildiği bir dosyaya yazılır.
- **Karşılaştırma:** `CryptographicOperations.FixedTimeEquals` (zamanlama saldırısına karşı)
- **İki koşul birden aranır:** (a) viewer SPKI'si veya (Faz 6 sonrasında) teknisyenin firması izin listesinde **ve** (b) şifre doğru
- Şifre yalnızca iç TLS'in içinde, host'a gönderilir. Relay şifreyi asla görmez.
- **Kilitleme:** 3 yanlış denemeden sonra her denemede bekleme süresi ikiye katlanır. 10 yanlıştan sonra 1 saat kilit. Sayaç diske yazılır, yeniden başlatmayla sıfırlanmaz.

### 5.4 Dosya transferi
```
FILE_OFFER  {id, ad, boyut, sha256}   →
FILE_ACCEPT {id, başlangıç_ofseti}     ←   (devam etme desteği)
FILE_CHUNK  {id, ofset, 64 KB veri}   →   (yolda en fazla 8 parça)
FILE_DONE   {id}                      →   host SHA-256'yı doğrular
```
- **Yol güvenliği:** Yalnızca `Path.GetFileName(ad)` kullanılır. `..`, mutlak yol, `:` (alternatif veri akışı) ve Windows'un ayrılmış adları (`CON`, `NUL`, `COM1`…) reddedilir.
- **Yazma:** Önce `.part` uzantılı dosyaya yazılır, doğrulanınca yeniden adlandırılır. Hedef klasör: kullanıcının `İndirilenler\FoxiDesk` klasörü.
- **Mark of the Web:** Gelen dosyaya `Zone.Identifier` alternatif veri akışı eklenir (`ZoneId=3`). Böylece Windows, internetten indirilmiş gibi SmartScreen ve Office korumalı görünüm uygular.
- Dosyalar kullanıcının adına yazılmalıdır, SYSTEM adına değil. Ajan bunun için kullanıcının token'ıyla ayrı bir yardımcı süreç başlatır (`WTSQueryUserToken`).

### 5.5 Test
- Kullanıcı çıkış yapmış VM-B'ye bağlan → oturum açma ekranını gör → Ctrl+Alt+Del gönder → oturum aç
- VM-B'de yönetici olarak bir uygulama aç → UAC penceresini uzaktan onayla
- Kullanıcı değiştir → ajan yeni oturumda yeniden başlar
- Yanlış şifre ile kilitleme davranışını kontrol et
- 2 GB'lık bir dosya gönder, yarıda kopar, kaldığı yerden devam etsin. `..\..\Windows\evil.dll` adlı dosya reddedilsin.

---

## FAZ 6 — Kontrol düzlemi
**Süre:** 8–12 akşam · **Sonuç:** Firma ve teknisyen hesapları, doğrulanmış firma rozeti, cihaz listesi

### 6.1 Bileşenler (`server/`, Go)
| Konu | Nasıl |
|---|---|
| HTTP | `net/http` (Go 1.22+ yönlendirme desenleri: `mux.HandleFunc("POST /api/login", …)`) |
| Arayüz | `html/template` ile sunucuda üretilen sayfalar. Ağır JavaScript yok. |
| Şifre hash'i | Go 1.24'ten beri standart kütüphanede bulunan `crypto/pbkdf2` (SHA-256, ≥600.000 tekrar) |
| 2FA | TOTP (RFC 6238). Kod üretimi `crypto/hmac` ile yazılır ve **RFC'deki resmi test vektörleriyle** doğrulanır. Teknisyenler için zorunludur. |
| Oturum | Rastgele 32 baytlık jeton. Çerez: `HttpOnly`, `Secure`, `SameSite=Strict`. Ayrıca CSRF jetonu kullanılır. |
| Veritabanı | SQLite: `modernc.org/sqlite` (saf Go, BSD lisanslı). **ADR-007** gerekir. Günlük şifreli yedek alınır. |
| E-posta | Doğrulama ve şifre sıfırlama için. Sağlayıcı **Türkiye'de** olmalı (KVKK, bkz. bulgu 10). |
| Güvenlik kontrol listesi | OWASP ASVS Seviye 2 |

### 6.2 Doğrulanmış firma ve teknisyen sertifikası
- Sunucunun bir **CA anahtarı** vardır (ECDSA P-256). Bu anahtar diskte şifreli tutulur, ileride ayrı bir imzalama servisine taşınır.
- **Firma doğrulama:** Firma vergi levhasını yükler, sen elle onaylarsın, firmanın `verified` alanı `true` olur.
- Teknisyen giriş yapınca sunucu, onun **cihaz anahtarı** için **24 saat geçerli** bir sertifika imzalar. Sertifikada `firma_id, firma_adı, doğrulanmış, teknisyen_adı` bilgileri bulunur. Sertifika kısa ömürlü olduğu için iptal listesi tutmaya gerek kalmaz.
- Host uygulamasına CA'nın açık anahtarı gömülüdür. Teknisyen, iç TLS'te bu sertifikayı sunar. Host zinciri doğrularsa onay penceresinde **"✔ X Bilişim (doğrulanmış firma) — Ali Yılmaz"** yazar. Doğrulayamazsa "Doğrulanmamış kişi" uyarısı çıkar.
- **Relay yetkilendirmesi:** Viewer, `connect` mesajında bu sertifikayı sunar. Relay de aynı CA anahtarıyla doğrular. Böylece relay hesap veritabanına bağımlı olmaz. Host isterse anonim bağlantılara da izin verebilir (ücretsiz kullanım için).

### 6.3 Cihaz kaydı ve cihaz listesi
- Firma, web konsolunda bir **kayıt kodu** üretir. MSI kurulurken bu kod parametre olarak verilir (`ENROLL=ABCD-1234`). Host, açık anahtarını firmaya bağlar.
- Cihaz listesinde ad, çevrimiçi durumu, son görülme zamanı ve grup gösterilir. Relay, host'un çevrimiçi durumunu sunucuya bildirir (yalnızca ID ve zaman).
- **Yetki:** Bir firmanın teknisyeni yalnızca kendi firmasının cihazlarını görebilir. **Her API uç noktası için bu kuralı denetleyen bir test yazılır** (çok kiracılı yapıda en sık yapılan hata budur).

---

## FAZ 7 — Performans
**Süre:** 6–10 akşam · **Sonuç:** İnternet üzerinden akıcı görüntü, düşük bant maliyeti

### 7.1 H.264 (Media Foundation)
1. Kodlayıcıyı bul: `MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER, giriş: NV12, çıkış: H264)`. Donanım kodlayıcı bulunamazsa Windows'un yazılım kodlayıcısı kullanılır.
2. Ayarlar (`ICodecAPI`):
   - `CODECAPI_AVLowLatencyMode = TRUE` (tipi `VT_BOOL`, ⚠️ çözücüde `VT_UI4`)
   - `CODECAPI_AVEncCommonRateControlMode = CBR`
   - `CODECAPI_AVEncCommonMeanBitRate` (uyarlanabilir)
   - GOP uzun tutulur, gerektiğinde anahtar kare istenir
3. **Sıfır kopya:** DXGI'dan gelen doku `ID3D11VideoProcessor` ile GPU'da BGRA'dan NV12'ye çevrilir. `IMFDXGIDeviceManager` ile kodlayıcıya verilir. Görüntü CPU'ya hiç inmez.
4. Donanım MFT'leri **asenkron** çalışır: `METransformNeedInput` ve `METransformHaveOutput` olayları dinlenir.
5. **Viewer:** MF H.264 çözücü kullanılır (düşük gecikme açık). Önce CPU'ya çözüp Bitmap'e çizmek basittir. Daha sonra D3D11 swapchain ile doğrudan çizilir.

⚠️ **Yazı netliği:** H.264'ün renk alt örneklemesi (4:2:0) renkli yazıları bulanıklaştırır. Çözüm: Ekran 1 saniye değişmezse değişmeyen bölgeler **yüksek kaliteli JPEG karolarıyla yeniden gönderilir** (hibrit mod).

### 7.2 Uyarlanabilir kalite
- RTT `PING` ile, verim `ACK` zamanlamasıyla ölçülür.
- AIMD yöntemi kullanılır: Ağ rahatsa bit hızı yavaşça artırılır, gecikme artınca hızla yarıya indirilir. fps aralığı 5–30'dur.

### 7.3 Doğrudan bağlantı
1. **Aynı LAN (önce bu):** İç TLS kurulduktan *sonra*, iki taraf yerel IP'lerini **şifreli kanaldan** paylaşır (relay görmez). Host rastgele bir portta geçici olarak dinler, viewer 1 saniye içinde bağlanmayı dener. Başarılı olursa aynı sertifikalar ve aynı sabitlemeyle yeni bir TLS kurulur ve trafik oraya taşınır. Relay bağlantısı yedek olarak açık kalır.
2. **İnternet üzerinden TCP NAT delme (Aşama 4):** Relay iki tarafın dışarıdan görünen IP ve portunu bildirir. İki taraf aynı anda bağlanmayı dener (TCP simultaneous open). Başarı oranı yaklaşık %60–70'tir. Başarısız olursa relay kullanılır.
3. Güven modeli değişmez: Doğrudan kanal da aynı iç TLS ve aynı pinlerle kurulur.

### 7.4 Ölçüm
Oturum başına fps, RTT, bit hızı, kodlayıcı türü ve bağlantı türü (relay/LAN/doğrudan) tutulur. Bunlar yalnızca sayısal metriklerdir ve viewer'da Ctrl+Shift+D ile gösterilir.

---

## FAZ 8 — Dağıtım, güncelleme, imzalama
**Süre:** 4–6 akşam + ücretli adım

### 8.1 Paketleme
```powershell
dotnet publish app/FoxiDesk.App -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true
```
- WinForms trimming ve Native AOT desteklemediği için exe büyük olur (onlarca MB). Bu kabul edilebilir.
- **QuickSupport:** Yalnızca host özellikleri olan bir yapı. Firma logosu ve firma kodu exe'nin içine bir kaynak olarak eklenir. Web konsolu bu exe'yi firmaya özel üretir: şablon exe + firmanın verileri + **imza**. İmza, imzalama makinesinde atılır.

### 8.2 MSI (WiX v7)
- Program Files'a kurulum, servisin kaydı, Başlat menüsü kısayolu
- Parametreler: `ENROLL=<kod>`, `UNATTENDED=0|1`, `ALLOW_SAS=0|1`
- Sessiz kurulum: `msiexec /i FoxiDesk.msi /qn ENROLL=ABCD-1234` → GPO ve Intune ile dağıtılabilir.
- WiX OSMF ücreti bütçeye eklenir (bkz. bulgu 12).

### 8.3 Otomatik güncelleme
```json
{ "channel":"stable", "version":"0.5.1", "minVersion":"0.4.0",
  "url":"https://.../FoxiDesk-0.5.1.exe", "sha256":"...", "released":"2027-..." }
```
- Manifest, **çevrimdışı** tutulan bir ECDSA P-256 anahtarıyla imzalanır (`manifest.json.sig`). Açık anahtar uygulamaya gömülüdür.
- **İstemci kontrolleri:**
  1. Manifest imzası doğru mu?
  2. `version` > mevcut sürüm mü? (Hiçbir zaman eski sürüme dönülmez.)
  3. İndirilen dosyanın SHA-256'sı manifest'tekiyle eşleşiyor mu?
  4. `WinVerifyTrust` ile Authenticode imzası geçerli mi ve **yayıncı bizim sertifikamız** mı?
  5. Hepsi geçerse servis dosyaları değiştirir ve yeniden başlar.
- "Beta" ve "kararlı" kanallar ayrıdır. Yeni sürüm önce kullanıcıların %10'una açılır, sorun çıkmazsa herkese.

### 8.4 Kod imzalama
- Klasik bir sertifika otoritesinden **OV kod imzalama sertifikası** alınır. Anahtar donanım token'ında veya bulut HSM'de durur (zorunlu).
- Fiyatlar ve Türkiye'deki doğrulama şartları satın alma sırasında karşılaştırılır. Şirket kurulmuşsa sertifika şirket adına alınır.
- Her imzada **RFC 3161 zaman damgası** eklenir: `signtool sign /fd sha256 /tr <timestamp-url> /td sha256 ...`. Böylece sertifikanın süresi dolsa bile imza geçerli kalır.
- **SmartScreen itibarı** zamanla oluşur. İlk haftalarda "tanınmayan uygulama" uyarısı normaldir.
- **Yanlış pozitif bildirimleri:** Microsoft'un yazılım geliştirici gönderim portalı (WDSI) ve diğer antivirüs üreticilerinin (Xcitium vb.) bildirim formları kullanılır.
- **SBOM:** .NET için CycloneDX aracı, Go için `go version -m`

---

## FAZ 9 — Şirket, hukuk, para
**Kod değildir. Aşama 2 ile paralel yürür.** Aşağıdaki bilgiler araştırma niteliğindedir. **Her adımı bir mali müşavir veya avukatla teyit et.**

| Konu | Yapılacak | Not |
|---|---|---|
| İşveren sözleşmesi | **İlk hafta oku.** Fikri mülkiyet ve rekabet yasağı maddelerine bak. | En büyük hukuki risk budur. Gerekirse işverenden yazılı onay al. |
| Marka | TÜRKPATENT'te araştırma → 9. ve 42. sınıflarda başvuru (e-Devlet üzerinden) | "FoxiGate" ↔ "FortiGate" benzerliği nedeniyle önce araştırma yapılmalı. |
| Şirket türü | **Şahıs şirketi** ile başlamak, genç girişimci istisnası için avantajlı olabilir (29 yaşından küçüksen ve ilk kez mükellef oluyorsan: 3 yıl boyunca yıllık 400.000 TL'ye kadar kazanç istisnası, 2026 tutarı). Büyüyünce limited şirkete geçilir. | Basit usulle birlikte kullanılamaz. Bağ-Kur prim desteğinin 2026'da kaldırıldığı belirtiliyor, teyit et. |
| Fatura | e-Arşiv fatura | Mali müşavir kurar. |
| KVKK | Müşteri firma **veri sorumlusu**, biz **veri işleyen** oluruz. Veri işleme sözleşmesi şablonu, aydınlatma metni ve gizlilik politikası hazırlanır. **Tüm sunucular ve e-posta sağlayıcısı Türkiye'de** olur. | Yurt dışı aktarımda standart sözleşme ve 5 iş günü içinde bildirim zorunlu, aksi halde ağır para cezası var. VERBİS kaydının gerekip gerekmediği teyit edilmeli. |
| Sözleşmeler | EULA, hizmet sözleşmesi, **kabul edilebilir kullanım politikası** (dolandırıcılık ve izinsiz erişim halinde hesap kapatılır) | |
| Ödeme | Yerli bir sanal POS veya abonelik altyapısı (tekrarlayan kart ödemesi) | Şirket kurulmuş olmalı. |
| Destekler (isteğe bağlı) | TÜBİTAK BiGG (1812) yatırım programı, KOSGEB girişimci destekleri, teknopark (yazılım gelirlerinde vergi avantajları) | Çağrı tarihlerini takip et. |
| Web sitesi | Ürün, fiyat, indirme, Türkçe dokümanlar, durum sayfası, `/.well-known/security.txt`, kötüye kullanım bildirimi adresi | |

**Fiyatlandırma önerisi (beta'da 5 firmayla test edilir):** Teknisyen başına aylık TL (eşzamanlı oturum sayısına göre), uç cihaz sayısı sınırsız. Kendi sunucusunu isteyen firmaya yıllık self-host lisansı. Bireysel ve ticari olmayan kullanım ücretsiz.

---

## FAZ 10 — Beta → v1.0
**Takvim:** 8–12 hafta

1. **Kapalı beta:** 3–5 tanıdık BT firması, ücretsiz. Haftalık kısa görüşme ve basit bir geri bildirim formu.
2. **Çökme raporları:** İsteğe bağlı. Kendi sunucumuza yığın izi ve sürüm bilgisi gönderilir, kişisel veri gönderilmez.
3. **Bağımsız güvenlik incelemesi:** Bütçe varsa dış pentest, yoksa bir güvenlik uzmanına tasarım ve kod incelemesi. Bulguların tamamı kapatılır.
4. **Operasyon:**
   - Çalışma süresi izleme (ör. kendi kurduğun Uptime Kuma), alarmlar telefona gelir
   - Sertifika bitiş tarihi ve disk alarmları
   - Günlük şifreli yedek + **ayda bir geri yükleme testi**
   - `docs/incident-response.md`:
     - **İmza anahtarı sızarsa:** sertifikayı iptal ettir, yeni anahtarla imzalanmış sürümü yayınla, müşterileri bilgilendir (AnyDesk 2024 örneği)
     - **Relay ele geçirilirse:** Görüntü verisi açığa çıkmaz (E2E). Relay anahtarını değiştir, uygulamaları pin güncellemesiyle yeniden yayınla.
     - **Veri sızıntısı olursa:** KVKK'ya bildirim süreleri
5. **v1.0 çıkış kriterleri:** PLAN.md Bölüm 1'deki ölçütler sağlanmış, pentest bulguları kapatılmış, sözleşmeler yayında, en az 3 beta firması ücretli devam etmeyi kabul etmiş.

---

## Kaynaklar

**.NET ve Windows**
- [.NET 8 ve 9 destek sonu duyurusu (Microsoft, Haziran 2026)](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/) · [.NET destek politikası](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)
- [TLS en iyi uygulamaları (.NET)](https://learn.microsoft.com/en-us/dotnet/framework/network-programming/tls) · [Windows TLS 1.3 ve post-kuantum SSS](https://techcommunity.microsoft.com/blog/post-quantum-crypto-tech-blog/windows-tls-1-3-and-post-quantum-crypto-faq/4556389) · [.NET'te post-kuantum kriptografi](https://devblogs.microsoft.com/dotnet/post-quantum-cryptography-in-dotnet/)
- [.NET QUIC genel bakış (Windows 11 gereksinimi)](https://learn.microsoft.com/en-us/dotnet/fundamentals/networking/quic/quic-overview)
- [Desktop Duplication API](https://learn.microsoft.com/en-us/windows-hardware/drivers/display/desktop-duplication-api) · [IDXGIOutput1::DuplicateOutput](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutput1-duplicateoutput) · [IDXGIOutput5::DuplicateOutput1](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_5/nf-dxgi1_5-idxgioutput5-duplicateoutput1)
- [Güvenli masaüstü ve SYSTEM servisi tartışması (Microsoft Q&A)](https://learn.microsoft.com/en-us/answers/a/12737194) · [Sunshine yakalama yöntemleri](https://deepwiki.com/qiin2333/foundation-sunshine/4.1.1-windows-capture-methods)
- [SendSAS](https://learn.microsoft.com/en-us/windows/win32/api/sas/nf-sas-sendsas) · [RealVNC: Ctrl-Alt-Del ve SoftwareSASGeneration](https://help.realvnc.com/hc/en-us/articles/360007111071-I-can-t-send-a-Ctrl-Alt-Delete-combination-to-my-Windows-computer)
- [UI Automation güvenliği / uiAccess](https://learn.microsoft.com/windows/win32/winauto/uiauto-securityoverview) · [UIAccess güvenli konum ilkesi](https://technet.microsoft.com/en-us/library/jj852244.aspx)
- [CODECAPI_AVLowLatencyMode](https://learn.microsoft.com/windows/win32/medfound/codecapi-avlowlatencymode) · [H.264 Video Encoder](https://learn.microsoft.com/en-ie/Windows/Win32/medfound/h-264-video-encoder) · [MF_LOW_LATENCY](https://learn.microsoft.com/en-us/windows/win32/medfound/mf-low-latency)
- [Native AOT](https://learn.microsoft.com/dotnet/core/deploying/native-aot) · [WinForms trimming epik'i](https://github.com/dotnet/winforms/issues/4649)
- [Windows 11 Enterprise Evaluation](https://www.microsoft.com/en-us/evalcenter/evaluate-windows-11-enterprise)

**Go**
- [Go 1.26 sürüm notları](https://tip.golang.org/doc/go1.26)

**İmzalama ve dağıtım**
- [Windows kod imzalama seçenekleri (Microsoft)](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options) · [Artifact Signing hızlı başlangıç](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart) · [Artifact Signing deneyimi (Kasım 2026)](https://www.williamjbowman.com/blog/2026/11/19/so-you-want-to-sign-up-for-azure-artifact-signing-formerly-trusted-signing/)
- [Haziran 2023 anahtar saklama kuralı (SSL.com)](https://ssl.com/article/code-signing-key-storage-requirements-will-change-on-june-1-2023/) · [DigiCert: EV ve SmartScreen](https://knowledge.digicert.com/alerts/ev-signed-application-showing-microsoft-defender-smartscreen-warnings)
- [WiX OSMF](https://docs.firegiant.com/wix/osmf/) · [WiX v6 duyurusu](https://www.firegiant.com/blog/2025/4/7/wix-v600-available/) · [WiX sürüm notları](https://docs.firegiant.com/wix/whatsnew/releasenotes/)

**Güvenlik olayları**
- [AnyDesk resmi açıklaması (Şubat 2024)](https://anydesk.com/en/public-statement-2-2-2024) · [BleepingComputer](https://www.bleepingcomputer.com/news/security/anydesk-says-hackers-breached-its-production-servers-reset-passwords/) · [Akamai analizi](https://www.akamai.com/blog/security-research/anydesk-breach-what-to-know-mitigations-and-recommendations)

**Ağ / NAT**
- [Ford ve ark.: P2P Communication Across NATs](https://bford.info/pub/net/p2pnat/) · [Büyük ölçekli NAT delme ölçümü (2025)](https://arxiv.org/abs/2510.27500)

**Hukuk ve destekler (Türkiye)**
- [KVKK: Yurt dışına aktarım](https://www.kvkk.gov.tr/Icerik/2053/Yurtdisina-Aktarim) · [Standart sözleşme bildirim modülü](https://www.kvkk.gov.tr/Icerik/8043/Standart-Sozlesme-Bildirim-Modulu-Hakkinda-Kamuoyu-Duyurusu) · [Standart sözleşmelerde dikkat edilecek hususlar](https://www.kvkk.gov.tr/Icerik/8170/Yurt-Disina-Kisisel-Veri-Aktariminda-Kullanilacak-Standart-Sozlesmelerde-Dikkat-Edilmesi-Gereken-Hususlara-Iliskin-Kamuoyu-Duyurusu) · [Bildirim yükümlülüğü ve cezalar](https://cottgroup.com/tr/blog/kvkk-gdpr/item/standart-sozlesme-bildirim-yukumlulugu-ve-yaptirimlari)
- [2026 genç girişimci vergi istisnası](https://www.muhasebenews.com/?p=171641) · [Genç girişimci istisnası şartları](https://birfatura.com/genc-girisimci-istisnasi-destegi-ve-sartlari/)
- [TÜBİTAK 1812 BiGG Yatırım](https://www.tubitak.gov.tr/tr/destekler/sanayi/ulusal-destek-programlari/1812-yatirim-tabanli-girisimcilik-destek-programi-bigg-yatirim) · [BiGG Yatırım 2026-2 çağrısı](https://www.tubitak.gov.tr/tr/destekler/destek/sanayi/ulusal-destek-programlari/cagri-bigg-yatirim-programi-2026-2-cagrisi-acildi)
