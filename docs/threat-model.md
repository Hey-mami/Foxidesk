# Tehdit modeli (v0.1)

> Kapsam: `faz/2-uygulama` dalındaki Go relay, `FoxiDesk.Core`, `FoxiDesk.Windows` ve `FoxiDesk.App`.
> Yöntem: veri akışı + güven sınırları → varlıklar → saldırgan türleri → bileşen başına STRIDE.
> Son inceleme: S1-4 (güvenlik mühendisi). Kontrol listesi: [`security-checklist.md`](security-checklist.md).
> Kod referansları `dosya:satır` biçimindedir ve bu incelemenin yapıldığı sürüme göredir.

## 1. Sistem ve veri akışı

```
 ┌───────────── Teknisyen PC'si ─────────────┐                         ┌────────────── Müşteri PC'si ──────────────┐
 │ FoxiDesk.App (viewer)                      │                         │ FoxiDesk.App (host)                         │
 │  ViewerForm/RemoteView ── ViewerSession    │                         │ HostAgent ── HostSession ── IHostPlatform   │
 │  known_hosts.json  settings.json  app.log  │                         │ ConsentForm  SessionBanner  audit.log       │
 │  CNG cihaz anahtarı (kullanıcı deposu)     │                         │ CNG cihaz anahtarı · DXGI/GDI · SendInput   │
 └──────────────┬─────────────────────────────┘                         └──────────────┬──────────────────────────────┘
          [GS-2]│ dış TLS (relay SPKI pin)                                     [GS-2] │ dış TLS (relay SPKI pin)
                ▼                                                                       ▼
            ┌────────────────────────── Relay (Go, internete açık) ────────────────────────┐
            │ register/challenge/proof → ID · connect → incoming(sid) → join → paired       │
            │ ids.json · relay-key.pem · slog JSON (yalnızca meta veri)                     │
            └───────────────────────────────────────────────────────────────────────────────┘
                └──────────── [GS-1] iç TLS: viewer=istemci, host=sunucu, karşılıklı sertifika ────────────┘
                              (relay yalnızca şifreli bayt görür; çerçeveler: HELLO, CONSENT, TILES …)
```

### Güven sınırları

| # | Sınır | Neye güvenilmez? |
|---|---|---|
| GS-1 | Viewer ↔ host (iç TLS, uçtan uca) | Karşı uç. Host için viewer, viewer için host düşmandır (ikisi de kötü niyetli olabilir). |
| GS-2 | İstemci ↔ relay (dış TLS) | Ağ ve relay. Relay ele geçirilmiş sayılır; yalnızca eşleştirme ve bayt taşıma yapar. |
| GS-3 | Ağ ↔ relay süreci | İnternetteki herkes. Relay, kimliği doğrulanmamış bağlantılara karşı ayakta kalmalı. |
| GS-4 | Uygulama ↔ yerel makine | Aynı kullanıcıyla çalışan diğer süreçler, diğer yerel kullanıcılar, dosya sistemi. |
| GS-5 | Uzak kontrol ↔ yerel kullanıcı (host) | Onay verilmiş bir viewer bile, onay kapsamı (izinler) dışında hiçbir şey yapamamalı. |

### Akış özeti
1. Host relay'e bağlanır, SPKI pini doğrular (`RelayConnection.cs:72`), `register` + imzalı `proof` gönderir. İmza relay pinine bağlıdır (`RelayClient.cs:32`, `host.go:132`). Relay ID'yi açık anahtarın özetine bağlar (`idstore.go`).
2. Viewer `connect(id)` gönderir. Relay host'a `incoming(sid)` yollar; host yeni bir veri bağlantısıyla `join(sid)` yapar; relay iki ucu birbirine bağlar ve yalnızca bayt kopyalar (`pipe.go`).
3. İç TLS kurulur (`SecureChannel.cs`). Viewer host anahtarını TOFU ile doğrular; iki taraf da 6 haneli güvenlik kodunu hesaplar.
4. HELLO alışverişi → host onay penceresi (en fazla 30 sn, varsayılan RET) → CONSENT (izinler) → ekran/imleç akışı; viewer'dan yalnızca izin verilen girdi kabul edilir (`HostSession.cs:281-320`).

## 2. Varlıklar

| Varlık | Nerede | Neden değerli |
|---|---|---|
| Ekran içeriği (TILES/CURSOR) | Host bellek, iç TLS içinde | Parolalar, kişisel veri, banka ekranları (KVKK) |
| Tuş vuruşları / fare (INPUT_*) | Viewer → host | Uzaktan komut çalıştırma = host üzerinde kullanıcının tüm yetkisi |
| Pano (CLIPBOARD) | İki yönde | Sık sık parola ve gizli anahtar içerir |
| Cihaz özel anahtarları | Windows: CNG kullanıcı deposu (dışa aktarılamaz); test/Linux: PKCS#12 (0600) | Kimlik taklidi, TOFU'nun ve ID sahipliğinin temeli |
| Relay TLS anahtarı (`relay-key.pem`) | Relay `state/` (0600, dizin 0700) | Çalınırsa ağdaki saldırgan relay'i taklit eder (iç TLS yine korur, ama bkz. B-1) |
| `ids.json` | Relay `state/` | ID ↔ anahtar bağı; bozulursa ID'ler başka anahtarlara verilebilir |
| `known_hosts.json` | Viewer `%AppData%` | TOFU kaydı; değiştirilirse MITM fark edilmez |
| `settings.json` (relay pini, engellenen cihazlar) | `%AppData%` | Pin değiştirilirse sahte relay kabul edilir |
| Denetim logu (`audit.log`) | `%ProgramData%` veya `%AppData%` | İnkâr edilemezlik (kim, ne zaman, hangi izinler) |
| Kullanılabilirlik (relay, host'un desteğe erişimi) | Relay | Ürünün satılabilirliği |
| *Gelecek:* güncelleme imza anahtarı, Authenticode sertifikası, kontrol düzlemi CA anahtarı | Henüz yok (Faz 6/8) | Tedarik zinciri: tüm müşterilere kod çalıştırma (AnyDesk 2024 dersi) |

## 3. Saldırgan türleri

| Kod | Saldırgan | Yetenek | Amaç |
|---|---|---|---|
| A1 | **Teknik destek dolandırıcısı** | Kurbanın ID'sini telefonda ister, kendi viewer'ını kullanır, sosyal mühendislik yapar | Onay aldırıp banka hesabına girmek |
| A2 | **Kötü niyetli / ele geçirilmiş relay** | Tüm relay trafiğini görür, bağlantıları istediği yere yönlendirir, kendi TLS anahtarını kullanır | İç TLS'i kırmak (MITM), meta veri toplamak, hizmeti kesmek |
| A3 | **Ağdaki saldırgan (MITM)** | Paketleri okur/değiştirir, DNS'i zehirler; relay anahtarı yok | Relay'i taklit etmek, oturumu okumak |
| A4 | **Kötü niyetli viewer** | ID'yi bilen herkes; kendi yazdığı istemci | Onaysız girdi/pano, host'u çökertmek, host hakkında bilgi toplamak |
| A5 | **Kötü niyetli host** (ör. teknisyene tuzak kuran müşteri/dolandırıcı) | Kendi host istemcisi | Teknisyenin bilgisayarını çökertmek, panosunu okumak, ona dosya/metin itmek |
| A6 | **Yerel zararlı yazılım** | Aynı kullanıcı (veya başka yerel kullanıcı) olarak kod çalıştırır | Anahtar/known_hosts/ayar değiştirmek, kimlik kullanmak, logu silmek |
| A7 | **DoS saldırganı / botnet** | Çok sayıda IP (IPv6'da çok sayıda /64) | Relay'i veya belirli bir host'u erişilemez kılmak |

## 4. STRIDE — bileşen başına

Kısaltmalar: **S** kimlik sahteciliği · **T** kurcalama · **R** inkâr · **I** bilgi sızıntısı · **D** hizmet engelleme · **E** yetki yükseltme. Kalan risk: Düşük / Orta / Yüksek.

### 4.1 Relay (Go)

| STRIDE | Tehdit | Mevcut önlem (kod) | Kalan risk |
|---|---|---|---|
| S | Başkasının ID'sini almak (A4/A7) | ID, açık anahtarın SHA-256'sına bağlı; `proof` imzası doğrulanır (`host.go:66`); kanonik P-256 SPKI zorunlu (`host.go:114-118`); test `TestWrongSignatureRejected`, `TestRegisterRejectsBadKeys` | Düşük |
| S | Host'un imzasını başka bir relay'e tekrar oynatmak (A2) | İmzalanan veri relay pinini içerir (`host.go:132`, `RelayClient.cs:32`); test `TestWrongSignatureRejected` (yanlış pin) | Düşük |
| S | `sid` tahmin edip başkasının oturumuna `join` olmak (A4) | 128 bit `crypto/rand` (`session.go:191`), tek kullanımlık (`TestSidIsSingleUse`); ayrıca iç TLS host'u doğrular | Düşük |
| T | Aktarılan baytları değiştirmek (A2/A3) | İç TLS bütünlüğü (GS-1); relay baytları yorumlamaz (`pipe.go`) | Düşük |
| T | `ids.json` bozulması | Atomik yazma (geçici dosya → fsync → rename → dizin fsync, `idstore.go:137`), 0600; bozuk dosyada açılmaz (`TestOpenRejectsCorruptFiles`) | Düşük |
| R | Kim kime bağlandı? | Meta veri logu: ts, ip, id, sid, bayt, süre, kod (`session.go`, `server.go`); içerik yok | Orta (log saklama/bütünlük süreci Faz 9–10) |
| I | Ekran/tuş/pano içeriğini okumak (A2) | İç TLS; relay içeriği loglamaz (`TestPairAndRelay1MiB` işaretçi logda yok) | Düşük (ama bkz. **B-1**) |
| I | Log enjeksiyonu / istemci verisinin loga sızması | Yalnızca doğrulanmış ID/sid ve sabit kodlar loglanır; ayrıştırma hataları girdiyi yansıtmaz (`proto.go`); test `TestUntrustedStringsAreNeverLogged` (S1-4) | Düşük |
| I | Çevrimiçi ID'leri numaralandırmak (A4/A7) | 9e8 ID uzayı; IP başına dakikada 10 `connect` (`session.go:36`) | Orta (botnet ile yavaş tarama mümkün; Faz 6'da teknisyen jetonu) |
| D | Bağlantı seli (A7) | TLS'ten önce IP/(IPv6 /64) başına hız ve eşzamanlılık sınırı (`server.go:185`, `ratelimit.go:148`); **toplam bağlantı tavanı 20 000** (S1-4, `server.go:223`, `TestGlobalConnectionCap`); 10 sn el sıkışma süresi; 4 KB satır sınırı (`proto.go:78`) | Orta (dağıtık DDoS ağ katmanında çözülmeli) |
| D | `ids.json` şişirme / sürekli yeniden yazdırma (A7) | **S1-4:** yeni ID oluşturma IP başına saatte 100, toplam saatte 3 000 (`host.go:76`, `TestNewIDRateLimitPerIP`, `TestNewIDRateLimitGlobal`); üst sınır 5 M kayıt (`main.go:26`) | Düşük–Orta (her yeni ID tüm dosyayı yeniden yazar; ölçek büyüyünce veritabanı) |
| D | Belirli bir host'u hedef alma (A1/A7) | Hedef ID başına dakikada 5 `connect`, host başına 8 bekleyen viewer | **Orta — tasarım gereği:** aynı sınırlar saldırganın meşru teknisyeni dışarıda bırakmasına da izin verir; host tarafında 3 ret → 10 dk sessiz mod da aynı etkiyi yapar |
| D | Yavaş istemci goroutine'leri bağlar | Yazma zaman aşımı, kontrol bağlantısında 90 sn boşta kalma, oturumda 30 dk boşta kalma, sabit 32 KiB kopya tamponu (`pipe.go:11`) | Düşük |
| E | Relay sunucusunun ele geçirilmesi | Yalnızca standart kütüphane; systemd sertleştirmesi (`DynamicUser`, `ProtectSystem=strict`, `NoNewPrivileges`, seccomp) (`deploy/foxidesk-relay.service`); anahtar dosyası izin denetimi (`certs.go:114`, `TestRejectsLooseKeyPermissions`) | Düşük–Orta (işletim/yama süreci) |
| — | TLS yapılandırması | En az TLS 1.2 (`server.go:59`), Go varsayılan şifre takımları (yalnızca AEAD + ECDHE ileri gizlilik), ECDSA P-256 sertifika | Düşük |

### 4.2 Core — dış TLS (relay istemcisi)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| S | Sahte relay (A3) | SPKI pini, sabit zamanlı karşılaştırma (`RelayConnection.cs:72`); test `Wrong_relay_pin_is_rejected` | Düşük (pin ilk kurulumda doğru girilmeli; QuickSupport'ta gömülü olacak) |
| I | **Sertifika zinciri kurulurken ağ isteği** (A3): saldırganın sertifikasındaki AIA adresi indirilir → IP sızıntısı | **S1-4 düzeltildi:** zincir politikası çevrimdışı, sistem deposu yok, iptal denetimi yok (`TlsPolicy.cs`, `RelayConnection.cs:80`); test `Relay_certificate_aia_url_is_never_fetched` | Düşük |

### 4.3 Core — iç TLS, kimlik, TOFU, güvenlik kodu

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| S | Relay/MITM viewer'a sahte host sunar (A2) | TOFU: kayıtlı SPKI ile sabit zamanlı karşılaştırma (`FileKnownHosts.cs:40`), uyuşmazlıkta `HostKeyChangedException` ve büyük uyarı (`KeyChangedForm`); test `Tofu_trusts_first_use_and_detects_changed_host_key` | Düşük (bilinen cihazlar için) |
| S | **İlk bağlantıda MITM + güvenlik kodu öğütme (B-1)** (A2) | 6 haneli kod iki ekranda karşılaştırılır | **YÜKSEK — açık bulgu B-1** (§5) |
| S | Sahte viewer (A1/A4) | Host istemci sertifikasını zorunlu tutar (`SecureChannel.cs:106`, test `Host_requires_a_client_certificate`); parmak izi + güvenlik kodu onay penceresinde | Orta: v0.1'de viewer kimliği yalnızca kendinden imzalı + kendi yazdığı ad → kimlik doğrulama **insana** kalır (Faz 6 doğrulanmış firma) |
| S/T | Geri çağırmada görülen sertifika ≠ kullanılan sertifika | **S1-4:** el sıkışmasından sonra `RemoteCertificate` ile yeniden karşılaştırma (`SecureChannel.cs:84,130,143`); TLS yeniden anlaşma ve oturum devamı kapalı (`TlsPolicy.cs`, test `Inner_and_outer_tls_options_are_hardened`) | Düşük |
| S | P-256 olmayan anahtar (brainpool, secp256k1 — aynı 256 bit) | **S1-4:** eğri OID'si ve nokta biçimi tam olarak denetlenir (`Spki.cs:54`); test `Spki_check_accepts_only_exact_p256`, `Host_rejects_non_p256_client_even_if_tls_would_negotiate` | Düşük |
| T | TOFU kaydının el sıkışması başarısız olsa da yazılması | Kayıt yalnızca başarılı el sıkışması + sertifika yeniden doğrulamasından sonra (`SecureChannel.cs:91`) | Düşük |
| I | **AIA ile host'a onaysız ağ isteği yaptırmak** (A4): ID'yi bilen herkes, onay penceresi açılmadan host'un gerçek IP'sini öğrenebilir / iç ağa GET attırabilir; aynısı viewer için (A2/A5) | **S1-4 düzeltildi:** çevrimdışı zincir politikası iki tarafta (`TlsPolicy.cs`, `SecureChannel.cs:66,115`); testler `Peer_certificate_aia_url_is_never_fetched_by_host/_by_viewer` | Düşük |
| I | Onaydan önce host adının öğrenilmesi (A4) | — (HELLO onaydan önce gider, `HostSession.cs:87`; varsayılan ad Windows kullanıcı adı, `AppSettings.cs:30`) | Orta (bulgu W-6) |
| R | Viewer "ben bağlanmadım" der | Denetim logunda viewer SPKI parmak izi + zaman + izinler | Orta (log yerel ve korumasız, bkz. 4.6) |

### 4.4 Core — oturum ve ayrıştırma (host tarafı, A4'e karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| E | Onaydan önce INPUT/CLIPBOARD/SELECT_MONITOR | `_perms` onay gönderilene kadar `null`; her mesajda izin denetimi (`HostSession.cs:128,281-320`); test `Input_clipboard_and_monitor_selection_before_consent_are_ignored` (S1-4) | Düşük |
| E | İzin dışı girdi (view-only iken klavye vb.) | Host yok sayar; test `Input_is_applied_only_with_control_permission`, `Clipboard_flows_both_ways_only_with_permission` | Düşük |
| E | Geçersiz monitör indeksi | Negatif indeks reddedilir; yalnızca listedeki indeks seçilir (`HostSession.cs:365`) | Düşük |
| T/D | Bozuk/çok büyük çerçeve | Çerçeve ≤ 8 MiB (`FrameStream.cs:35`), JSON ≤ 64 KiB, INPUT_TEXT ≤ 4 KiB, pano ≤ 1 MiB, katı UTF-8, her ayrıştırma hatası bağlantıyı kapatır; testler `ProtocolTests` | Düşük–Orta (onaydan önce 8 MiB'lık çerçeveler bellek çalkantısı yaratabilir; C# ayrıştırıcıları için fuzz testi yok) |
| D | 30 sn sessizlik, yazma zaman aşımı, tek oturum + tek "meşgul" yanıtı | `PeerConnection`, `HostAgent.cs:171` | Düşük |
| S | Onay penceresinde ad sahteciliği (A1): RTL geçersiz kılma, sıfır genişlikli karakterler, görünmez dolgu, aksan yığma, boşlukla uyarıyı itme | `TextSanitizer.DisplayName` — S1-4 ile görünmez dolgu harfleri, aksan sınırı (2), boşluk daraltma eklendi; testler `Display_name_strips_spoofing_characters`, `Display_name_limits_stacked_marks_and_length` | Orta: benzer harfler (Kiril "а") ve "Microsoft Destek" gibi adlar engellenemez → kimlik insana kalır (Faz 6) |

### 4.5 Core + App — viewer tarafı (A5'e karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| D | **JPEG "bombası"**: 64×64 karoda 60000×60000 bildiren başlık → GDI+ gigabaytlarca bellek | **S1-4:** viewer, karoyu kod çözücüye vermeden önce SOF boyutunun karo boyutuna eşit olduğunu ve türün SOF0/1/2 olduğunu denetler (`JpegHeader.cs`, `ViewerSession.cs:148`); testler `Tiles_with_jpeg_size_different_from_rect_are_a_protocol_violation`, `Jpeg_header_*`; App ayrıca ekran ≤ 16384 (`RemoteView.cs:21`) | Düşük–Orta (GDI+ JPEG kod çözücüsü yine de saldırı yüzeyi; Windows güncel tutulmalı) |
| T/I | **Viewer panosu otomatik paylaşılır** (A5): host "pano" iznini kendisi verdiği için teknisyenin kopyaladığı her şey (parolalar dahil) host'a gider ve host teknisyenin panosuna yazabilir | — | **Orta — bulgu W-1** (App) |
| T | Onaydan önce ekran/pano verisi | `RequireAccepted()` (`ViewerSession.cs:141-158`), ikinci CONSENT reddedilir | Düşük |

### 4.6 Windows / App (host yerel makine, A1 ve A6'ya karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| S | Dolandırıcı onayı aceleye getirir (A1) | Varsayılan düğme ve Enter/Esc = **Reddet** (`ConsentForm.cs:156`), Kabul 1,5 sn sonra etkin (`:161`), 30 sn'de otomatik ret, kapatma = ret, sabit uyarı metni (`:12`), "Doğrulanmamış kişi" etiketi, güvenlik kodu | Orta (sosyal mühendislik teknik olarak tamamen engellenemez) |
| E | Gizli oturum (Kural 1) | Her zaman üstte, kapatılamaz bant (`SessionBanner.cs`), saniyede bir yeniden gösterilir; bildirim alanı balonu | Orta: bant yalnızca **birincil** monitörde (bulgu W-4); kontrol izni olan viewer başka bir "en üstte" pencereyle üstünü örtebilir |
| E | Kontrol izni varsayılan açık (Kural 11) | — | Düşük–Orta (bulgu W-3) |
| S | Cihaz anahtarının çalınması (A6) | CNG, dışa aktarılamaz (`CngDeviceIdentity.cs:65`), kullanıcı kapsamı (DPAPI) | Orta: aynı kullanıcıyla çalışan zararlı anahtarı **kullanabilir** (çalamaz) |
| T | `known_hosts.json` / `settings.json` (pin) değiştirme (A6) | `%AppData%` kullanıcı ACL'si | Orta (yerel yönetici/aynı kullanıcı zararlısı her şeyi değiştirebilir — kapsam dışı) |
| R | Denetim logunun silinmesi/değiştirilmesi (A6, ayrıca kontrol izni olan viewer) | JSON Lines, ekleme modu | **Orta:** `%ProgramData%` dosyası ilk açan kullanıcıya ait; başka yerel kullanıcı önceden oluşturup sahiplenebilir; kontrol izni olan uzak kişi silebilir (Faz 8 kurulum ACL'leri, merkezi log Faz 6) |
| I | Log dosyalarında içerik | `CoreLog` yalnızca istisna türü; `AppLog` olay + istisna mesajı; denetim logu yalnızca meta veri | Düşük |

## 5. Açık bulgular (S1-4)

| ID | Önem | Bulgu | Durum |
|---|---|---|---|
| **B-1** | **Yüksek (tasarım)** | **Güvenlik kodu, ilk bağlantıda kötü niyetli relay'e karşı yeterli değil.** Kod 6 hane (~20 bit) ve taahhütsüz (commitment yok). Relay (A2), viewer'a kendi anahtarı K1 ile host gibi görünür (viewer bu host'u ilk kez görüyorsa TOFU kabul eder), viewer'ın kodunu `kod(V,K1)` öğrenir; sonra host'a viewer gibi bağlanırken host sertifikasını gördükten **sonra** istemci sertifikasını seçer: önceden üretilmiş ~1 milyon P-256 anahtarlık bir havuzdan `kod(K2,H) = kod(V,K1)` olan K2'yi bulur (yalnızca ~1 M SHA-256, saniyenin altında). Havuz bir kez üretilir (~1 dk) ve her kurbanda tekrar kullanılır. İki ekrandaki kodlar aynı görünür. Bilinen cihazlarda TOFU korur; risk **ilk bağlantıdadır** — QuickSupport senaryosunda ise neredeyse her bağlantı ilk bağlantıdır. | Açık — protokol kararı gerekli (Kural 3 gereği kendi taahhüt protokolümüzü yazmıyoruz). Öneriler: (1) Faz 6'da kontrol düzlemi imzalı teknisyen sertifikası (asıl çözüm); (2) o zamana kadar kodu uzatmak (≥ 12 hane ≈ 40 bit, havuz maliyeti ~10¹² anahtar) veya tam parmak izi karşılaştırması seçeneği; (3) host tarafında da bilinen teknisyen TOFU'su. Kanal bağlama (tls-exporter) tek başına yetmez: MITM sunucu rolündeyken kendi rastgele değerlerini öğütebilir. |
| W-1 | Orta | Viewer panosu, host izin verdiği anda otomatik ve sürekli paylaşılıyor (`ViewerForm.cs:261,295-314`): kötü niyetli host teknisyenin panosunu (parolalar) okur ve ona metin itebilir. | Windows geliştiricisine (öneri: viewer tarafında ayrı, varsayılan kapalı "Panoyu paylaş" anahtarı veya yalnızca açık eylemle gönderim) |
| W-2 | Düşük | `RemoteView` GDI+ ile saldırgan verisini çözüyor (`RemoteView.cs:150`). Core artık boyutu doğruluyor; kod çözücü yüzeyi kalıyor. | Bilgi; Windows güncel tutulmalı |
| W-3 | Düşük–Orta | Onay penceresinde "Kontrol edebilir" varsayılan işaretli (`ConsentForm.cs:111`) — Kural 11 (en az yetki). | Windows geliştiricisine (öneri: varsayılan kapalı veya ayrı onay) |
| W-4 | Düşük–Orta | Oturum bandı yalnızca birincil monitörde (`SessionBanner.cs:114`); viewer ikinci monitörü izlerken o ekrandaki kullanıcı bandı görmeyebilir (Kural 1). | Windows geliştiricisine (öneri: her monitörde veya yakalanan monitörde bant) |
| W-5 | Düşük | Karşı tarafın adını gösteren `Label`'larda `UseMnemonic` açık (`ConsentForm.cs:55-62`, `SessionBanner.cs:46`): adda `&` karakterleri gizlenir/kısayol olur. | Windows geliştiricisine (`UseMnemonic = false`) |
| W-6 | Düşük–Orta | Host, onaydan **önce** HELLO ile adını gönderiyor (`HostSession.cs:87`); varsayılan ad Windows kullanıcı adı (`AppSettings.cs:30`). ID'yi bilen herkes kullanıcı adını öğrenir (KVKK). | PM kararı (öneri: varsayılan ad bilgisayar adı yerine nötr metin veya adı CONSENT sonrasına taşımak — protokol değişikliği) |
| W-7 | Düşük | Denetim logu `%ProgramData%`'da ilk oluşturan kullanıcıya ait (`AppPaths.cs:31`); başka yerel kullanıcı dosyayı önceden oluşturup sahiplenebilir. | Bilinen (NEXT.md); Faz 8 kurulum ACL'leri |
| W-8 | Bilgi | CI eylemleri SHA ile değil etiketle sabitlenmiş (`.github/workflows/ci.yml`). | DevOps'a (tedarik zinciri sertleştirmesi) |

S1-4'te **düzeltilenler**: AIA ile ağ isteği (iç TLS iki yön + dış TLS), P-256 eğri denetimi, el sıkışması sonrası sertifika yeniden doğrulaması, renegotiation/resumption kapatma, JPEG bombası, ad temizleme sertleştirmesi, relay yeni-ID hız sınırları, relay toplam bağlantı tavanı. Ayrıntı ve testler: `CHANGELOG.md`, `security-checklist.md`.

## 6. v0.1 kapsamı dışında (bilinçli olarak)

| Konu | Neden kapsam dışı | Ne zaman / ön koşul |
|---|---|---|
| **Servis modu** (SYSTEM servisi, oturum açma ekranı, UAC güvenli masaüstü) | Yetki yükseltme yüzeyi çok büyür (SYSTEM süreci ağdan girdi alır) | Faz 5: servis ↔ ajan IPC'si için ayrı tehdit modeli, adlandırılmış kanal ACL'leri |
| **Katılımsız erişim** | Kural 2: varsayılan her bağlantıda onay | Faz 5: yönetici onayı, PBKDF2 ≥ 600 000, izin listesi + parola, kilitleme, denetim |
| **Dosya transferi** | Dizin dışına çıkma, büyük dosya DoS | Faz 5 |
| **Otomatik güncelleme / kod imzalama** | En değerli varlık (Kural 8); henüz anahtar yok | Faz 8: imzalı manifest (ECDSA P-256), Authenticode yayıncı denetimi, geri düşme koruması, HSM'de anahtar |
| **Kontrol düzlemi** (hesaplar, 2FA, doğrulanmış firma) | Henüz yok; v0.1'de viewer kimliği kendinden imzalıdır | Faz 6 (B-1'in asıl çözümü) |
| **Doğrudan bağlantı / NAT delme** | Yeni ağ yüzeyi | Faz 7 (iç TLS aynı kalır) |
| Yerel yönetici veya SYSTEM yetkili zararlı | Makineyi zaten ele geçirmiştir | — |
| Fiziksel erişim, yan kanal (zamanlama/güç) saldırıları istemci tarafında | Ürün tehdit modeli dışında | — |

## 7. Bakım
- Her faz sonunda bu dosya güncellenir (Kural 7). Yeni mesaj türü, yeni dosya, yeni ağ ucu = yeni satır.
- Açık bulgular kapatılınca §5'te "Durum" sütunu güncellenir, test adı yazılır.
