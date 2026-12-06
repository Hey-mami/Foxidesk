# FoxiDesk — Ürün ve Geliştirme Planı (v2)

> **Claude Code için not:** Bu dosya projenin ana planıdır. Her oturumun başında oku.
> Her seferinde yalnızca **bir faz** üzerinde çalış. Faz bitince dur, kullanıcıya test adımlarını ver ve onay bekle.
> **Bölüm 5 (Güvenlik kuralları) pazarlık konusu değildir.**
> Mimari kararlar `docs/adr/` klasöründedir. Bir ADR'ye aykırı iş yapmadan önce kullanıcıya sor.

---

## 0. v1'den v2'ye ne değişti?

v1 planı sağlam bir **çalışan prototip** planıydı. v2, bunu **para ödenecek, başkalarının bilgisayarına kurulacak bir ürüne** dönüştürmek için eksik kalanları ekler.

| # | Değişiklik | Neden |
|---|---|---|
| 1 | **Aşamalı yol haritası:** Temel (v0.1) → Ürün çekirdeği (v0.5) → Ticari (v1.0). Uygulama detayları `YOL-HARITASI.md` dosyasında. | Her aşama kendi başına çalışan bir sürümle biter. **.NET 8'in desteği 10 Kasım 2026'da bittiği için proje .NET 10 LTS ile yapılır.** |
| 2 | **Uçtan uca şifreleme için iç TLS** (`SslStream`) + kalıcı **cihaz sertifikaları** | v1'de ECDH, HKDF ve AesGcm elle birleştiriliyordu. Parçalar hazır olsa da onları birleştiren protokol bizim yazdığımız kripto olur (nonce yönetimi, iki yön için ayrı anahtar, replay koruması…). Hatalar tam bu birleştirme noktasında çıkar. TLS bunları zaten çözmüş durumda. |
| 3 | Relay'e **gizli anahtar gönderilmez**. ID sahipliği, imzalı meydan okuma (challenge) ile kanıtlanır | v1'de `register` mesajı `key` değerini relay'e gönderiyordu. Relay ele geçirilirse veya bu değeri loglarsa ID çalınabilir. |
| 4 | **Kötüye kullanım ve dolandırıcılık önlemleri** | Uzaktan destek araçları, "teknik destek dolandırıcılığı"nın 1 numaralı aracıdır. Önlem alınmazsa ürün, EDR'ler ve bankalar tarafından kara listeye alınır. |
| 5 | **Kontrol düzlemi** (hesaplar, firma doğrulama, cihaz listesi, lisans) yeni bir parça olarak eklendi | BT firmaları "ID ezberleme" ile değil, **cihaz listesi ve teknisyen hesaplarıyla** çalışır. Satılacak ürün budur. |
| 6 | Klavye girdisi **scancode** ile gönderilir | Teknisyenin klavye düzeni ile müşterinin düzeni farklı olabilir (TR-Q, TR-F, EN). VK kodlarıyla Türkçe karakterler bozulur. |
| 7 | Performans yolu tanımlandı: **H.264 donanım kodlayıcı + doğrudan bağlantı** | JPEG karolar LAN'da yeterlidir. İnternette hem yavaş kalır hem de relay bant maliyetini artırır. Ana işletme gideri bant genişliğidir. |
| 8 | **Mühendislik disiplini:** CI, fuzz testi, ADR, sürümleme, bağımlılık politikası | Tek kişilik projenin 1 yıl ara verdikten sonra devam edebilmesi bunlara bağlıdır. |
| 9 | **Hukuk ve ticaret:** İşveren sözleşmesi, marka tescili, şirket, KVKK, sözleşmeler | Bunlar kod değildir ama ürünün satılabilmesi için zorunludur. Bir kısmı **hemen** yapılmalıdır. |
| 10 | **Dağıtım:** MSI (toplu kurulum), firma logolu "QuickSupport" exe'si | BT firmalarının en çok istediği ve satın alma kararını veren özellikler bunlardır. |

### v1'deki küçük tutarsızlıklar (düzeltildi)
- **Argon2** .NET standart kütüphanesinde yoktur. Kural 3 gereği **PBKDF2** (`Rfc2898DeriveBytes.Pbkdf2`) kullanılır.
- **Ed25519** .NET'in standart kütüphanesinde yoktur. Güncelleme imzası için **ECDSA P-256** kullanılır (hem Go hem .NET'te standart kütüphanede bulunur).
- **Ctrl+Alt+Del** yalnızca servis modunda değil, `SendSAS` API'si ve ilgili grup ilkesi ayarıyla çalışır (Faz 5).
- "Lisans ücreti yoktur" ifadesi, *bizim başkasına lisans ödemediğimiz* anlamındadır. Ürünün kendisi ücretli olacaktır (bkz. Bölüm 9).

---

## 1. Ürün

### Konumlandırma (tek cümle)
> **Türkiye'deki küçük BT firmaları için verisi Türkiye'de kalan, uçtan uca şifreli, TL ile faturalanan, firma logosuyla dağıtılabilen uzaktan destek yazılımı.**

### Kullanıcılar
| Rol | Kim? | Ne ister? |
|---|---|---|
| **Teknisyen** (viewer) | BT firmasının çalışanı veya serbest teknisyen | Hızlı bağlanmak, cihaz listesi, katılımsız erişim, dosya gönderme |
| **Son kullanıcı** (host) | KOBİ çalışanı | Kolay kullanım, kimin bağlandığını görmek, istediği an bağlantıyı kesebilmek |
| **Firma yöneticisi** (alıcı) | BT firmasının sahibi | Teknisyen hesapları, denetim kayıtları, makul fiyat, e-fatura, KVKK uyumu |

### Rakiplere karşı neden biz? (dürüst cevap)
En büyük rakip AnyDesk veya TeamViewer değil, **ücretsiz ve açık kaynaklı, kendi sunucunda çalıştırılabilen RustDesk**'tir. "Self-hosted ve ücretsiz" tek başına bir fark yaratmaz. Asıl farklarımız:
1. Türkçe arayüz, Türkçe destek, TL fiyat ve e-fatura
2. KVKK uyumu: Sunucular Türkiye'de, hazır veri işleyen sözleşmesi
3. **Doğrulanmış firma rozeti:** Müşteri ekranında "X Bilişim (doğrulanmış)" yazar. Bu, dolandırıcılığa karşı korur ve güven verir.
4. Firma logolu QuickSupport exe'si ve kolay MSI ile toplu kurulum
5. Yönetilen hizmet: Firma sunucu kurmakla uğraşmaz (isteyene self-host lisansı da verilir)

### Kapsam dışı (v1.0'da yok)
macOS, Linux ve mobil host · ses aktarımı · uzaktan yazdırma · VPN · **gizlilik modu (host ekranını karartma)**

### Başarı ölçütleri (v1.0)
- Bağlantı kurma süresi < 5 sn (ID girildikten sonra onay penceresi çıkana kadar)
- 1080p ofis kullanımında: LAN'da ≥ 25 fps, internette relay üzerinden ≥ 10 fps, gözle fark edilir gecikme yok
- Oturumların ≥ %99'u çökmeden tamamlanır
- Kapalı betadaki 5 firmadan en az 3'ü ücretli devam eder

---

## 2. Yol haritası

| Aşama | Fazlar | Sonuç | Tahmini süre |
|---|---|---|---|
| **A — Temel** | 0, 1, 2, 3, 4 | v0.1: Kendi VM'lerimizde çalışan, güvenli prototip | ~24 akşam |
| **B — Ürün çekirdeği** | 5, 6, 7, 8 | v0.5: Servis modu, hesaplar, hızlı görüntü, imzalı kurulum | ~31 akşam |
| **C — Ticarileşme** | 9 (paralel yürür), 10 | v1.0: Ücretli müşteriler | 2–3 ay |
| **D — Büyüme** | — | NAT delme, küçük QuickSupport, macOS viewer, oturum kaydı, entegrasyonlar | — |

Haftada ~4 akşamla v1.0'a kadar gerçekçi süre **8–10 ay**. Ayrıntılı takvim ve her fazın "nasıl"ı: `YOL-HARITASI.md`.

**Kural:** Yarım kalmış 4 faz yerine bitmiş 2 faz her zaman daha iyidir. Bir faz bitmeden diğerine geçilmez.

### Hemen yapılacak, kod dışı işler (ilk hafta)
- [ ] **İş sözleşmeni oku:** Fikri mülkiyet, "mesai dışı çalışmalar" ve **rekabet yasağı** maddelerine bak. Hedef pazarın (BT destek firmaları) işverenininkiyle aynı olabilir. Şüphe varsa bir avukata danış veya işverenden yazılı onay al. *(Bu proje için en büyük hukuki risk budur.)*
- [ ] **Marka araştırması:** TÜRKPATENT'te "FoxiGate" ve "FoxiDesk" için 9. ve 42. sınıflarda arama yap. "FoxiGate", Fortinet'in "FortiGate" markasına benziyor ve Fortinet markasını aktif olarak korur. Logo ve alan adına para harcamadan önce araştırmayı bitir. İsim `brand.json`'da tek satırda değişir ama **tescil masrafı, sonradan isim değiştirmekten çok daha ucuzdur.**

---

## 3. Mimari v2

```
                         ┌──────────────────────────────┐
                         │  Kontrol düzlemi (Faz 6)      │
                         │  foxidesk-server (Go)          │
                         │  hesaplar · firmalar · 2FA     │
                         │  cihaz listesi · lisans        │
                         │  teknisyen sertifikası imzası  │
                         └──────┬─────────────────┬──────┘
                          HTTPS │                 │ HTTPS
  [Teknisyen]                   │                 │                  [Müşteri]
  FoxiDesk.exe ──── TLS ───▶ ┌──┴─────────────────┴──┐ ◀──── TLS ──── FoxiDesk.exe / QuickSupport
  (viewer)                   │ Relay (Go)             │               (host, servis veya normal)
                             │ ID kaydı · eşleştirme  │
                             │ bayt aktarımı          │
                             └────────────────────────┘
        └────────── İÇ TLS (uçtan uca, karşılıklı cihaz sertifikası) ──────────┘
        └ ─ ─ ─ ─ ─ ─ Faz 7: Mümkünse doğrudan bağlantı (relay'siz) ─ ─ ─ ─ ─ ─ ┘

  Güncelleme sunucusu: imzalı manifest + Authenticode imzalı exe (Faz 8)
```

| Parça | Teknoloji | Faz |
|---|---|---|
| Relay | Go, yalnızca standart kütüphane | 1 |
| Masaüstü uygulaması | C# / .NET 10 (LTS), WinForms | 2–5 |
| Uçtan uca şifreleme | `SslStream` (iç TLS), ECDSA P-256 cihaz sertifikaları | 2 |
| Kontrol düzlemi + web konsolu | Go, `html/template`, SQLite (ADR ile istisna) | 6 |
| Görüntü kodlama | JPEG karo → Media Foundation H.264 | 2 → 7 |
| Kurulum | Tek dosya exe + MSI | 8 |

### Repo yapısı
```
foxidesk/
├── PLAN.md  CLAUDE.md  README.md  CHANGELOG.md  SECURITY.md  LICENSE
├── brand/brand.json            ← ürün adı, renkler (tek kaynak)
├── relay/                      ← Go relay
├── server/                     ← Go kontrol düzlemi (Faz 6)
├── app/
│   ├── FoxiDesk.Desktop/       ← arayüz (WPF)
│   ├── FoxiDesk.Core/          ← protokol, kimlik, güvenli kanal, ağ
│   ├── FoxiDesk.Capture/       ← ekran yakalama ve kodlama
│   ├── FoxiDesk.Service/       ← Windows servisi (Faz 5)
│   └── FoxiDesk.Tests/
├── installer/                  ← MSI (Faz 8)
├── docs/
│   ├── protocol.md  threat-model.md  security-checklist.md  test-plan.md  NEXT.md
│   └── adr/                    ← mimari karar kayıtları (001-...md)
└── .github/workflows/          ← CI
```

### Mimari kararlar (Faz 0'da `docs/adr/` altına yazılır)

| ADR | Karar | Kısa gerekçe |
|---|---|---|
| 001 | E2E kanal = relay üzerinden geçen bayt akışının içinde **ikinci bir TLS** (`SslStream`), karşılıklı sertifika ve parmak izi sabitleme | Kendi kripto birleşimimizi yazmamak (Kural 3) |
| 002 | Her kurulumun kalıcı bir **cihaz kimliği** vardır: ECDSA P-256 özel anahtar, DPAPI ile korunur | ID sahipliği, sabitleme ve güvenlik kodu buna dayanır |
| 003 | Relay yalnızca bayt taşır. Hesap ve lisans işleri **ayrı** bir kontrol düzleminde yapılır | Relay basit kalır, içerik görmez, kolayca ölçeklenir |
| 004 | Görüntü: önce JPEG karo, sonra H.264. Protokolde codec pazarlığı baştan bulunur | İleride geriye dönük uyumluluk korunur |
| 005 | Klavye: scancode + extended bayrağı. Unicode yalnızca yedek yöntemdir | Farklı klavye düzenleri arasında doğru çalışır |
| 006 | **Bağımlılık politikası:** Varsayılan standart kütüphanedir. İstisna yalnızca ADR ile yapılır. İzin verilen lisanslar MIT, BSD, Apache-2.0 ve ISC'dir. GPL, AGPL ve SSPL yasaktır | Hukuki ve güvenlik riskini sınırlar |

### Uçtan uca güvenlik akışı (ADR-001/002 özeti)
1. **İlk açılış:** Uygulama kendinden imzalı bir ECDSA P-256 cihaz sertifikası üretir. Özel anahtar DPAPI ile korunur (servis modunda makine kapsamında).
2. **Kayıt:** Host relay'e açık anahtarını gönderir. Relay rastgele bir `nonce` yollar, host bunu imzalar. İlk kayıtta ID bu açık anahtara bağlanır. **Relay hiçbir gizli bilgi görmez.**
3. **Eşleştirme:** Bu adım v1'deki gibidir (`connect` → `incoming` → `join`).
4. **İç TLS:** Viewer TLS istemcisi, host TLS sunucusu olur. İki taraf da sertifika sunar (karşılıklı kimlik doğrulama).
   - Viewer, host sertifikasını **ilk bağlantıda kaydeder** ("Bilinen cihazlar"). Sonraki bağlantılarda sertifika değişmişse büyük bir uyarı gösterir.
   - Host, onay penceresinde viewer'ın kimliğini gösterir: Aşama A'da girilen ad ve parmak izi, Faz 6'dan sonra **"Doğrulanmış firma: X Bilişim — Teknisyen: Ali"**.
5. **Güvenlik kodu:** `SHA-256(sıralı(hostParmakİzi, viewerParmakİzi))` değerinin ilk 6 hanesi. Araya biri girmişse (MITM) iki ekrandaki kodlar farklı çıkar.
6. **Uygulama mesajları** TLS'in içinde gönderilir: `[4 bayt uzunluk][1 bayt tip][içerik]`. Nonce, replay ve anahtar yenileme TLS'in işidir.
7. **TLS sürümü:** En az 1.2, mümkünse 1.3. (Windows 10'un yerleşik TLS katmanı 1.3'ü resmi olarak desteklemez. TLS 1.2 + ECDHE + AES-GCM güvenlidir.)

---

## 4. Fazlar

Süreler, akşamları birkaç saatlik çalışmaya göre yapılmış kaba tahminlerdir. Her faz **ayrı bir branch**'te geliştirilir (`faz/1-relay` gibi).

---

## AŞAMA A — Temel

### Faz 0 — Hazırlık (1–2 akşam)
- [ ] Git reposu (GitHub'da özel repo), `.gitignore`, `CLAUDE.md`, `brand/brand.json`, `README.md`
- [ ] `LICENSE`: şimdilik "Tüm hakları saklıdır" (açık kaynak kararı sonra verilecek)
- [ ] `SECURITY.md`, `docs/threat-model.md` iskeleti, `docs/adr/001-006`
- [ ] Sürümleri sabitle: `global.json` (.NET SDK), `go.mod` (Go sürümü)
- [ ] .NET ayarları: `Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest`, NuGet kilit dosyası (`RestorePackagesWithLockFile`)
- [ ] **CI (GitHub Actions):** Go için `vet`, `test -race`; .NET için `build` + `test` (Windows runner). Özel repolarda Windows dakikaları 2 kat sayılır, bu yüzden Windows işi yalnızca PR'da çalışır.
- [ ] `main` branch'i korumalı: Doğrudan push yapılmaz, CI yeşil olmadan birleştirilmez.
- [ ] GitHub hesabında 2FA açık. Kurtarma kodları güvenli bir yerde.
- [ ] Test ortamı: Kendi bilgisayarında 2 VM (işyeri ESXi'si **kullanılmaz**). Mümkünse biri Windows 10, diğeri Windows 11 olsun. Birinde %150 DPI ayarı yapılsın. Ayrıca TR-Q klavye düzeni olsun.
- **Bitti sayılır:** `dotnet build`, `go build` ve CI yeşil.

### Faz 1 — Relay sunucusu (4–6 akşam)
- [ ] **Önce** `docs/protocol.md` yazılır. Handshake'te `"v":1` (protokol sürümü) bulunur. Bilinmeyen alanlar yok sayılır.
- [ ] ID: 9 haneli, `crypto/rand` ile rastgele üretilir (sıralı olmaz, tahmin edilemez).
- [ ] Kayıt: açık anahtar + imzalı nonce (bkz. Bölüm 3). `ids.json` atomik yazılır (geçici dosya → fsync → rename).
- [ ] Eşleştirme ve iki yönlü bayt aktarımı. Bir taraf kapanınca diğeri de temiz şekilde kapanır.
- [ ] TLS: Sertifika yoksa kendinden imzalı sertifika üretilir ve SHA-256 parmak izi yazdırılır. Uygulama bu parmak izini sabitler. En düşük sürüm TLS 1.2'dir.
- [ ] **Sınırlar:** Handshake için 10 sn zaman aşımı · en fazla 4 KB handshake satırı · IP başına dakikada 10 bağlanma denemesi · bekleyen oturum için 15 sn zaman aşımı · **hedef ID başına dakikada 5 bağlanma isteği** (onay penceresi spamına karşı) · IP başına en fazla eşzamanlı bağlantı · boşta kalan oturum için zaman aşımı
- [ ] Ayarlar bayrak veya ortam değişkeniyle verilir. Loglar `log/slog` ile yazılır, **yalnızca meta veri** içerir (zaman, ID, IP, süre, bayt sayısı).
- [ ] `/healthz` ve `expvar` metrikleri yalnızca localhost'tan erişilebilir.
- [ ] Temiz kapanma (SIGTERM gelince yeni bağlantı kabul edilmez, mevcutlar bitirilir)
- [ ] Testler: birim testleri · host/viewer simülasyonuyla uçtan uca test · `-race` · **Go fuzz testi** (handshake ayrıştırıcısı)
- [ ] `relay/deploy/`: systemd birim dosyası, kurulum notu
- **Bitti sayılır:** İki test istemcisi relay üzerinden mesajlaşıyor, testler ve fuzz (5 dk) geçiyor.

### Faz 2 — Ekranı görme (6–8 akşam)
- [ ] `FoxiDesk.Core`: relay istemcisi, `DeviceIdentity` (sertifika + DPAPI), `SecureChannel` (iç TLS + sabitleme), çerçeveleme
- [ ] Arayüz: "Benim ID'm", "Bağlan" kutusu, bağlantı durumu, bilinen cihazlar listesi
- [ ] **Onay penceresi:**
  - Bağlanan kişinin adı, güvenlik kodu ve uyarı metni gösterilir: *"Bu kişiyi tanımıyorsanız REDDEDİN. Bankanız veya devlet kurumları sizi asla bu şekilde aramaz."*
  - Varsayılan odak **Reddet** düğmesindedir (yanlışlıkla Enter'a basılınca kabul edilmez).
  - 30 saniye içinde yanıt verilmezse istek otomatik olarak reddedilir.
- [ ] Ekran yakalama: **DXGI Desktop Duplication** (değişen bölgeleri hazır verir). Desteklenmeyen durumlarda GDI BitBlt'e düşülür.
- [ ] Görüntü: 64×64 karolar, yalnızca değişenler JPEG olarak gönderilir. Fare imleci (konum + şekil) ayrı mesajla gönderilir.
- [ ] **Geri basınç (backpressure):** Viewer aldığı kareleri onaylar. Yolda en fazla N kare bulunabilir. Ağ yavaşsa eski kareler biriktirilmez, **en güncel ekran** gönderilir. (Bu yapılmazsa TCP'de gecikme saniyelerce birikir.)
- [ ] DPI farkındalığı: manifest'te `PerMonitorV2`
- [ ] Viewer penceresi: ölçekleme, tam ekran
- **Bitti sayılır:** VM'den VM'e ekran akıcı görünüyor (LAN'da 1080p ≥ 15 fps) · relay trafiğinde ve loglarında görüntü verisi yok (test edilir) · relay sertifikası değiştirilince bağlantı reddediliyor · host sertifikası değişince uyarı çıkıyor.

### Faz 3 — Kontrol (4–5 akşam)
- [ ] Klavye: scancode + extended bayrağı (`SendInput`). Odak kaybolunca veya bağlantı kopunca **basılı kalan tüm tuşlar bırakılır** (takılı Ctrl/Shift olmaz).
- [ ] Fare: Sanal masaüstüne göre normalize edilmiş mutlak koordinatlar. Sol, sağ ve orta tık, tekerlek.
- [ ] Not: Windows (UIPI), yönetici olarak çalışan pencerelere girdi gönderilmesini engeller. Arayüzde "Yönetici olarak çalıştır" önerisi gösterilir. Tam çözüm Faz 5'tedir.
- [ ] **İzinler:** Onay penceresinde "Görüntüle / Kontrol et / Pano" seçenekleri bulunur. **Yalnızca izleme** modu desteklenir.
- [ ] Pano: yalnızca metin, en fazla 1 MB, yalnızca oturum açıkken. Host bunu kapatabilir.
- [ ] Çoklu monitör seçimi
- [ ] Ctrl+Alt+Del düğmesi (Faz 5'e kadar pasif)
- **Bitti sayılır:** Test matrisi geçiyor (TR-Q → TR-Q, TR-Q → EN-US, EN-US → TR-Q): Not Defteri'nde `ğüşıöçİĞÜŞÖÇ @ € { } [ ] \ |` doğru yazılıyor.

### Faz 4 — Güvenlik sertleştirme (3–5 akşam)
- [ ] Host ekranında oturum boyunca **her zaman görünen** bant: "FoxiDesk ile bağlı: [ad / ID] — [Bağlantıyı kes]". Uzaktaki kişi bu bandı gizleyemez. Bildirim alanında ayrıca bir simge bulunur.
- [ ] Yerel denetim logu: `%ProgramData%\FoxiDesk\audit.log` (kim, hangi parmak izi, ne zaman, ne kadar süre, hangi izinler)
- [ ] Spama karşı koruma: "Bu cihazı engelle" düğmesi · 3 reddedilen istekten sonra 10 dakika sessiz mod
- [ ] `docs/threat-model.md` tamamlanır (STRIDE: kimlik sahteciliği, kurcalama, inkâr, bilgi sızıntısı, hizmet engelleme, yetki yükseltme)
- [ ] Taramalar: `dotnet list package --vulnerable`, `govulncheck`, `staticcheck`, .NET analizcileri
- [ ] Claude Code ile `/security-review` ve `/code-review`
- [ ] `docs/security-checklist.md`: Bölüm 5'teki her kural için "nasıl doğrulandı" satırı
- **Bitti sayılır:** Kontrol listesinin tamamı işaretlendi, v0.1.0 etiketi atıldı.

### Her aşamanın sonunda (Aşama A, B ve C bitince)
- [ ] Tüm işler `main`'e birleştirildi, sürüm etiketi atıldı, GitHub'a gönderildi.
- [ ] `docs/NEXT.md` güncel: nerede kalındı, sıradaki 3 adım, bilinen hatalar
- [ ] **Sırlar** (relay TLS anahtarı, imza anahtarları) şifreli olarak **iki ayrı** çevrimdışı yere yedeklendi. Repoya asla konmaz.
- [ ] Kullanılmayan, internete açık test sunucusu kapatıldı.
- **Bitti sayılır:** Başka bir bilgisayarda repo klonlanıp yalnızca `README` + `NEXT.md` okunarak proje derlenebiliyor.

---

## AŞAMA B — Ürün çekirdeği

### Faz 5 — Servis modu, katılımsız erişim, dosya transferi (6–9 akşam)
- [ ] Windows servisi (SYSTEM) + kullanıcı oturumunda çalışan ajan süreci (`WTSGetActiveConsoleSessionId`, `CreateProcessAsUser`). Oturum açma ekranı ve UAC (güvenli masaüstü) görülebilir ve kontrol edilebilir.
- [ ] Ctrl+Alt+Del: `SendSAS` + `SoftwareSASGeneration` ilkesi
- [ ] **Katılımsız erişim** (varsayılan olarak **kapalı**):
  - Açmak için yerel yönetici yetkisi (UAC onayı) gerekir.
  - Şifre PBKDF2-SHA256 ile saklanır (≥ 600.000 tekrar, rastgele salt).
  - **İki koşul birden aranır:** Şifre doğru olmalı **ve** bağlanan cihaz (veya Faz 6 sonrasında teknisyen hesabı) izin listesinde olmalıdır.
  - Yanlış denemelerde bekleme süresi artar, 10 yanlıştan sonra 1 saat kilitlenir. Her deneme denetim loguna yazılır.
- [ ] Dosya transferi: parçalı, kaldığı yerden devam eden, SHA-256 ile doğrulanan aktarım. **Dizin dışına çıkma (path traversal) engellenir** (`..`, mutlak yol, sembolik bağlantı). Boyut sınırı vardır. Host isterse her dosya için ayrıca onay verir.
- **Bitti sayılır:** Kullanıcı oturumu açılmamış bir VM'e bağlanılıp oturum açılabiliyor. UAC penceresi uzaktan onaylanabiliyor.

### Faz 6 — Kontrol düzlemi v1 (8–12 akşam)
- [ ] `server/` (Go): firma ve teknisyen hesapları. Teknisyenler için **TOTP 2FA zorunludur**. Şifreler PBKDF2 ile saklanır.
- [ ] **Firma doğrulama:** Vergi levhası ile elle onay. Onaylı firmanın teknisyen sertifikasını sunucu imzalar. Host'un onay penceresinde "✔ Doğrulanmış firma" görünür.
- [ ] Relay, `connect` isteğini yalnızca geçerli bir teknisyen jetonuyla kabul eder. Host isterse anonim bağlantıya izin verebilir.
- [ ] Cihaz kaydı: Bir müşteri cihazı firmaya bağlanır. Cihaz listesi çevrimiçi/çevrimdışı durumuyla gösterilir, gruplar oluşturulabilir.
- [ ] Merkezi oturum meta verisi kaydı (kim, hangi cihaz, ne zaman; **içerik yok**). Dışa aktarma (CSV)
- [ ] Lisans: firma başına teknisyen koltuk sayısı
- [ ] Basit web konsolu: sunucu tarafında `html/template` ile üretilir (SPA yok).
- [ ] Veritabanı: SQLite (ADR-007 ile bağımlılık istisnası; saf Go sürücüsü). Günlük şifreli yedek alınır.
- **Bitti sayılır:** İki firma ve üç teknisyenle uçtan uca senaryo çalışıyor. Bir firmanın teknisyeni diğer firmanın cihazlarını göremiyor (yetki testi).

### Faz 7 — Performans (6–10 akşam)
- [ ] H.264: Media Foundation donanım kodlayıcıları (Intel / NVIDIA / AMD). Uygun kodlayıcı yoksa JPEG karolara düşülür. Viewer'da MF ile çözülür.
- [ ] Uyarlanabilir kalite: RTT ve bant ölçümüne göre bit hızı ve fps ayarlanır.
- [ ] **Doğrudan bağlantı:** Önce aynı LAN denenir, sonra NAT delme (hole punching), olmazsa relay kullanılır. İç TLS ve güvenlik aynı kalır. Bu, relay bant maliyetini ciddi oranda düşürür.
- [ ] Ölçüm: Oturum başına fps, gecikme ve bant genişliği metrikleri (yalnızca sayılar)
- **Bitti sayılır:** 10 Mbit internet bağlantısında 1080p ≥ 20 fps. Doğrudan bağlantı oranı ölçülüyor.

### Faz 8 — Dağıtım, güncelleme, imzalama (4–6 akşam + ücretli adım)
- [ ] Tek dosya exe (`PublishSingleFile`). Ayrıca yalnızca host olarak çalışan küçük bir **QuickSupport** exe'si
- [ ] **Firma logolu QuickSupport:** Firmanın logosu ve adı bulunur, firmaya otomatik bağlanır. Web konsolundan indirilir.
- [ ] MSI paketi: sessiz kurulum, parametreler (firma kodu, katılımsız erişim kapalı/açık). GPO ve Intune ile dağıtılabilir.
- [ ] **Otomatik güncelleme:**
  - Manifest ECDSA P-256 ile imzalanır. Açık anahtar uygulamaya gömülür.
  - İndirilen exe'nin Authenticode imzası ve yayıncısı ayrıca kontrol edilir.
  - Sürüm hiçbir zaman geriye düşmez (rollback koruması).
  - "Beta" ve "kararlı" kanallar ayrıdır. Güncelleme önce küçük bir gruba açılır.
- [ ] ⚠️ **Kod imzalama sertifikası (ücretli):** 2023'ten beri özel anahtarın donanımda (HSM, token veya bulut imzalama hizmeti) tutulması zorunludur. Seçenekleri o tarihteki fiyat ve uygunluk koşullarına göre karşılaştır. EV sertifikası artık SmartScreen itibarını anında vermez; itibar zamanla oluşur.
- [ ] Antivirüs üreticilerine yanlış pozitif bildirimi: Microsoft (WDSI), Xcitium ve diğerleri
- [ ] SBOM (yazılım malzeme listesi) ve yayın notları
- **Bitti sayılır:** Temiz bir Windows'ta MSI sessizce kuruluyor, imza geçerli görünüyor, otomatik güncelleme v0.5.0'dan v0.5.1'e geçiyor.

---

## AŞAMA C — Ticarileşme

### Faz 9 — Hukuk, şirket, ödeme (Aşama B ile paralel; kod değil)
- [ ] **Şirket:** Mali müşavirle görüş (şahıs şirketi mi, limited mi?). E-fatura / e-arşiv kurulumu. Ödeme altyapısı için şirket gerekir.
- [ ] **Marka tescili:** Aşama A'daki araştırma olumluysa 9. ve 42. sınıflarda başvuru yap.
- [ ] **KVKK** (bir avukatla teyit et):
  - Müşteri firma *veri sorumlusu*, biz *veri işleyen* oluruz. Veri işleme sözleşmesi şablonu hazırlanır.
  - Aydınlatma metni ve gizlilik politikası
  - Sunucular Türkiye'de olursa yurt dışı aktarım yükümlülükleri ortadan kalkar veya basitleşir.
  - Log saklama süreleri belirlenir ve süre dolunca kayıtlar otomatik silinir.
- [ ] **Sözleşmeler:** Kullanıcı lisans sözleşmesi (EULA), hizmet sözleşmesi, **kabul edilebilir kullanım politikası** (dolandırıcılık veya izinsiz erişim yapan hesap derhal kapatılır).
- [ ] **Web sitesi:** ürün, fiyat, indirme, Türkçe dokümantasyon, durum sayfası, `security.txt`, kötüye kullanım bildirimi adresi
- [ ] Ödeme altyapısı (yerli sanal POS veya abonelik hizmeti)

### Faz 10 — Beta → v1.0 (takvim olarak 8–12 hafta)
- [ ] Kapalı beta: 3–5 tanıdık BT firması, ücretsiz, haftalık geri bildirim
- [ ] Çökme raporlama: isteğe bağlı, kendi sunucumuza gider, kişisel veri içermez.
- [ ] **Bağımsız güvenlik incelemesi:** Bütçe varsa dış pentest, yoksa en azından bağımsız bir güvenlik uzmanına kod ve tasarım incelemesi. Bulguların tamamı kapatılır.
- [ ] Açık bildirim politikası: `SECURITY.md`'de 90 günlük süreç
- [ ] **Operasyon:** Çalışma süresi izleme, sertifika bitiş uyarısı, disk alarmı · günlük şifreli yedek + **geri yükleme testi** · olay müdahale planı (`docs/incident-response.md`: imza anahtarı çalınırsa, relay ele geçirilirse, veri sızarsa ne yapılır)
- [ ] Destek kanalı ve SLA metni (tek kişi olduğun gerçekçi şekilde yazılmalı)
- [ ] **v1.0 çıkış kriterleri:** Bölüm 1'deki başarı ölçütleri karşılanıyor, pentest bulguları kapatılmış, Faz 9'daki tüm sözleşmeler yayında.

---

## 5. Güvenlik kuralları (pazarlık yok)

1. **Gizli mod yok.** Program, karşı taraf bilmeden çalışamaz. Ekranda her zaman görünür bir gösterge olur. Gizlilik modu (host ekranını karartma) da yoktur.
2. **Varsayılan: her bağlantıda onay.** Katılımsız erişimi yalnızca bilgisayarın sahibi, yönetici yetkisiyle ve bilinçli olarak açar.
3. **Kendi şifreleme algoritmamızı veya protokolümüzü yazmıyoruz.** Yalnızca .NET ve Go standart kütüphanelerindeki hazır yapılar kullanılır. Kanal şifrelemesi için TLS kullanılır (ADR-001).
4. **Relay ve kontrol düzlemi hiçbir zaman içerik görmez.** Görüntü, tuş vuruşu, pano ve dosya loglanmaz. Yalnızca meta veri tutulur (zaman, ID, IP, süre, bayt sayısı).
5. **Başkasının kodunu kopyalamıyoruz.** RustDesk AGPL lisanslıdır. Fikir alınabilir, kod alınmaz. Bağımlılıklar ADR-006'ya uyar.
6. Sırlar (anahtarlar, şifreler, sertifikalar) **asla** repoya girmez.
7. Her faz sonunda Claude Code, değişen kodun güvenlik açısından kısa bir özetini yazar.
8. **İmza ve güncelleme anahtarları en değerli varlıklardır.** Donanımda veya çevrimdışı tutulurlar, CI'a ve sunuculara konmazlar. (Ders: 2024'te bir uzaktan erişim üreticisinin sistemleri ele geçirildi ve kod imzalama sertifikalarını iptal etmek zorunda kaldı.)
9. **Ağdan gelen her girdi düşman kabul edilir.** Boyutu ve biçimi doğrulanır, sınırlar uygulanır, dosya yolları temizlenir.
10. **Teknisyen hesaplarında 2FA zorunludur.**
11. **En az yetki:** İzinler (görüntüleme, kontrol, pano, dosya) ayrı ayrı verilir. Yalnızca izleme modu vardır.
12. **Kötüye kullanıma sıfır tolerans:** Onay penceresindeki uyarı metni kaldırılamaz. Dolandırıcılıkta kullanılan hesap kapatılır.

---

## 6. Mühendislik standartları

- **Branch ve PR:** Her faz `faz/N-ad` branch'inde geliştirilir. PR açılır, CI yeşil olur, Claude ile `/code-review` ve `/security-review` yapılır, sonra squash ile birleştirilir.
- **Sürümleme:** Uygulama için SemVer (`0.1.0` …). Protokol sürümü ayrı tutulur. Kural: Yeni istemci en az bir önceki protokol sürümüyle konuşabilmelidir.
- **CHANGELOG.md:** Her birleştirmede güncellenir.
- **Testler:** birim testleri · relay entegrasyon testleri · fuzz testleri · her faz için VM üzerinde elle yapılan kontrol listesi (`docs/test-plan.md`)
- **Log kuralı:** İçerik yok, kişisel veri en az seviyede tutulur, şifreler ve jetonlar asla loglanmaz.
- **Kod biçimi:** `gofmt`, `.editorconfig`, uyarılar hata sayılır.

---

## 7. Operasyon ve maliyet

| Dönem | Relay ve sunucu | Not |
|---|---|---|
| Aşama A | Evde + port yönlendirme, **yalnızca test sırasında açık** | Test bitince kapatılır |
| Beta | Türkiye'de bir VPS | KVKK açısından en basit seçenek |
| v1.0+ | İki sunucu (yedeklilik), gerekirse ikinci bölge | Doğrudan bağlantı oranı arttıkça maliyet düşer |

- **Ana maliyet bant genişliğidir.** JPEG karolarla aktif bir oturum kabaca 1–5 Mbit/sn tüketir. Faz 7 (H.264 + doğrudan bağlantı) bu yüzden hem kalite hem de maliyet için önemlidir.
- **Tek kişi riski:** Sen ulaşılamazken müşterilerin bağlantısı kesilmemeli. Sunucu kurulumu belgelenmeli (`docs/ops.md`), izleme alarmları telefona gelmeli. İleride güvendiğin ikinci bir kişiye acil erişim verilmeli.

---

## 8. Riskler

| Risk | Etki | Önlem |
|---|---|---|
| İşveren sözleşmesi (fikri mülkiyet / rekabet yasağı) | **Çok yüksek**: Ürün elinden çıkabilir | Aşama A'nın ilk haftasında sözleşmeyi oku, gerekirse avukata danış veya yazılı onay al |
| Uzun ara verme (tek kişilik proje) | Orta | Her aşama sonunda kontrol listesi, `NEXT.md`, ADR'ler |
| Marka ("FoxiGate" ↔ "FortiGate") | Yüksek: Yayından sonra isim değiştirmek zorunda kalınabilir | Para harcamadan önce TÜRKPATENT araştırması, sonra tescil |
| EDR ve antivirüs engeli | Yüksek | Kod imzalama, üreticilere bildirim, itibar oluşturma, şeffaf davranış (gizli mod yok) |
| Dolandırıcılıkta kullanılıp kara listeye alınma | Yüksek | Firma doğrulama, uyarı metinleri, kötüye kullanım politikası, hızlı hesap kapatma |
| Tedarik zinciri saldırısı (güncelleme ve imza) | Çok yüksek | Kural 8, imzalı manifest, rollback koruması, aşamalı dağıtım |
| Ücretsiz rakip (RustDesk self-host) | Orta | Bölüm 1'deki farklar: Türkçe, KVKK, doğrulanmış firma, yönetilen hizmet |
| Performans (zayıf internet) | Orta | Faz 7 |
| Bant maliyeti | Orta | Doğrudan bağlantı, fiyatlandırmada hesaba katma |

---

## 9. Açık kararlar (önerilerle)

| Karar | Öneri | Ne zaman? |
|---|---|---|
| WinForms mi, WPF mi? | **WinForms**, gerekirse sonra değiştirilir | Karar verildi |
| E2E: Kendi AesGcm çerçevemiz mi, iç TLS mi? | **İç TLS (ADR-001)**. Kullanıcının onayı gerekiyor | Faz 0 |
| Açık kaynak mı, kapalı mı? | Kod kapalı, ama **protokol ve güvenlik dokümanları herkese açık** (güven için). Faz 10'dan önce yeniden değerlendirilir | Faz 4 sonrası |
| Gelir modeli | **Teknisyen (eşzamanlı oturum) başına aylık TL, uç cihaz sayısı sınırsız** + isteyen firmaya yıllık self-host lisansı. Bireysel ve ticari olmayan kullanım ücretsiz olabilir (tanıtım için) | Beta sırasında 5 firmayla fiyat konuşulur |
| Kontrol düzlemi veritabanı | SQLite (ADR-007) | Faz 6 |
| Ürün ve marka adı | TÜRKPATENT araştırmasına göre karar verilir | Aşama A, ilk hafta |

---

## 10. Claude Code ile çalışma şekli

**Her faz için:**
> `Faz N'ye başla. Önce yapacağın işi madde madde özetle, onayımı bekle. Bitince test adımlarını yaz.`

**Faz sonunda:**
> `/code-review` → `/security-review` → `Faz N'nin güvenlik özetini yaz, CHANGELOG'u ve NEXT.md'yi güncelle.`

**Kurallar (CLAUDE.md'ye de yazılır):**
- Her faz ayrı bir git branch'inde geliştirilir, test edilince birleştirilir.
- Kullanıcı yeni başlıyor: Açıklamalar kısa ve basit olmalı, komutlar kopyala-yapıştır hazır verilmeli.
- Belirsiz bir durumda tahmin yürütülmez, kullanıcıya sorulur.
- Güvenlik kurallarına veya bir ADR'ye aykırı bir istek gelirse uyarılır ve yapılmaz.
- Yeni bir bağımlılık eklemek için önce ADR yazılır ve onay alınır.
- Bir faz yarım kalacaksa `NEXT.md`'ye nerede kalındığı yazılır.
