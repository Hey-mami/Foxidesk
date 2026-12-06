# Tehdit modeli (v0.1)

> Kapsam: `faz/2-uygulama` dalındaki Go relay, `FoxiDesk.Core`, `FoxiDesk.Windows` ve arayüz (ilk sürümde WinForms `FoxiDesk.App`; artık `FoxiDesk.Desktop`).
> Yöntem: veri akışı + güven sınırları → varlıklar → saldırgan türleri → bileşen başına STRIDE.
> Son inceleme: S1-4 (güvenlik mühendisi). Kontrol listesi: [`security-checklist.md`](security-checklist.md).
> Kod referansları `dosya:satır` biçimindedir ve bu incelemenin yapıldığı sürüme göredir.

## 1. Sistem ve veri akışı

```
 ┌───────────── Teknisyen PC'si ─────────────┐                         ┌────────────── Müşteri PC'si ──────────────┐
 │ FoxiDesk.Desktop (viewer)                  │                         │ FoxiDesk.Desktop (host)                     │
 │  ViewerWindow ── ViewerSession             │                         │ HostAgent ── HostSession ── IHostPlatform   │
 │  known_hosts.json  settings.json  app.log  │                         │ ConsentWindow SessionBanner audit.log       │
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
| Gelen dosyalar (FILE_*, S3-2) | Viewer → host, `İndirilenler\<Ürün>\` | Zararlı yazılım taşıyıcısı; host diskini doldurma; yol aşımıyla sistem dosyası yazma |
| Cihaz özel anahtarları | Windows: CNG kullanıcı deposu (dışa aktarılamaz); test/Linux: PKCS#12 (0600) | Kimlik taklidi, TOFU'nun ve ID sahipliğinin temeli |
| Relay TLS anahtarı (`relay-key.pem`) | Relay `state/` (0600, dizin 0700) | Çalınırsa ağdaki saldırgan relay'i taklit eder (iç TLS yine korur, ama bkz. B-1) |
| `ids.json` | Relay `state/` | ID ↔ anahtar bağı; bozulursa ID'ler başka anahtarlara verilebilir |
| `known_hosts.json` | Viewer `%AppData%` | TOFU kaydı; değiştirilirse MITM fark edilmez |
| `settings.json` (relay pini, engellenen cihazlar) | `%AppData%` | Pin değiştirilirse sahte relay kabul edilir |
| Denetim logu (`audit.log`) | `%LocalAppData%\<Ürün>\` (W-7) | İnkâr edilemezlik (kim, ne zaman, hangi izinler) |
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
| I | **Sertifika zinciri kurulurken ağ isteği** (A3): saldırganın sertifikasındaki AIA adresi indirilir → IP sızıntısı | **S1-4 düzeltildi:** zincir politikası çevrimdışı, sistem deposu yok, iptal denetimi yok (`TlsPolicy.cs`, `RelayConnection.cs:80`); test `Relay_certificate_aia_url_is_never_fetched` (Linux + Windows CI, saldırgan relay Go süreci; bkz. §4.3 Windows notları) | Düşük |

### 4.3 Core — iç TLS, kimlik, TOFU, güvenlik kodu

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| S | Relay/MITM viewer'a sahte host sunar (A2) | TOFU: kayıtlı SPKI ile sabit zamanlı karşılaştırma (`FileKnownHosts.cs:40`), uyuşmazlıkta `HostKeyChangedException` ve büyük uyarı (`KeyChangedForm`); test `Tofu_trusts_first_use_and_detects_changed_host_key` | Düşük (bilinen cihazlar için) |
| S | **İlk bağlantıda MITM + güvenlik kodu öğütme (B-1)** (A2) | 6 haneli kod iki ekranda karşılaştırılır | **YÜKSEK — açık bulgu B-1** (§5) |
| S | Sahte viewer (A1/A4) | Host istemci sertifikasını zorunlu tutar (`SecureChannel.cs:106`; testler `Host_requires_a_client_certificate`, `Viewer_without_certificate_never_reaches_consent`, Linux + Windows CI); parmak izi + güvenlik kodu onay penceresinde | Orta: v0.1'de viewer kimliği yalnızca kendinden imzalı + kendi yazdığı ad → kimlik doğrulama **insana** kalır (Faz 6 doğrulanmış firma) |
| S/T | Geri çağırmada görülen sertifika ≠ kullanılan sertifika | **S1-4:** el sıkışmasından sonra `RemoteCertificate` ile yeniden karşılaştırma (`SecureChannel.cs:84,130,143`); TLS yeniden anlaşma ve oturum devamı kapalı (`TlsPolicy.cs`, test `Inner_and_outer_tls_options_are_hardened`) | Düşük |
| S | P-256 olmayan anahtar (brainpool, secp256k1 — aynı 256 bit) | **S1-4:** eğri OID'si ve nokta biçimi tam olarak denetlenir (`Spki.cs:54`); test `Spki_check_accepts_only_exact_p256`, `Host_rejects_non_p256_client_even_if_tls_would_negotiate` | Düşük |
| T | TOFU kaydının el sıkışması başarısız olsa da yazılması | Kayıt yalnızca başarılı el sıkışması + sertifika yeniden doğrulamasından sonra (`SecureChannel.cs:91`) | Düşük |
| I | **AIA ile host'a onaysız ağ isteği yaptırmak** (A4): ID'yi bilen herkes, onay penceresi açılmadan host'un gerçek IP'sini öğrenebilir / iç ağa GET attırabilir; aynısı viewer için (A2/A5) | **S1-4 düzeltildi:** çevrimdışı zincir politikası iki tarafta (`TlsPolicy.cs`, `SecureChannel.cs:66,115`); testler `Peer_certificate_aia_url_is_never_fetched_by_host/_by_viewer` (Linux + Windows CI, saldırgan ucu Go süreci) | Düşük |
| I | Onaydan önce host adının öğrenilmesi (A4) | HELLO onaydan önce gider (`HostSession.cs:87`), ama varsayılan görünen ad artık boş (W-6 kapatıldı, 242cc8c) | Düşük (kullanıcı kendisi ad girerse onaydan önce görünür; ayar etiketi bunu söyler) |
| R | Viewer "ben bağlanmadım" der | Denetim logunda viewer SPKI parmak izi + zaman + izinler | Orta (log yerel ve korumasız, bkz. 4.6) |

**Windows/SChannel notları (CI teşhisi 2026-12-01, `windows-latest`, .NET 10).** Teşhis testi (geçici, kaldırıldı)
her AIA isteğinin kaynak sürecini (`netstat -ano`), isteği 1,5 sn bekleterek hangi tarafın geciktiğini ve iki uç
arasına konan bir vekil ile TLS uçuşlarının bayt sayılarını ölçtü:

- **.NET'in uzak sertifika doğrulaması ağa çıkmaz.** `TlsPolicy.OfflineChainPolicy()` ile `X509Chain.Build` ve
  `SslStreamCertificateContext.Create(..., offline: true)` → 0 istek; kontrol olarak varsayılan politika ve
  `offline: false` → test sürecinden 1 istek (`User-Agent: Microsoft-CryptoAPI/10.0`). Yani
  `CertificateChainPolicy.DisableCertificateDownloads` Windows'ta uygulanıyor.
- **İlk CI hatalarındaki tek istek saldırganın kendi tarafındandı.** İstek `lsass` sürecinden geliyor; SChannel,
  bir ucun KENDİ sertifika zincirini göndermek için kuruyor. Kanıt: sunucu sertifikasında AIA varken ClientHello
  hemen gidiyor ama sunucunun ilk uçuşu ancak AIA isteği kapanınca çıkıyor (sunucu bekliyor); istemci
  sertifikasında AIA varken istemci ClientHello'yu bile AIA isteği bitene kadar göndermiyor. Kurban rolündeki
  sunucu, `CertificateChainPolicy` verilmediğinde bile karşı tarafın AIA'sını lsass'ta indirmedi (indirme yalnızca
  .NET'in varsayılan zincir politikasından, test sürecinden geldi). FoxiDesk sertifikaları kendinden imzalı ve
  AIA'sız olduğu için kendi zincirimizi kurmak ağa çıkmaz.
- **Test düzeltmesi:** saldırgan ucu artık Go (`crypto/tls`, hiçbir zaman AIA indirmez) süreci
  (`app/FoxiDesk.Tests/TestSupport/evilpeer`); üç AIA testi her iki platformda da **0 istek** bekler ve Windows'ta
  geçer. Go yoksa Linux'ta .NET saldırgana düşülür; Windows'ta test açık hata verir.
- **Sertifikasız viewer:** TLS 1.3'te istemci el sıkışmasını sunucu istemci sertifikasını denetlemeden bitirir;
  ret host'ta olur (`RelayException("tls")`, HELLO/onay/oturum yok, istemcinin ilk okuması düşer).
  İlk CI hatasının (`Host_requires_a_client_certificate`, host başarılı döndü) kök nedeni: test sürecindeki
  "anonim" SslStream varsayılan `AllowTlsResume=true` ile, aynı TargetHost (`foxidesk-peer`) için önceki bir
  testin saldırgan istemcisinin sertifikasını SChannel önbelleğinden **kendiliğinden yeniden gönderdi**. Vekil
  ölçümü bunun oturum devamı OLMADIĞINI gösterir: ClientHello 378 B (PSK yok), sunucu tam sertifika uçuşu
  (≈741 B), istemcinin ikinci uçuşu Certificate+CertificateVerify+Finished 505 B; `AllowTlsResume=false` iken
  88 B (boş Certificate) ve host reddeder. Host'un gördüğü kimlik o bağlantıda özel anahtarla kanıtlanmıştır;
  host tarafında zafiyet yok. FoxiDesk viewer'ı `AllowTlsResume=false` ve açık sertifika kullanır. Test
  `Host_sees_only_identities_proven_in_the_handshake` bu davranışı belgeler (Windows: ya ret ya da yalnızca
  kanıtlanmış kimlik; Linux: kesin ret).
- Kalan risk: yok (bu konularda). İzlenecek: Windows/.NET güncellemelerinde `DisableCertificateDownloads`
  eşlemesinin değişmesi — AIA testleri Windows CI'da her push'ta çalışır.

### 4.3b Yerel ağ modu (sunucusuz, docs/protocol.md §5)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| S | Ağdaki saldırgan başka cihazın ID'siyle duyuru yapar (A2) | ID host anahtarından türetilir; viewer TLS sonrası türetilen ID ≠ aranan ID ise keser (`ViewerConnector.ConnectLanAsync`, test `Lan_id_mismatch_aborts_before_hello_and_does_not_trust`) | Orta: ID ~30 bit, ~1e9 anahtar üretimiyle öğütülebilir → güvenlik kodu + TOFU (`lan:<id>`) korur. Prototip için kabul |
| S | IP ile bağlanırken (ID bilinmiyor) MITM | Türetilen ID viewer'a gösterilir; güvenlik kodu iki ekranda karşılaştırılır; TOFU | Orta (ilk bağlantıda insana kalır, B-1 ile aynı sınıf) |
| D | TCP 45000'e taşkın / yarım el sıkışması | IP başına dakikada 10 bağlantı, en fazla 4 eşzamanlı el sıkışması, 15 sn zaman aşımı, tek oturum (`HostAgent.Lan.cs`; testler `Lan_per_ip_rate_limit_closes_before_tls`, `Lan_pending_handshake_limit_and_timeout_free_slots`) | Düşük |
| D/T | Sahte/bozuk UDP paketleri, liste doldurma | 512 B sınırı, katı JSON ayrıştırma, port 1024–65535, en fazla 64 kayıt, 8 sn ömür, saniyede 20 sorgu yanıtı (`LanPacket.cs`, `LanDiscovery.cs`) | Düşük (liste sahte girdilerle kirletilebilir; bağlanınca ID kontrolü düşer) |
| I | Duyurudan bilgi sızması | Duyuruda yalnızca ID + port; kullanıcı adı yok (W-6). S6-4: bilgisayar adı yalnızca Grup İlkesi `AllowLanNameBroadcast=1` ise | Düşük (ağdakiler FoxiDesk çalıştığını görür; ilke açıksa bilgisayar adını da) |
| S | **Ad taklidi (S6-4):** ağdaki saldırgan başka bilgisayarın adını duyurur | Ad doğrulanmaz ve her zaman doğrulanan ID'nin yanında gösterilir; aynı ad birden fazla cihazdaysa listede uyarı, yazılan ad belirsizse bağlanmaz ("ID ile seçin"); listeden bağlanırken duyurulan ID TLS'te doğrulanır. Ad katı doğrulanır (tek etiket, harf/rakam/tire), geçersizse tüm paket atılır (`LanNameTests`) | Orta: gerçek cihaz kapalıyken saldırgan adı tek başına duyurursa kullanıcı ona bağlanabilir — ID farklıdır; güvenlik kodu + TOFU (daha önce bağlanılan cihazda anahtar değişti uyarısı) korur |
| S | **DNS adıyla bağlanmada DNS sahteciliği (S6-4)** | Ad çözüldükten sonra kimlik iç TLS'te doğrulanır: ID biliniyorsa (kayıtlı cihaz) uyuşmazlıkta kesilir, bilinmiyorsa türetilen ID gösterilir + TOFU + güvenlik kodu. En fazla 4 adres × 10 port, deneme başına ~1,5 sn | Orta (ilk bağlantıda IP ile bağlanmayla aynı sınıf) |

### 4.4 Core — oturum ve ayrıştırma (host tarafı, A4'e karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| E | Onaydan önce INPUT/CLIPBOARD/SELECT_MONITOR | `_perms` onay gönderilene kadar `null`; her mesajda izin denetimi (`HostSession.cs:128,281-320`); test `Input_clipboard_and_monitor_selection_before_consent_are_ignored` (S1-4) | Düşük |
| E | İzin dışı girdi (view-only iken klavye vb.) | Host yok sayar; test `Input_is_applied_only_with_control_permission`, `Clipboard_flows_both_ways_only_with_permission` | Düşük |
| E | Geçersiz monitör indeksi | Negatif indeks reddedilir; yalnızca listedeki indeks seçilir (`HostSession.cs:365`) | Düşük |
| T/D | Bozuk/çok büyük çerçeve | Çerçeve ≤ 8 MiB (`FrameStream.cs:35`), JSON ≤ 64 KiB, INPUT_TEXT ≤ 4 KiB, pano ≤ 1 MiB, katı UTF-8, her ayrıştırma hatası bağlantıyı kapatır; testler `ProtocolTests` | Düşük–Orta (onaydan önce 8 MiB'lık çerçeveler bellek çalkantısı yaratabilir; C# ayrıştırıcıları için fuzz testi yok) |
| D | 30 sn sessizlik, yazma zaman aşımı, oturum sınırı (`MaxSessions`, onay bekleyenler dahil) + tek "meşgul" yanıtı | `PeerConnection`, `HostAgent.cs` | Düşük |
| S | Onay penceresinde ad sahteciliği (A1): RTL geçersiz kılma, sıfır genişlikli karakterler, görünmez dolgu, aksan yığma, boşlukla uyarıyı itme | `TextSanitizer.DisplayName` — S1-4 ile görünmez dolgu harfleri, aksan sınırı (2), boşluk daraltma eklendi; testler `Display_name_strips_spoofing_characters`, `Display_name_limits_stacked_marks_and_length` | Orta: benzer harfler (Kiril "а") ve "Microsoft Destek" gibi adlar engellenemez → kimlik insana kalır (Faz 6) |

### 4.4a Çoklu bağlantı (S5-4, A1/A4'e karşı)

Host aynı anda en fazla `MaxSessions` viewer kabul eder (varsayılan 2, en çok 4; servis modu 1).

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| E | Onay sırtına binme: ikinci kişi ilk kişinin onayı/izinleriyle girer | Her bağlantı kendi `HostSession`'ı, kendi onay penceresi ve kendi izinleri; katılımsızda her viewer ayrı kimlik doğrular. Onay pencereleri sıraya girer (aynı anda tek pencere), her pencerede Kabul 1,5 sn pasif, izinler kapalı başlar. Biri bağlıyken gelen istekte uyarı: "Bu ek bir bağlantı isteği…". Testler `Two_viewers_each_get_own_consent_rejected_one_does_not_piggyback`, `Input_follows_each_viewers_own_permissions`, `Consent_panel_says_when_someone_is_already_connected` | Orta: kullanıcı ikinci isteği ilkinin devamı sanıp kabul edebilir (sosyal mühendislik) |
| E | Gizli ikinci izleyici (Kural 1) | Bant **tüm** izleyicileri listeler: ad + doğrulanmış anahtardan türetilen ID (`SessionInfo.PeerId`, ad gibi taklit edilemez) + izin simgeleri + satır başına "Bağlantıyı kes", ayrıca "Hepsini kes". Bildirim alanı ve ana pencere sayıyı gösterir | Düşük |
| D | Onay penceresi seli | Onay bekleyen bağlantılar sınıra sayılır; sınır doluyken onay penceresi açılmadan `busy`; 3 ret → 10 dk soğuma tüm istekler için geçerli | Düşük |
| D | Yavaş viewer diğerlerini yavaşlatır | Yakalama monitör başına tek iş parçacığı (`ScreenFeed`); değişen karolar her oturumun kendi kirli haritasına yazılır; kodlama okuma kilidinde, gönderme kilit dışında; kodlayıcı, kalite, geri basınç oturum başına | Düşük |
| T | Kontrol izni olan iki viewer aynı anda girdi gönderir | Her biri kendi izniyle; girdiler karışabilir (tasarım gereği, AnyDesk ile aynı). S6-0: her oturum kendi basılı tuş/fare düğmelerini izler; bir kontrol oturumu bitince yalnızca **kendi** basılı tuttuklarını bırakır, genel "tüm tuşları bırak" yalnızca son kontrol oturumu bitince yapılır. Test `One_viewer_leaving_does_not_release_keys_held_by_other_viewer` | Düşük |
| T | İkinci izleyici ilkinin seçtiği monitörde başlar (beklenmedik görüntü) | S6-0: yeni izleyici yalnızca şu an birincil monitörde olan yakalayıcıya katılır. Test `Second_viewer_starts_on_primary_monitor_not_on_first_viewers_choice` | Düşük |
| R | Hangi izleyicinin ne yaptığı | Denetim logunda her olay `session` alanı taşır; oturum başı ayrı start/end kayıtları | Düşük |
| E | Servis modunda çoklu oturum | Servis/arayüz ajanı kanalı tek oturumludur → `MaxSessions = 1` zorlanır | Düşük (sınırlama, ileride IPC çoklu oturum) |

### 4.4b Dosya aktarımı (S3-2, host tarafı, A1/A4'e karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| E | İzinsiz dosya yazma | Onayda "Dosya gönderebilir" varsayılan **kapalı** (`ConsentViewModel.cs`); izin yoksa FILE_OFFER `no_permission` (`HostFileTransfer.cs`); test `Without_permission_nothing_is_written` | Düşük |
| T/E | **Yol aşımı** (`..\..\Windows\evil.dll`, mutlak yol, `C:`, UNC) ve NTFS alternatif akış (`a:b`) | Ad değiştirilmez, reddedilir (`FileNameRules.cs`): ayırıcı, `:`, `..`, geçersiz karakter; alıcı ayrıca `Path.GetFileName(ad)==ad` denetler (`DownloadsFileReceiver.cs`); testler `Unsafe_names_are_rejected`, `Oversize_and_bad_name_offers_are_rejected_by_host`, `Path_names_are_refused_even_if_core_is_bypassed` (Windows) | Düşük |
| T | Windows ayrılmış adları (`CON.txt`, `COM1`, `COM¹`), sonda nokta/boşluk (Windows'un kırptığı adlar) | Reddedilir (`FileNameRules.cs`) | Düşük |
| S | **Uzantı sahteciliği** (`x` + U+202E + `gpj.exe` → "xexe.jpg" görünür), sıfır genişlikli karakterler | Denetim/biçim (bidi dahil) karakterli ad reddedilir; test `Unsafe_names_are_rejected` | Düşük–Orta: `fatura.pdf.exe` gibi çift uzantı engellenmez → MOTW + Windows uzantı ayarı |
| E | **Zararlı dosyanın çalıştırılması** (A1: "bu programı açın") | Mark-of-the-Web: `.part` dosyasına `Zone.Identifier` (ZoneId=3) **taşımadan önce** yazılır; yazılamazsa dosya kaydedilmez (`DownloadsFileReceiver.cs`); SmartScreen/Office korumalı görünüm; host'ta balon + denetim kaydı (`file_received`); test `Commit_writes_file_with_mark_of_the_web_and_no_leftovers` (Windows) | **Orta:** sosyal mühendislikle kullanıcı yine de açabilir; kontrol izni olan viewer MOTW uyarısını kendisi onaylayabilir |
| T | Var olan dosyanın üzerine yazma | Geçici `.part` (rastgele ad, `CreateNew`) → `File.Move(overwrite:false)`, çakışmada "ad (1).uzantı"; test `Existing_files_are_never_overwritten` (Windows) | Düşük |
| T | Bozuk/değiştirilmiş içerik | Artımlı SHA-256, FILE_DONE'da sabit zamanlı karşılaştırma; uyuşmazsa kısmi dosya silinir (`hash_mismatch`); test `Hash_mismatch_removes_partial_and_reports` | Düşük (SHA-256 bütünlük içindir; kanal zaten iç TLS) |
| D | Diski doldurma | Dosya ≤ 4 GiB, oturum başına 1 etkin aktarım (`busy`), `PreallocationSize` ile disk dolu hemen başta görülür; iptal/hata/kopmada `.part` silinir; testler `Cancel_midway_removes_partial`, `Disconnect_midway_removes_partial`, `Host_disk_error_fails_transfer_with_io` | **Orta:** aynı oturumda art arda çok dosya gönderilebilir (oturum izni; v1'de kota yok) |
| D | Bozuk parçalar / akış denetimini yok sayma | Sıra dışı ofset, taşma, bilinmeyen id, erken DONE, id tekrarı → protokol ihlali, bağlantı kapanır, kısmi dosya silinir; ACK'tan 1 MiB ileri giden veri ihlal; test `Malicious_chunks_close_session_with_protocol_error` | Düşük |
| D | Dosya aktarımı ekranı/girdiyi aç bırakır | FILE_CHUNK düşük öncelikli yazılır (`FrameStream.WriteLowPriorityAsync`), pencere 1 MiB; test `Screen_tiles_keep_flowing_during_20_MiB_transfer` | Düşük |
| I | Denetim logunda dosya adı / içerik | Yalnızca boyut + doğrulanmış ad; güvenli olmayan ad için ad özeti (`#` + 16 hex); içerik asla; viewer app.log'a yalnızca sonuç kodu + boyut | Düşük |
| E | Dosyalar SYSTEM adına yazılırsa yetki yükseltme | v1 kullanıcı oturumunda çalışır, dosyalar kullanıcı adına yazılır | Faz 5 servis modunda yeniden değerlendirilmeli (`WTSQueryUserToken` yardımcı süreç) |

### 4.4c Dosya göz atma / indirme (S5-2, host → viewer, A1/A4/A5'e karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| I/E | İzinsiz dosya okuma | Ayrı izin **"Dosya alabilir"** (`perms.fileRead`), onayda varsayılan **kapalı**; göz atma da bu izne bağlı; host oturum sırasında kapatabilir (FS_PERMS, süren indirme durur); bant/oturum kartında klasör simgesi ve "Durdur"; testler `FileBrowseTests` (no permission, toggle mid-download) | **Orta:** izin verilince kökler (Masaüstü, Belgeler, İndirilenler, sabit/çıkarılabilir sürücüler) okunabilir — kullanıcı bilinçli açmalı |
| I/T | **Yol aşımı** (`..`, mutlak yol, `C:`, UNC, ADS `a:b`, ayrılmış ad, `\`) | Uzak yol yalnızca kök kimliği + güvenli parçalar (`RemotePathRules`), host tarafında kökten çözüm + sözcüksel kapsama denetimi (`HostFileBrowser.Resolve`); viewer gerçek yolu görmez; testler `Path_attacks_are_rejected_by_host` | Düşük |
| I | Bağlantı (symlink/junction) ile kök dışına çıkma | Bağlantılar listelenir ama izlenmez/indirilmez (`link`); yol üzerindeki her parça denetlenir | Düşük (TOCTOU: denetim ile açma arasında klasörün bağlantıya çevrilmesi yerel saldırgan gerektirir) |
| I | Gizli/sistem dosyaları, uygulamanın kendi verisi (anahtar, denetim kaydı) | Gizli/sistem öğeler listelenmez ve çözülmez; AppData/LocalAppData/ProgramData ve ürün klasörleri hariç (`WindowsFileRoots.ExcludedPaths`) → `not_found` | Düşük–Orta: kullanıcı klasörlerindeki diğer hassas dosyalar (ör. tarayıcı dışı parolalar) izinle okunabilir |
| D | Host'u yorma (dev klasör, çok istek) | Listeleme ≤ 5000 öğe / 1 MiB (`more`), aynı anda 1 listeleme + 1 indirme (`busy`), dosya ≤ 4 GiB, pencere 1 MiB, FS_CHUNK düşük öncelik | Düşük |
| T/E (viewer) | Kötü host: zararlı ad, üzerine yazma, yol aşımı viewer diskinde | FS_FILE adı istenen adla aynı olmalı ve güvenli; `.part` → SHA-256 → MotW → benzersiz ad (asla üzerine yazmaz); klasör indirmesi yeni klasöre, alt klasörler `EnsureSubfolder` (bağlantı reddi); indirilen dosya **asla otomatik açılmaz** | Düşük–Orta: kullanıcı indirdiği dosyayı kendisi açabilir (MotW + SmartScreen) |
| R | Kim ne aldı? | Denetim kaydı: `file_browse` (oturumda bir kez, yol yok), `file_sent`/`file_send_failed` (ad, boyut, sebep), `permissions` (file_read=on/off); içerik ve yol asla | Düşük |
| E | Servis modunda SYSTEM olarak okuma | Servis modunda (ProxyHostPlatform) kök yok → izin hiç sunulmaz | Düşük |

### 4.5 Core + arayüz — viewer tarafı (A5'e karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| D | **JPEG "bombası"**: 64×64 karoda 60000×60000 bildiren başlık → GDI+ gigabaytlarca bellek | **S1-4:** viewer, karoyu kod çözücüye vermeden önce SOF boyutunun karo boyutuna eşit olduğunu ve türün SOF0/1/2 olduğunu denetler (`JpegHeader.cs`, `ViewerSession.cs:148`); testler `Tiles_with_jpeg_size_different_from_rect_are_a_protocol_violation`, `Jpeg_header_*`; App ayrıca ekran ≤ 16384 (`RemoteView.cs:21`) | Düşük–Orta (GDI+ JPEG kod çözücüsü yine de saldırı yüzeyi; Windows güncel tutulmalı) |
| T/I | **Viewer panosu otomatik paylaşılır** (A5): host "pano" iznini kendisi verdiği için teknisyenin kopyaladığı her şey (parolalar dahil) host'a gider ve host teknisyenin panosuna yazabilir | Viewer'da "Panoyu paylaş" anahtarı, her oturumda kapalı (W-1 kapatıldı, 242cc8c) | Düşük (teknisyen anahtarı bilerek açarsa paylaşılır) |
| T | Onaydan önce ekran/pano verisi | `RequireAccepted()` (`ViewerSession.cs:141-158`), ikinci CONSENT reddedilir | Düşük |

### 4.6 Windows / App (host yerel makine, A1 ve A6'ya karşı)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| S | Dolandırıcı onayı aceleye getirir (A1) | Varsayılan düğme ve Enter/Esc = **Reddet** (`ConsentWindow.xaml`), Kabul 1,5 sn sonra etkin (`ConsentViewModel.AcceptDelay`), 30 sn'de otomatik ret, kapatma = ret, sabit uyarı metni (`SecurityNotice`), "Doğrulanmamış kişi" etiketi, güvenlik kodu | Orta (sosyal mühendislik teknik olarak tamamen engellenemez) |
| E | Gizli oturum (Kural 1) | Her zaman üstte, kapatılamaz bant (`SessionBannerWindow.xaml.cs`), saniyede bir yeniden gösterilir; bildirim alanı balonu | Düşük–Orta: bant her monitörde (W-4 kapatıldı, 242cc8c); kontrol izni olan viewer başka bir "en üstte" pencereyle üstünü örtebilir |
| E | Kontrol izni varsayılan açık (Kural 11) | Onayda "Kontrol edebilir" varsayılan kapalı (W-3 kapatıldı, 242cc8c) | Düşük |
| S | Cihaz anahtarının çalınması (A6) | CNG, dışa aktarılamaz (`CngDeviceIdentity.cs:65`), kullanıcı kapsamı (DPAPI) | Orta: aynı kullanıcıyla çalışan zararlı anahtarı **kullanabilir** (çalamaz) |
| T | `known_hosts.json` / `settings.json` (pin) değiştirme (A6) | `%AppData%` kullanıcı ACL'si | Orta (yerel yönetici/aynı kullanıcı zararlısı her şeyi değiştirebilir — kapsam dışı) |
| R | Denetim logunun silinmesi/değiştirilmesi (A6, ayrıca kontrol izni olan viewer) | JSON Lines, ekleme modu | **Orta:** W-7 ara çözümüyle log `%LocalAppData%` altında (başka yerel kullanıcı önceden oluşturamaz, 242cc8c); kontrol izni olan uzak kişi silebilir (Faz 8 kurulum ACL'leri, merkezi log Faz 6) |
| I | Log dosyalarında içerik | `CoreLog` yalnızca istisna türü; `AppLog` olay + istisna mesajı; denetim logu yalnızca meta veri | Düşük |

### 4.7 Servis modu (S4-2: SYSTEM servisi, katılımsız erişim; S4-4: en az yetkiyle ayrılmış yardımcı süreçler)

Bileşenler (S4-4 ile ayrıldı — SYSTEM'de arayüz yok):

| Süreç | Kimlik / oturum | Ne yapar | Kanal ACL'i |
|---|---|---|---|
| `FoxiDesk.Service.exe` (servis) | LocalSystem, oturum 0 | makine CNG anahtarı, HostAgent (LAN/relay), katılımsız erişim, SendSAS, **H.264/JPEG kodlama** | — (sunucu) |
| `FoxiDesk.Service.exe --session-capture <kanal>` (yakalama ajanı) | **SYSTEM**, kullanıcının konsol oturumu | yalnızca ekran yakalama (DXGI/GDI, giriş masaüstünü izler: oturum açma ekranı, UAC) + girdi (SendInput). Konsol alt sistemi, `CREATE_NO_WINDOW`, **pencere/mesaj döngüsü yok, WPF/WinForms arayüzü yok** | yalnızca SYSTEM |
| `FoxiDesk.exe --session-ui <kanal>` (arayüz ajanı) | **oturum açmış kullanıcı** (`WTSQueryUserToken` → UAC'li yöneticide süzülmüş, orta bütünlüklü belirteç; kullanıcının ortam bloğu) | onay paneli, her monitörde bant, bildirim alanı, pano | SYSTEM + yalnızca o kullanıcının SID'i (`ReadWrite+Synchronize`; ACL değiştirme/sahiplenme/yeni örnek yok) |

Yakalama ajanı için ayrı bir exe yerine servis exe'sinin kendisi kullanılır: WPF'e hiç başvurmayan, zaten Program Files'ta
SYSTEM olarak çalışan ve DLL arama yolu sertleştirilmiş ikili; yeni kurulum yüzeyi eklenmez
(`Capture_agent_assemblies_do_not_reference_wpf`). Oturum açma ekranında kullanıcı yoktur → arayüz ajanı da yoktur.
Ayarlar `%ProgramData%\<Ürün>\Service\service.json` (SYSTEM + Administrators), durum `...\ServiceStatus\status.json` (Users okur, sır yok).

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| E | **Standart kullanıcı, SYSTEM yakalama ajanına komut verir** (kanala bağlanır veya sahte kanal açar) | Yakalama kanalının ACL'i yalnızca SYSTEM (koruma açık, kalıtım yok); ad her başlatmada 128 bit rastgele, `FirstPipeInstance` (önceden açılmış aynı adlı kanal → oluşturma başarısız); servis bağlanan istemcinin süreç kimliğini ve oturumunu (`GetNamedPipeClientProcessId/SessionId`) başlattığı süreçle ve HELLO'daki rol/pid/oturumla karşılaştırır; ajan kanal sahibinin SYSTEM/Administrators ve sunucu sürecinin oturum 0'da olduğunu doğrular. Testler: `Agent_pipe_acl_allows_only_system` (Windows), `Agent_with_wrong_identity_is_dropped`, `Ui_agent_on_capture_pipe_is_dropped_and_vice_versa` | Düşük |
| E | **Arayüz kanalı üzerinden yükselme** (S4-4: kullanıcı süreci servise kanal açık) | Kanal yalnızca o oturumdaki kullanıcının SID'ine açılır (Everyone/Users/Administrators reddedilir); servis istemci pid + oturumunu doğrular. **Rol kuralı:** arayüz rolü servise yalnızca `ConsentAnswer`, `ClipboardChanged`, `DisconnectRequest` gönderebilir; yakalama/girdi istekleri yalnızca SYSTEM yakalama kanalına gider. Tür, yükü okunmadan denetlenir; arayüz kanalında büyük kare (8K BGRA) kabul edilmez, en fazla ~1 MiB (servise bellek ayırtamaz). Testler: `Ui_pipe_acl_grants_only_system_and_the_session_user` (Windows: izinsiz SID bağlanamaz), `Roles_have_disjoint_message_sets`, `Ui_link_rejects_frames_and_capture_link_rejects_ui_notifications`, `Ui_agent_rejects_capture_and_input_messages_from_service`, `Capture_agent_rejects_ui_messages_from_service` | Düşük |
| S/E | **Aynı kullanıcıyla çalışan zararlı, arayüz ajanının yerine geçer veya onu yönetir** (onayı otomatik kabul — "katılımsız erişim izni ver" kutusu dahil, ama katılımsız erişim yine yöneticinin açması ve şifresi olmadan çalışmaz —, bandı gizleme/sonlandırma; S4-4'ün bilinçli bedeli) | Kanal adı yalnızca arayüz sürecinin komut satırında; önce bağlanan yabancı süreç pid denetiminde reddedilir (süreç yeniden başlatılır). Bant gizlenirse/süreç öldürülürse **bant bekçisi**: kullanıcı oturum açmışken arayüz kanalı 30 sn yoksa oturum kesilir (`Session_ends_when_banner_process_is_gone_while_a_user_is_logged_on`). Önceki tasarımda (SYSTEM arayüz) UIPI orta bütünlüklü süreçlerin pencereye girdi göndermesini engelliyordu; bu koruma artık yok | **Orta (kabul):** kullanıcının oturumunu zaten ele geçirmiş zararlı ekranı ve girdiyi kendisi de kontrol eder. Pencere gizleme (ShowWindow) bekçiye yakalanmaz; bant saniyede bir yeniden gösterilir. İyileştirme seçeneği: arayüz sürecini yüksek bütünlük etiketiyle başlatmak (UIPI geri gelir; bildirim alanı mesaj süzgeci ve yükseltilmiş pencerelere girdi riski değerlendirilmeli) |
| T/E | Kanaldan bozuk/kötü niyetli mesaj (ör. servis ele geçirilmiş relay oturumundan dev kare/JSON iletir) | Her iki yönde uzunluk/biçim doğrulaması (`AgentCodec`, `FrameAssembler`: 8K sınırı, dikdörtgen sınırları, tam uzunluk); beklenmeyen tür → kanal kapanır. Testler: `Frame_assembler_rejects_hostile_input`, `Agent_codec_validates_messages`, `Agent_rejects_unexpected_service_messages` | Düşük |
| E | **SYSTEM yetkili arayüz** kullanıcının masaüstünde (shatter/UIPI, WPF/COM, erişilebilirlik yüzeyi; ör. dosya iletişim kutusundan komut istemi açma) | **S4-4 ile kapatıldı:** SYSTEM'de arayüz yok. Yakalama ajanı pencere oluşturmaz, WPF'e başvurmaz (`Capture_agent_assemblies_do_not_reference_wpf`; duman testinde çalışan yakalama sürecinin modüllerinde WPF yok); onay paneli/bant/bildirim alanı kullanıcının kendi yetkisiyle çalışır (`--session-ui` SYSTEM olarak başlatılırsa reddeder). Arayüzde ana pencere, ayarlar, dosya iletişim kutusu, URL açma yine YOK | Düşük (arayüz ele geçirilse bile kazanılan yetki kullanıcınınki) |
| E | DLL arama sırası kaçırma (SYSTEM süreci) | `SetDllDirectory("")` + `SetDefaultDllDirectories(APPLICATION_DIR \| SYSTEM32 \| USER_DIRS)`; kullanıcı dizinleri yalnızca .NET çerçeve dizinleri (Program Files, yönetici yazabilir). Kurulum yalnızca `.deps.json`'da listelenen dosyaları Program Files'a kopyalar (`Installer_copies_only_files_listed_in_deps_json`) | Düşük |
| T | Ayar/izin listesi dosyasını değiştirme | Dizin ACL'i SYSTEM + Administrators (kalıtım kapalı); dizin SYSTEM/Administrators dışında birine aitse servis başlamaz (önceden yerleştirme). Bozuk dosya → katılımsız erişim çalışmaz (kapalı başarısızlık, `Corrupt_config_fails_closed`) | Düşük (yönetici zaten sahiptir) |
| S | **Katılımsız erişimde parola tahmini** | Varsayılan kapalı; açmak yönetici ister (UAC'li yönetici penceresi); **iki koşul**: iç TLS'te kanıtlanan viewer SPKI'si izin listesinde VE parola doğru; ≥ 12 karakter; PBKDF2-SHA256 600 000 + 16 bayt salt; `FixedTimeEquals`; iki koşul her zaman hesaplanır (zamanlama izin listesini sızdırmaz); 3 yanlıştan sonra üstel bekleme, 10'da 1 saat kilit, diskte kalıcı; viewer yalnızca `unattended_denied` görür. Testler: `UnattendedTests` | Düşük |
| D | Kilitleme ile sahibin katılımsız erişimini engelleme | **S4-4 ile kapatıldı:** izin listesinde olmayan cihaz PBKDF2 çalıştırılmadan hemen `unattended_denied` alır; ortak (kalıcı) sayaca/1 saatlik kilide yalnızca **izinli cihazların yanlış şifreleri** yazar; yabancı cihaz diske de yazdırmaz. Yabancı cihazların denemeleri bellekte, cihaz SPKI'si başına sınırlı (1024, LRU) tabloda sayılır (denetim ayrıntısı `device_not_allowed;repeated`). Viewer'a giden neden kodu her durumda aynı. **Zamanlama farkı** (yabancı cihaz hızlı ret alır) bilinçli: yalnızca bağlanan cihazın KENDİ anahtarının listede olmadığını söyler; başkasının üyeliğini sınamak için o cihazın özel anahtarı gerekir (SPKI iç TLS'te kanıtlanır), üyelik cihazın kendisinden gizli de değildir (onay panelinde sahibin onayıyla eklenir). Testler: `Device_not_on_allowlist_cannot_lock_out_the_owner`, `Device_not_on_allowlist_is_rejected_without_running_pbkdf2`, `Per_device_failure_table_is_bounded_lru`, `Ten_failures_lock_for_one_hour_and_survive_restart` | Düşük (izinli bir cihazın anahtarını çalan saldırgan kilidi tetikleyebilir — o durumda kilit istenen davranış) |
| R | Katılımsız oturum iz bırakmaz | Her deneme denetim kaydında (`unattended_request/ok/fail`, ayrıntı kodu; parola asla); oturum boyunca bant + bildirim balonu ("katılımsız erişimle bağlandı") | Düşük |
| E | Onay paneli yokken (oturum açılmamış / arayüz ajanı yok) sessiz kabul | Arayüz ajanı yoksa veya konsolda oturum açmış kullanıcı yoksa onay isteği **reddedilir**; SYSTEM yakalama ajanı onay veremez (mesaj türü yok). Tek yol katılımsız erişim. Testler: `Without_agent_consent_is_rejected_and_never_silently_granted`, `Capture_agent_alone_cannot_grant_consent`, `No_interactive_user_means_reject_without_prompt` | Düşük |
| I | Kullanıcı oturumu kapalıyken (oturum açma ekranı) bant görünmez | Oturum açma ekranında kullanıcı (ve arayüz ajanı) yok; güvenli masaüstünde pencere gösterilmez (SYSTEM'de girdi kabul etmeyen "bildirim" penceresi bilinçli olarak eklenmedi: SYSTEM'de arayüz yüzeyi açmamak için). Kullanıcı oturum açınca servis arayüz ajanını kullanıcı olarak başlatır, etkin oturumu yeniden bildirir ve bant hemen görünür (`Unattended_session_at_logon_screen_shows_banner_as_soon_as_ui_agent_connects`); denetim kaydı | Orta (kabul: o anda bilgilendirilecek kullanıcı yok) |
| E | Ctrl+Alt+Del kötüye kullanımı | Yalnızca `perms.control` ile, host `caps.sas` bildirdiyse; saniyede en fazla 1; `SoftwareSASGeneration` ilkesi kurulumda yalnızca kullanıcı açıkça izin verirse açılır; UAC asla kapatılmaz. Test: `Sas_requires_host_capability_and_control_permission` | Düşük |
| I | Servis modunda dosya SYSTEM adına yazılır | Servis modunda dosya aktarımı kapalı (`Files = null` → `rejected`); katılımsız izinler `file=false` | — (S4-4'teki kullanıcı belirteçli arayüz ajanı ileride dosya alıcısı olabilir) |
| T/D | Servis modunda H.264 kodlayıcı (S4-4) | Kodlama servis sürecinde, yakalama ajanından gelen ve `FrameAssembler`'da doğrulanan BGRA kare üzerinde; kanala yeni ayrıştırıcı eklenmedi. Kodlayıcı oluşturulamaz/bozulursa oturum JPEG karolara düşer (S4-1 ile aynı yol). Media Foundation MFT'leri oturum 0'da SYSTEM olarak çalışır (sürücü kodu) | Düşük (donanım kodlayıcı sürücüsü SYSTEM'de; normal uygulamada da kullanıcı sürecinde aynı sürücü çalışır) |

### 4.7a Domain kimliğiyle katılımsız erişim (S6-3, ADR-009, protocol.md §4.1.2)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| S | Çalınan teknisyen dizüstü | Kerberos bileti DC'ye ulaşmadan alınamaz (domain/VPN dışında çalışmaz); hesap devre dışı/gruptan çıkarılınca yeni bilet yok; isteğe bağlı `DomainAuthRequireKnownDevice`; denetimde kişi + SID | Orta: oturumu açık dizüstü VPN'deyken kullanılabilir (diğer domain hizmetleri gibi) |
| S/I | NTLM'e düşme (çevrimdışı kırma, aktarım) | Yalnızca Kerberos; NTLM iki tarafta ayrı GPO ile (varsayılan kapalı; hata avı 2: viewer HELLO `caps.domainNtlm` ile bildirir, yoksa host `Kerberos` ister); kullanılan paket iki uçta denetlenir. Testler: `Ntlm_fallback_only_when_policy_explicitly_allows_it`, `Real_client_refuses_ntlm_bad_spn_and_missing_binding_before_touching_sspi`, `Kerberos_only_client_never_falls_back_to_ntlm_off_domain` (Windows) | Düşük |
| S/T | Belirteç aktarımı / MITM | Kanal bağı (`tls-server-end-point`) iki uçta zorunlu; SPN ilkesi; karşılıklı doğrulama zorunlu (viewer). Testler: `Token_bound_to_another_tls_connection_is_rejected`, `Wrong_target_name_is_rejected_by_spn_policy` (Windows), `Viewer_rejects_host_that_accepts_without_completing_mutual_authentication` | Düşük |
| E | Sahte host teknisyen jetonunu kullanır | Taklit düzeyi Identification; yetki devri yok | Düşük |
| E | Geniş/iç içe grup ile istenmeyen yetki | SID ile; geniş SID'ler reddedilir; CheckTokenMembership (iç içe dahil, yalnızca-reddet hariç); anonim/konuk/SYSTEM ret | Orta: AD grup yönetimi kurumun sorumluluğu |
| D | Tahmin / SSPI yüklemesi | Cihaz başına üstel bekleme + 10'da 1 saat kilit (bellekte, 1024 LRU), genel dakikada 30; şifre yolundan ayrı; mesaj/tur/süre sınırları (6 belirteç, 64 KiB, 30 sn) | Düşük |
| R | Kim bağlandı? | Denetim kaydı ve Olay Günlüğü (1110/1111/1112) `ALAN\kullanıcı` + SID; bant doğrulanan kullanıcıyı gösterir | Düşük |
| S/E | Kötü niyetli host başka hizmetin SPN'ini ister (`HOST/dc01…`) ve teknisyenin biletini aktarır (KrbRelay sınıfı, A5) | Hata avı 2: viewer bilet istemeden önce SPN'i denetler — adla bağlanıldıysa SPN'in bilgisayar kısmı o ad olmalı; ID/IP ile bağlanıldıysa SPN cihaz anahtarına TOFU ile sabitlenir, değişirse `domain_spn_mismatch` ile `Begin` çağrılmadan kapanır; yalnızca `HOST/`; doğrulanan ad bağlanırken gösterilir. Kanal bağı ayrıca aktarılan bileti iç TLS'e bağlar. Testler: `Viewer_refuses_ticket_when_host_asks_for_a_different_spn_than_the_pinned_one`, `Viewer_checks_spn_against_name_or_pin_before_requesting_a_ticket`, `Spn_host_must_match_connected_name` | Düşük–Orta: ID ile **ilk** bağlantıda (TOFU) adla karşılaştırılacak bir şey yok; kullanıcı gösterilen adı görmeli |
| I | Bilgisayar FQDN'si sızar | SPN yalnızca özellik açık ve viewer istediğinde; tüm retler `unattended_denied` | Düşük |

### 4.7b Olay Günlüğü (S6-4)
- Yalnızca meta veri (`AuditEventIds.Format`): içerik, şifre, belirteç yok; denetim karakterleri atılır (sahte satır/olay
  eklenemez, `Format_is_key_value_metadata_without_injected_lines`); değer başına 512 karakter.
- Kaynak MSI'da kayıtlı; servis eksikse oluşturur; kullanıcı uygulaması oluşturmaz. Yazma hatası oturumu etkilemez
  (`CompositeAuditLog`). Kalan risk: Application günlüğünü okuyabilen yerel kullanıcılar bağlantı meta verisini görür
  (audit.log'dan farklı olarak) — kurumsal izleme için bilinçli.

### 4.8 Oturum araçları (S5-3: yeniden başlatma, kilit, sistem bilgisi, kalite, kısayollar, geçmiş, Wake-on-LAN)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| E/D | **Teknisyen (veya ele geçirilmiş viewer) host'u istenmeden yeniden başlatır** (kaydedilmemiş iş kaybı, hizmet kesintisi) | RESTART_REQ yalnızca onaylı oturumda + kontrol izniyle; host kullanıcısına bağlantı onayından **ayrı** bir pencere (varsayılan ve × = Hayır, Enter/Esc = Hayır, "Yeniden başlat" 1,5 sn pasif, 55 sn'de Hayır); aynı anda tek pencere (birden çok viewer olsa da bir kez sorulur); onay okuma döngüsünü bekletmez. Arayüz ajanı yoksa `unavailable` (sessiz onay yok). Katılımsız oturumda pencere yok: yalnızca makine sahibi yönetici penceresinden "uzaktan yeniden başlatmaya izin ver"i açtıysa (varsayılan kapalı). Windows `shutdown /r /t 5` ile kullanıcıya uyarı gösterir. Testler: `SessionToolsTests` (onay reddi/kabulü, görüntü izniyle ret, katılımsız ayarı, servis modunda iptal) | Düşük (onaylayan kullanıcı sonucu kabul etmiştir) |
| R | Yeniden başlatma/kilitleme/sistem bilgisi iz bırakmaz | Denetim kaydı: `restart_request`, `restart` (`confirmed`/`unattended`), `restart_denied` (neden), `lock`, `sysinfo`; içerik yok. Oturum geçmişi (her iki tarafta) kullanılan özellikleri listeler | Düşük |
| I | **Sistem bilgisi ile parmak izi/kişisel veri toplama** | Yalnızca onaylı oturumda; içerik sabit ve dar: OS adı, makine adı, **yalnızca oturumdaki kullanıcının adı**, CPU adı/çekirdek, bellek, sabit diskler (boyut/boş), ekran çözünürlükleri ("Monitör N"; aygıt adı yok), açık kalma süresi, yerel IPv4. **Seri numarası, ürün anahtarı, BIOS/donanım kimliği, kullanıcı listesi, kurulu program listesi YOK.** 2 sn'de en fazla bir toplama; metinler temizlenir, diziler sınırlı (viewer'da ayrıştırma düşman kabul eder). Teknisyen zaten ekranı görebilmektedir | Düşük |
| I | MAC adresinin paylaşılması (Wake-on-LAN için) | Yalnızca onaylı oturumda TOOLS_INFO ile; viewer yalnızca "son bağlantılar" kaydına yazar (yerel ayar dosyası). MAC yerel ağ dışında anlam taşımaz ama cihaz tanımlayıcıdır; geçersiz/çoklu yayın MAC atılır | Düşük (kabul) |
| D | Wake-on-LAN kötüye kullanımı | Yalnızca kullanıcı "Uyandır"a basınca, kayıtlı MAC'e 3 kez 102 baytlık UDP yayını (port 9); yanıt beklenmez, gelen paket işlenmez | Düşük |
| E | **Sistem kısayolu kancası (WH_KEYBOARD_LL) tuş kaydedici gibi davranır** | Varsayılan **kapalı**, her pencerede yeniden kapalı başlar; yalnızca anahtar açıkken kurulur, pencere öndeyken ve uzak yüzey odaktayken yalnızca sistem kısayollarını (Win, Alt+Tab, Ctrl/Alt+Esc, Alt+F4, PrtSc, Win+…; fiziksel modda Ctrl/Alt) alır ve yalnızca uzağa gönderir; kaydetmez/günlüğe yazmaz. Pencere kapanınca/anahtar kapanınca kaldırılır; alınmış basılı tuşlar uzakta bırakılır. Enjekte edilmiş tuşlara dokunmaz. Ctrl+Alt+Del işletim sistemince ayrılmıştır | Düşük |
| T | Ekran görüntüsü kaydı | Yalnızca viewer'da, kullanıcının seçtiği yere (Kaydet iletişim kutusu); host'a hiçbir mesaj gitmez. Teknisyen zaten ekranı görmektedir | Düşük |
| T/I | **Oturum geçmişi dosyası ve CSV dışa aktarma** (formül enjeksiyonu: karşı tarafın bildirdiği ad `=HYPERLINK(...)` olabilir) | Yerel `%LOCALAPPDATA%\<Ürün>\session-history.jsonl`; yalnızca meta veri (başlangıç/bitiş, süre, yön, ID/parmak izi öneki, ad, sabit sözlükten özellik kodları, neden kodu). Okurken her satır düşman kabul edilir (bozuk satır atlanır, metin temizlenir, özellikler sözlükle süzülür), dosya 1 MiB'ı aşınca en eski kayıtlar atılır. CSV'de her hücre tırnaklanır, `= + - @` sekme/CR ile başlayan hücrelere `'` eklenir. Testler: `SessionHistoryTests` | Düşük |
| D | Kalite tercihi ile host'u zorlama | QUALITY_PREF yalnızca AIMD sınırlarını sabit üç profilden birine çeker; sınırların dışına çıkılamaz | Düşük |

### 4.4d Ekranda çizim kaplaması (S5-1, S6-0 bağımsız inceleme sonrası; A1'e karşı, PLAN §5 kural 1)

| STRIDE | Tehdit | Önlem | Kalan risk |
|---|---|---|---|
| I/E | Kötü niyetli viewer, kalın/siyah çizgilerle host monitörünü karartır ("gizlilik perdesi"), arkada habersiz işlem yapar | **Tek grup saydamlığı:** tüm çizgiler tek katmanda birleşip bir kez ≤ %50 saydamlıkla basılır; üst üste binen çizgiler koyulaşmaz (lazer dahil). Dolgu yok; kalınlık en fazla 12 px (alımda kırpılır). Çizim yalnızca **kontrol izinli** oturumda; yalnızca izleme oturumunun komutları yok sayılır. Host banttan temizler/izni kapatır. Testler `Many_overlapping_black_strokes_never_darken_screen_beyond_group_opacity`, `View_only_session_cannot_annotate_and_host_ignores_forced_commands`, `Annotation_width_is_capped_at_12_but_old_wide_strokes_are_clamped_not_rejected` | Düşük: %50 karartma okunabilirliği azaltır ama ekranı gizlemez |
| S | Host perdeyi görür ama viewer görmez (viewer'ın gördüğü ≠ host'un gördüğü) | Kaplama yakalamadan hariç tutulmaz; DXGI katmanlı pencereleri zaten yakalar, GDI yedeği `CAPTUREBLT` ile kopyalar. Test `Gdi_capture_includes_layered_windows_so_viewer_sees_what_host_sees` | Düşük |

### 4.9 Oturum açma bilgisi yazma (viewer → host, etki alanı şifresi)
- Şifre yalnızca viewer'daki PasswordBox'ta durur; gönderimden sonra temizlenir. Diske, loga, oturum geçmişine, panoya yazılmaz.
- Metin mevcut INPUT_TEXT ile iç TLS içinde gider; relay göremez. Host yalnızca "Kontrol" izni varsa yazar (yeni yetki yok).
- Alan içindeki denetim karakterleri atılır (alan gizlice Enter/Tab basamaz); Tab/Enter yalnızca pencerenin kendisinden eklenir.
- Kalıntı risk: host'ta tuş kaydedici varsa yazılan şifreyi görür (elle yazmayla aynı). .NET dizeleri bellekte GC'ye kadar kalabilir.

## 5. Açık bulgular (S1-4)

> Not: W-* bulgularındaki dosya adları (`ViewerForm.cs`, `ConsentForm.cs`, `SessionBanner.cs`, `TESTING.md`) kaldırılan ilk WinForms arayüzüne aittir. Düzeltmeler yeni arayüze (`FoxiDesk.Desktop`) taşındı; güncel kanıt için `security-checklist.md`. Elle test listesi artık `docs/ELLE-TEST.md`.

| ID | Önem | Bulgu | Durum |
|---|---|---|---|
| **B-1** | **Yüksek (tasarım)** | **Güvenlik kodu, ilk bağlantıda kötü niyetli relay'e karşı yeterli değil.** Kod 6 hane (~20 bit) ve taahhütsüz (commitment yok). Relay (A2), viewer'a kendi anahtarı K1 ile host gibi görünür (viewer bu host'u ilk kez görüyorsa TOFU kabul eder), viewer'ın kodunu `kod(V,K1)` öğrenir; sonra host'a viewer gibi bağlanırken host sertifikasını gördükten **sonra** istemci sertifikasını seçer: önceden üretilmiş ~1 milyon P-256 anahtarlık bir havuzdan `kod(K2,H) = kod(V,K1)` olan K2'yi bulur (yalnızca ~1 M SHA-256, saniyenin altında). Havuz bir kez üretilir (~1 dk) ve her kurbanda tekrar kullanılır. İki ekrandaki kodlar aynı görünür. Bilinen cihazlarda TOFU korur; risk **ilk bağlantıdadır** — QuickSupport senaryosunda ise neredeyse her bağlantı ilk bağlantıdır. | Açık — protokol kararı gerekli (Kural 3 gereği kendi taahhüt protokolümüzü yazmıyoruz). Öneriler: (1) Faz 6'da kontrol düzlemi imzalı teknisyen sertifikası (asıl çözüm); (2) o zamana kadar kodu uzatmak (≥ 12 hane ≈ 40 bit, havuz maliyeti ~10¹² anahtar) veya tam parmak izi karşılaştırması seçeneği; (3) host tarafında da bilinen teknisyen TOFU'su. Kanal bağlama (tls-exporter) tek başına yetmez: MITM sunucu rolündeyken kendi rastgele değerlerini öğütebilir. **Ürün sahibi kararı 2026-12-01: v0.1'de kabul edildi; müşteriye çıkmadan önce zorunlu (Faz 6 teknisyen sertifikası).** |
| W-1 | Orta | Viewer panosu, host izin verdiği anda otomatik ve sürekli paylaşılıyor (`ViewerForm.cs:261,295-314`): kötü niyetli host teknisyenin panosunu (parolalar) okur ve ona metin itebilir. | ✅ **Kapatıldı** (242cc8c): viewer'da her oturumda kapalı başlayan "Panoyu paylaş" anahtarı; kapalıyken pano okunmaz/yazılmaz. Doğrulama: `security-checklist.md` W-1 satırı, `TESTING.md` 9.0–9.0e |
| W-2 | Düşük | `RemoteView` GDI+ ile saldırgan verisini çözüyor (`RemoteView.cs:150`). Core artık boyutu doğruluyor; kod çözücü yüzeyi kalıyor. | Bilgi; Windows güncel tutulmalı |
| W-3 | Düşük–Orta | Onay penceresinde "Kontrol edebilir" varsayılan işaretli (`ConsentForm.cs:111`) — Kural 11 (en az yetki). | ✅ **Kapatıldı** (242cc8c): "Kontrol edebilir" varsayılan kapalı. Doğrulama: `TESTING.md` 2.2b, 2.8b |
| W-4 | Düşük–Orta | Oturum bandı yalnızca birincil monitörde (`SessionBanner.cs:114`); viewer ikinci monitörü izlerken o ekrandaki kullanıcı bandı görmeyebilir (Kural 1). | ✅ **Kapatıldı** (242cc8c): `SessionBanners` her monitörde bant, ekran düzeni değişince yeniden oluşturulur. Doğrulama: `TESTING.md` 3.7–3.9 |
| W-5 | Düşük | Karşı tarafın adını gösteren `Label`'larda `UseMnemonic` açık (`ConsentForm.cs:55-62`, `SessionBanner.cs:46`): adda `&` karakterleri gizlenir/kısayol olur. | ✅ **Kapatıldı** (242cc8c): etiketlerde `UseMnemonic = false`, durum metninde `Ui.EscapeMnemonic`. Doğrulama: `TESTING.md` 2.14 |
| W-6 | Düşük–Orta | Host, onaydan **önce** HELLO ile adını gönderiyor (`HostSession.cs:87`); varsayılan ad Windows kullanıcı adı (`AppSettings.cs:30`). ID'yi bilen herkes kullanıcı adını öğrenir (KVKK). | ✅ **Kapatıldı** (242cc8c, bce0088): varsayılan görünen ad boş (eski ayarda Windows kullanıcı adıyla aynıysa bir kez temizlenir); ad yoksa viewer ID gösterir. Doğrulama: `TESTING.md` 1.7, 2.15, 2.16 |
| W-7 | Düşük | Denetim logu `%ProgramData%`'da ilk oluşturan kullanıcıya ait (`AppPaths.cs:31`); başka yerel kullanıcı dosyayı önceden oluşturup sahiplenebilir. | ✅ **Kapatıldı (ara çözüm)** (242cc8c): denetim logu `%LocalAppData%\<Ürün>\audit.log` (kullanıcıya özel). Doğrulama: `TESTING.md` 10.3. Makine geneli log + ACL Faz 8 |
| W-8 | Bilgi | CI eylemleri SHA ile değil etiketle sabitlenmiş (`.github/workflows/ci.yml`). | DevOps'a (tedarik zinciri sertleştirmesi) |

S1-4'te **düzeltilenler**: AIA ile ağ isteği (iç TLS iki yön + dış TLS), P-256 eğri denetimi, el sıkışması sonrası sertifika yeniden doğrulaması, renegotiation/resumption kapatma, JPEG bombası, ad temizleme sertleştirmesi, relay yeni-ID hız sınırları, relay toplam bağlantı tavanı. Ayrıntı ve testler: `CHANGELOG.md`, `security-checklist.md`.

## 6. v0.1 kapsamı dışında (bilinçli olarak)

| Konu | Neden kapsam dışı | Ne zaman / ön koşul |
|---|---|---|
| ~~Servis modu~~, ~~katılımsız erişim~~ | S4-2'de eklendi | §4.7 |
| **Dosya transferi** | Dizin dışına çıkma, büyük dosya DoS | Faz 5 |
| **Otomatik güncelleme / kod imzalama** | En değerli varlık (Kural 8); henüz anahtar yok | Faz 8: imzalı manifest (ECDSA P-256), Authenticode yayıncı denetimi, geri düşme koruması, HSM'de anahtar |
| **Kontrol düzlemi** (hesaplar, 2FA, doğrulanmış firma) | Henüz yok; v0.1'de viewer kimliği kendinden imzalıdır | Faz 6 (B-1'in asıl çözümü) |
| **Doğrudan bağlantı / NAT delme** | Yeni ağ yüzeyi | Faz 7 (iç TLS aynı kalır) |
| Yerel yönetici veya SYSTEM yetkili zararlı | Makineyi zaten ele geçirmiştir | — |
| Fiziksel erişim, yan kanal (zamanlama/güç) saldırıları istemci tarafında | Ürün tehdit modeli dışında | — |

## 7. Bakım
- Her faz sonunda bu dosya güncellenir (Kural 7). Yeni mesaj türü, yeni dosya, yeni ağ ucu = yeni satır.
- Açık bulgular kapatılınca §5'te "Durum" sütunu güncellenir, test adı yazılır.
