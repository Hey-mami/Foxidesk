# FoxiDesk Protokolü — v1

Bu dosya **sözleşmedir**. Relay (Go) ve uygulama (C#) bu dosyaya göre yazılır. Değişiklik yapılırsa iki taraf da güncellenir ve `v` artırılır.

## 1. Katmanlar

```
[ uygulama mesajları: çerçeveler ]      ← Bölüm 4
[ iç TLS (uçtan uca, karşılıklı sertifika) ]  ← Bölüm 3
[ relay bayt aktarımı ]
[ dış TLS (istemci ↔ relay, relay SPKI pin) ]  ← Bölüm 2
[ TCP ]
```

## 2. Relay handshake (dış TLS içinde)

- Relay TLS dinler (geliştirme varsayılanı `:8443`, üretim `:443`). En düşük sürüm TLS 1.2.
- Relay sertifikası kendinden imzalıdır. İstemciler **SPKI pin** ile doğrular:
  `pin = hex_küçük(SHA-256(SubjectPublicKeyInfo DER))`
- Handshake mesajları **tek satırlık JSON + `\n`**. Satır en fazla **4096 bayt** (satır sonu dahil). Daha uzunsa relay bağlantıyı kapatır.
- Bilinmeyen JSON alanları yok sayılır. `v` alanı zorunludur, şu an `1`. Desteklenmeyen sürümde relay `{"t":"error","code":"version"}` gönderip kapatır.
- İlk satır 10 sn içinde gelmezse relay kapatır. TLS + ilk satır(lar) için toplam süre 10 sn. Viewer'ın host'u beklediği süre bundan ayrıdır (15 sn, §2.2).
- `v` yalnızca bağlantının **ilk satırında** (`register`, `connect`, `join`) zorunludur. Eksikse `bad_request`, 1'den farklıysa `version`.
- Kontrol bağlantısında bilinmeyen mesaj tipi → `bad_request` ve bağlantı kapatılır.

### 2.1 Host kontrol bağlantısı

```
H→R {"t":"register","v":1,"pub":"<base64(SPKI DER)>"}
R→H {"t":"challenge","n":"<base64(32 rastgele bayt)>"}
H→R {"t":"proof","sig":"<base64(DER ECDSA-P256-SHA256 imza)>"}
R→H {"t":"registered","id":"482913075"}
```
- `pub`: ECDSA P-256 açık anahtarı, **kanonik** SPKI DER (.NET `ExportSubjectPublicKeyInfo` ve Go bu biçimi üretir). Başka algoritma veya kanonik olmayan biçim → `bad_request`.
- Geçersiz `proof` imzası → `bad_request`.
- Yeni ID oluşturma sınırı aşılırsa (§2.4) → `rate_limited` (istemci geri çekilip yeniden dener).
- İmzalanan veri: `ASCII("foxidesk-register-v1") || n (32 ham bayt) || relayPin (32 ham bayt, hex değil)`.
  - Hash: SHA-256. İmza biçimi: ASN.1 DER (Go `ecdsa.VerifyASN1`, .NET `DSASignatureFormat.Rfc3279DerSequence`).
- ID: 9 haneli ondalık, ilk hane 1–9, `crypto/rand`. Relay `ids.json` içinde `id → hex(SHA-256(SPKI))` tutar. Aynı anahtar her zaman aynı ID'yi alır.
- Aynı ID için yeni bir kontrol bağlantısı kayıt olursa eskisi kapatılır (son gelen kazanır — aynı anahtarı kanıtladığı için).
- Kayıttan sonra bağlantı açık kalır:
  - Host her 30 sn'de `{"t":"ping"}` gönderir, relay `{"t":"pong"}` yanıtlar.
  - Relay 90 sn boyunca hiçbir satır almazsa kapatır.
  - Relay gelen bağlantı için `{"t":"incoming","sid":"<32 hex>"}` gönderir.

### 2.2 Viewer bağlantısı

```
V→R {"t":"connect","v":1,"id":"482913075"}
      ... host veri bağlantısı join edene kadar bekler (en fazla 15 sn) ...
R→V {"t":"paired"}
```
Hata durumunda: `{"t":"error","code":"offline"}` (host çevrimiçi değil), `"rate_limited"`, `"timeout"` (15 sn içinde join yok), `"bad_request"`, `"busy"` (host'un zaten 8 bekleyen viewer'ı var veya relay ID kapasitesi dolu).

### 2.3 Host veri bağlantısı

```
H→R {"t":"join","v":1,"sid":"<incoming'deki sid>"}
R→H {"t":"paired"}
```
Bilinmeyen/süresi dolmuş sid → `{"t":"error","code":"bad_request"}`.

`paired` satırından **sonra** relay yalnızca ham bayt taşır. İki taraftan biri kapanınca diğeri de kapatılır.

### 2.4 Sınırlar (relay)

| Sınır | Değer |
|---|---|
| IP başına yeni bağlantı | dakikada 30 (kontrol + veri + viewer toplam) |
| IP başına `connect` | dakikada 10 |
| Hedef ID başına `connect` | dakikada 5 |
| IP başına eşzamanlı bağlantı | 50 |
| Bekleyen oturum zaman aşımı | 15 sn |
| Eşleşmiş oturumda boşta kalma | 30 dk (her iki yönde de bayt yoksa) |
| Host başına bekleyen viewer | 8 (aşılırsa `busy`) |
| Toplam eşzamanlı bağlantı (tüm IP'ler) | 20 000 (aşılırsa TLS'ten önce sessizce kapatılır) |
| IP başına **yeni ID** oluşturan kayıt | saatte 100 (aşılırsa `register` → `rate_limited`; ID'si olan anahtar etkilenmez) |
| Toplam **yeni ID** (tüm IP'ler) | saatte 3 000 (aşılırsa `rate_limited`) |

IP başına bağlantı hızı veya eşzamanlılık sınırı aşılırsa relay bağlantıyı **TLS'ten önce** sessizce kapatır (saldırgana ucuz cevap vermemek için). IPv6'da bu sınırlar /64 bloğu başına sayılır.

### 2.5 Log
Yalnızca meta veri: `ts, event, ip, id, sid, bytes_up, bytes_down, duration_ms, code`. İçerik **asla** loglanmaz.

## 3. İç TLS (uçtan uca)

`paired` sonrası aynı akış üzerinde ikinci TLS kurulur.
- **Viewer = TLS istemcisi**, **host = TLS sunucusu**. `TargetHost = "foxidesk-peer"`.
- İki taraf da cihaz sertifikası sunar (ECDSA P-256, kendinden imzalı). Host istemci sertifikası **zorunlu** tutar.
- Sürüm: işletim sistemi seçer (en az TLS 1.2).
- Doğrulama zincirle değil, **SPKI ile** yapılır:
  - Viewer: hedef ID için daha önce kaydedilmiş SPKI varsa eşleşmeli (değiştiyse `HostKeyChangedException`). Yoksa ilk kullanımda kaydedilir (TOFU).
  - Host: viewer SPKI'sini kaydeder ve onay penceresinde gösterir.
- **Güvenlik kodu:** `h = SHA-256(min(spkiV, spkiH) || max(spkiV, spkiH))` (bayt dizisi olarak sözlük sırası, SPKI = SHA-256(SPKI DER) 32 bayt).
  `kod = BigEndianUInt32(h[0..4]) % 1_000_000`, 6 hane, sıfırla doldurulur, `"482 913"` biçiminde gösterilir.

## 4. Uygulama mesajları (iç TLS içinde)

Çerçeve: `[u32 uzunluk BE][u8 tip][yük]`. `uzunluk = 1 + len(yük)`. En büyük uzunluk **8 MiB**. Aşarsa bağlantı kapatılır.
Tüm çok baytlı sayılar **big-endian**. JSON yükleri UTF-8.

| Kod | Ad | Yön | Yük |
|---|---|---|---|
| 0x01 | HELLO | ↔ | JSON `{"v":1,"name":"Ali","role":"viewer"\|"host","caps":{"codecs":["h264","jpeg-tiles"],"keyboard":["scancode","unicode"]}}` — `codecs` tercih sırasıyla (bkz. §4.3); `jpeg-tiles` her zaman listede |
| 0x02 | CONSENT | H→V | JSON `{"accepted":true,"perms":{"view":true,"control":true,"clipboard":false,"file":false,"fileRead":false},"reason":null}` (`file`/`fileRead` eksikse false; `fileRead` S5-2, §4.2.1) |
| 0x10 | SCREEN_INFO | H→V | JSON `{"monitors":[{"index":0,"name":"DISPLAY1","x":0,"y":0,"w":1920,"h":1080,"primary":true}],"active":0}` |
| 0x11 | TILES | H→V | ikili: `u32 frameNo, u16 screenW, u16 screenH, u16 count`, sonra her karo: `u16 x, u16 y, u16 w, u16 h, u32 len, len bayt JPEG`. JPEG Huffman temel/genişletilmiş/aşamalı (SOF0/1/2) olmalı ve SOF'taki boyut karonun `w×h` değerine **eşit** olmalı; değilse viewer protokol ihlali sayıp kapatır |
| 0x12 | CURSOR | H→V | ikili: `i32 x, i32 y, u8 visible, u8 hasShape`, hasShape=1 ise: `u16 w, u16 h, u16 hotX, u16 hotY, u32 len, len bayt BGRA32 (w*h*4)` |
| 0x13 | ACK | V→H | `u32 frameNo` |
| 0x14 | SELECT_MONITOR | V→H | JSON `{"index":1}` |
| 0x15 | REFRESH | V→H | boş — host bir sonraki karede tüm ekranı gönderir |
| 0x16 | VIDEO_CONFIG | H→V | JSON `{"codec":"h264","width":1920,"height":1080,"profile":"main","bitrate":4000000,"hw":true}` — video akışı (yeniden) başlıyor. `codec` viewer'ın ilan ettiği bir video kodeği, `width`/`height` 1..16384 (ekran boyutu; çözülen kare buna kırpılır), `profile` `baseline`\|`main`\|`high`, `bitrate` 1..10⁹ (bilgi), `hw` isteğe bağlı (yalnızca gösterim). Aksi → protokol ihlali |
| 0x17 | VIDEO_FRAME | H→V | ikili: `u32 frameNo, u8 flags (bit0 = anahtar kare; diğer bitler 0), u32 len, len bayt Annex-B NAL` — `len` ≥ 1 ve yükün kalanına **eşit** (en fazla 8 MiB − 9). VIDEO_CONFIG'ten önce gelirse protokol ihlali. `frameNo` TILES ile ortak sayaçtır; ACK (0x13) ile onaylanır |
| 0x18 | KEYFRAME_REQ | V→H | boş — çözücü hatası/yenileme: host bir sonraki video karesini anahtar kare kodlar (en fazla ~500 ms'de bir karşılanır). Video yoksa yok sayılır |
| 0x19 | VIDEO_STATS | H→V | ikili (S7, §4.3): saniyede bir kodlama/gönderim ölçümleri — **yalnızca sayılar**. Yalnızca viewer HELLO'da `caps.stats=true` dediyse gönderilir. Viewer'dan gelirse protokol ihlali |
| 0x1A–0x1F | — | — | video için ayrılmış (kullanılmıyor; gelirse yok sayılır) |
| 0x20 | INPUT_KEY | V→H | `u16 scancode, u8 flags` (bit0 = bırakma, bit1 = extended) |
| 0x21 | INPUT_MOUSE | V→H | `u8 kind (0 hareket,1 bas,2 bırak,3 tekerlek,4 yatay tekerlek), u8 button (0 sol,1 sağ,2 orta,3 X1,4 X2), u16 x, u16 y, i16 delta` — x,y seçili monitöre göre 0..65535 normalize |
| 0x22 | INPUT_TEXT | V→H | UTF-8 metin (en fazla 4 KiB) |
| 0x23 | RELEASE_ALL | V→H | boş — basılı tüm tuş/fare düğmelerini bırak |
| 0x30 | CLIPBOARD | ↔ | UTF-8 metin (en fazla 1 MiB) |
| 0x40 | FILE_OFFER | V→H | JSON `{"id":<u32>,"name":"...","size":<u64>,"sha256":"<64 hex>","dir":"Proje/alt"}` — `dir` isteğe bağlı (S5-2 klasör gönderimi, §4.2.1) |
| 0x41 | FILE_ACCEPT | H→V | JSON `{"id":..,"offset":<u64>}` (offset>0 = devam) |
| 0x42 | FILE_CHUNK | V→H | ikili: `u32 id, u64 offset, bayt` (veri 1..64 KiB) |
| 0x43 | FILE_DONE | V→H | `u32 id` |
| 0x44 | FILE_RESULT | H→V | JSON `{"id":..,"ok":true/false,"reason":"rejected\|hash_mismatch\|too_large\|io\|cancelled\|no_permission\|bad_name\|busy"}` |
| 0x45 | FILE_CANCEL | ↔ | `u32 id` |
| 0x46 | FILE_ACK | H→V | JSON `{"id":..,"offset":<u64>}` — host'un o ana kadar aldığı bayt (akış denetimi) |
| 0x47 | FS_LIST_REQ | V→H | JSON `{"req":<u32>,"path":"desktop/Faturalar"}` — S5-2, §4.2.1 (`path` "" = kökler) |
| 0x48 | FS_LIST | H→V | JSON `{"req":..,"ok":true,"path":"..","entries":[{"name":"..","dir":bool,"size":<u64>,"mtime":<unix sn>,"link":bool,"label":".."}],"more":bool}` veya `{"req":..,"ok":false,"reason":".."}` (en fazla 1 MiB, 5000 öğe) |
| 0x49 | FS_GET | V→H | JSON `{"id":<u32>,"path":"desktop/Teklif.pdf"}` — dosya indirme isteği (`id` artan) |
| 0x4A | FS_FILE | H→V | JSON `{"id":..,"name":"..","size":<u64>}` — indirme başlıyor |
| 0x4B | FS_CHUNK | H→V | ikili: FILE_CHUNK ile aynı (`u32 id, u64 offset, bayt`) |
| 0x4C | FS_ACK | V→H | JSON: FILE_ACK ile aynı (`{"id":..,"offset":..}`) |
| 0x4D | FS_END | H→V | JSON `{"id":..,"ok":true,"sha256":"<64 hex>"}` veya `{"id":..,"ok":false,"reason":".."}` |
| 0x4E | FS_CANCEL | V→H | `u32 id` |
| 0x4F | FS_PERMS | H→V | JSON `{"fileRead":bool}` — host "Dosya alabilir"ı oturum sırasında açtı/kapattı |
| 0x50 | SAS_REQ | V→H | boş — Ctrl+Alt+Del (S4-2). Yalnızca host HELLO'da `caps.sas=true` dediyse ve `perms.control=true` ise; aksi hâlde host **yok sayar**. Host saniyede en fazla bir SAS işler |
| 0x51 | UNATTENDED_AUTH | V→H | JSON `{"password":"..."}` (1–256 karakter) — katılımsız erişim (S4-2). Yalnızca viewer HELLO'da `caps.unattended=true` dediyse, HELLO'dan sonra **bir kez**; aksi protokol ihlali |
| 0x52 | DOMAIN_AUTH_INFO | H→V | JSON `{"spn":"HOST/pc03.corp.example","pkg":"Kerberos"}` — S6-3, §4.1.2. `spn` `HOST/` + DNS adı (≤ 258 karakter), `pkg` `Kerberos` (ilke NTLM'e izin verirse `Negotiate`). En fazla 1 KiB; HELLO'dan sonra **bir kez**, yalnızca viewer `caps.domainAuth=true` dediyse |
| 0x53 | DOMAIN_AUTH_TOKEN | ↔ | ikili: SSPI/GSS belirteci (1..64 KiB) — S6-3, §4.1.2. Viewer en fazla **6** belirteç gönderir; INFO'dan önce veya CONSENT'ten sonra gelirse protokol ihlali |
| 0x54–0x5F | (ayrılmış) | — | S6 için ayrılmış |
| 0x60 | CHAT | ↔ | ikili: `u8 n, n bayt gönderen adı (UTF-8, 0..192; 0 = ad yok), metin (UTF-8, 1..12000 bayt, ≤ 4000 karakter)` — oturum içi sohbet (S5-1, §4.4) |
| 0x61 | ANNOTATE_STATE | H→V | JSON `{"enabled":true}` — bu oturum şu an çizebilir mi (host izni + kontrol izni; S5-1/S6-0, §4.4) |
| 0x62 | ANNOTATE | V→H | ikili çizim komutu (S5-1, §4.4) |
| 0x63–0x6F | — | — | S5-1 için ayrılmış (kullanılmıyor) |

| 0x70 | TOOLS_INFO | H→V | JSON `{"restart":bool,"lock":bool,"sysinfo":bool,"mac":"AA-BB-CC-DD-EE-FF"}` — S5-3, onaydan hemen sonra bir kez (bkz. §4.5) |
| 0x71 | SYSINFO_REQ | V→H | boş — sistem özeti iste (§4.5) |
| 0x72 | SYSINFO | H→V | JSON sistem özeti (§4.5) |
| 0x73 | QUALITY_PREF | V→H | JSON `{"preset":"quality"}` — `quality` / `balanced` / `speed` (§4.5) |
| 0x74 | QUALITY_STATE | H→V | JSON `{"preset":..,"fps":..,"bitrate":..,"jpeg":..}` (bilgi) |
| 0x75 | RESTART_REQ | V→H | boş — uzaktan yeniden başlatma isteği (§4.5) |
| 0x76 | RESTART_RESULT | H→V | JSON `{"ok":bool,"reason":"rejected"}` — neden: rejected, timeout, no_permission, unavailable, busy, error |
| 0x77 | LOCK_REQ | V→H | boş — uzak oturumu kilitle (Win+L karşılığı) |
| 0x78–0x7C | (ayrılmış) | — | S5-3 oturum araçlarına ayrılmış; onaydan sonra gelirse yok sayılır |
| 0x7D | PONG | ↔ | `u64` (PING'deki değer) |
| 0x7E | PING | ↔ | `u64` gönderenin zaman damgası (ms) |
| 0x7F | CLOSE | ↔ | JSON `{"reason":"user"}` |

**HELLO adı (hata avı 2):** kurum gelen bağlantıları kapattıysa (`DisableIncoming`, S6-2) host HELLO'da görünen ad göndermez (boş ad; viewer "ad yok" gösterir) — reddedilecek bağlantıya ad açıklanmaz (W-6).

**HELLO yetenekleri (S4-2):** `caps.sas` (host → viewer, bool): uzaktan Ctrl+Alt+Del destekleniyor (servis modu + `SoftwareSASGeneration` ilkesi). `caps.unattended` (viewer → host, bool): viewer HELLO'dan hemen sonra UNATTENDED_AUTH gönderecek. İkisi de yalnızca `true` iken yazılır; eksik = `false` (eski sürümlerle uyumlu).

**HELLO yetenekleri (S6-3):** `caps.domainAuth` (viewer → host, bool): `caps.unattended` ile birlikte gelir; viewer şifre yerine Windows domain kimliğiyle (§4.1.2) doğrulanacak. Bu durumda UNATTENDED_AUTH gönderilirse protokol ihlali. `caps.domainNtlm` (viewer → host, bool; hata avı 2): viewer'ın kendi `DomainAuthAllowNtlm` ilkesi açık — host yalnızca bu varken `pkg:"Negotiate"` ister.

**HELLO yetenekleri (S5-1):** `caps.chat` (↔, bool): sohbet destekleniyor. `caps.annotate` (↔, bool): host'ta çizim kaplaması var (host) / viewer çizim gönderebilir ve ANNOTATE_STATE'i anlar (viewer). Yalnızca `true` iken yazılır.

**HELLO yetenekleri (S7):** `caps.stats` (viewer → host, bool): viewer VIDEO_STATS (0x19) ölçümlerini gösterebilir. Yalnızca `true` iken yazılır.

### 4.1 Akış

```
V: HELLO →            ← H: HELLO
                      (host onay penceresi; en fazla 30 sn)
                      ← H: CONSENT (accepted=false ise H kapatır)
                      ← H: SCREEN_INFO
                      ← H: TILES (frameNo=1, tüm ekran) / CURSOR ...
V: ACK(1) →           ← H: TILES(2) ...
```
- **Geri basınç:** Host, en fazla **N** onaylanmamış kare (TILES veya VIDEO_FRAME) tutar. Beklerken değişen bölgeleri biriktirir; onay gelince birikimi tek karede gönderir (videoda: ara kareler hiç kodlanmaz, en yeni ekran kodlanır — P-kare zinciri kopmaz). S7 (P5): N uyarlanır — `N = clamp(⌈(bit hızı / 8) × taban RTT / ortalama kare boyutu⌉, 2, 8)` (taban RTT: son 10 sn'nin en küçük PING RTT / ACK gecikmesi; ortalama: P-kareler ve olağan TILES). 2'nin üstündeki kareler ayrıca yalnızca en eski onaysız kare taban RTT + 50 ms'den gençse gönderilir (yavaş viewer'da gecikme birikmez). Uygulama ayrıntısıdır; tel biçimi değişmez — eski uçlar (sabit 2) birlikte çalışır.
- **ACK zamanı:** viewer TILES için ACK'ı karoları uyguladıktan sonra gönderir. VIDEO_FRAME için (S7 P5) ACK'ı kare **varınca**, biçim denetiminden sonra ve çözmeden **önce** gönderir; sonraki kareyi önceki işlenene kadar okumaz (geri basınç korunur). Kareyi ayrı bir çözme iş parçacığına devreden viewer, o kuyruğu sınırlı tutmalıdır. Eski viewer'ın çözdükten sonra ACK göndermesi de geçerlidir.
- Viewer izinsiz mesaj gönderirse (control=false iken INPUT_*, clipboard=false iken CLIPBOARD) host mesajı **yok sayar**.
- Herhangi bir ayrıştırma hatası → bağlantı kapatılır.
- **Eşzamanlı oturum sınırı (S5-4):** host aynı anda en fazla `MaxSessions` viewer kabul eder (varsayılan **2**, ayarla
  1–4; servis modu ve eski WinForms uygulaması **1**). Onay penceresi bekleyen bağlantılar da sayılır (onay seli olmasın).
  Sınır doluyken gelen viewer onay penceresi açılmadan `CONSENT accepted=false reason="busy"` alır ve bağlantı kapanır;
  aynı anda en fazla bir "meşgul" yanıtı yürütülür (fazlası hemen kapatılır). Etkin oturumlar etkilenmez. Her viewer
  **kendi** onayından (katılımsızda kendi UNATTENDED_AUTH'undan) ve kendi izinlerinden geçer; önceki onay devralınmaz.
  Yeni mesaj kodu yok: her oturum bu belgedeki akışı ayrı ayrı yürütür.
- Taraflardan biri 30 sn boyunca hiçbir çerçeve almazsa kapatır (PING her 10 sn).

### 4.1.1 Katılımsız erişim (S4-2)

```
V: HELLO {caps.unattended:true} →     ← H: HELLO {caps.sas?}
V: UNATTENDED_AUTH {password} →
                      (host onay penceresi AÇMAZ; iki koşulu denetler)
                      ← H: CONSENT accepted=true, perms {view, control, clipboard}   (file=false)
                   ya ← H: CONSENT accepted=false, reason="unattended_denied"
```
- Yalnızca servis modunda; varsayılan **kapalı** (makine sahibi yönetici yetkisiyle açar).
- **İki koşul birden:** viewer'ın iç TLS'te kanıtladığı SPKI izin listesinde **ve** şifre doğru (PBKDF2-SHA256 600.000, 16 bayt salt, sabit zamanlı karşılaştırma).
- Kapalı, şifre yok, cihaz izinli değil, şifre yanlış, kilitli — hepsi aynı yanıt: `unattended_denied` (hangisi olduğu söylenmez). Ret durumunda onay penceresine **düşülmez**.
- Kilitleme: 3 yanlıştan sonra her deneme için bekleme 1, 2, 4 … sn; 10 yanlışta 1 saat. Sayaç diskte. Bekleme/kilitte şifre denetlenmez.
- UNATTENDED_AUTH 10 sn (HELLO zaman aşımı) içinde gelmezse `timeout`.
- Onay verilse bile oturum boyunca bant gösterilir (PLAN.md §5 kural 1); denetim kaydı: `unattended_request`, `unattended_ok`/`unattended_fail` (ayrıntı kodu; şifre asla).
- Şifre yalnızca iç TLS içinde gider; relay görmez. Viewer şifreyi saklamaz.

### 4.1.2 Domain kimliğiyle katılımsız erişim (S6-3, ADR-009)

```
V: HELLO {caps.unattended:true, caps.domainAuth:true} →     ← H: HELLO
                      (kapalı / domain üyesi değil / hız sınırı → doğrudan CONSENT accepted=false reason="unattended_denied"; INFO yok)
                      ← H: DOMAIN_AUTH_INFO {"spn":"HOST/pc03.corp.example","pkg":"Kerberos"}
V: DOMAIN_AUTH_TOKEN (Kerberos AP-REQ, kanal bağlı) →
                      ← H: DOMAIN_AUTH_TOKEN (AP-REP: karşılıklı doğrulama)   [gerekirse birkaç tur]
                      ← H: CONSENT accepted=true, perms {view, control, clipboard}   (file=false)
                   ya ← H: CONSENT accepted=false, reason="unattended_denied"
```
- Mekanizma: Windows Negotiate (SSPI) — .NET `NegotiateAuthentication`; kendi kriptomuz yok. Belirteçler yalnızca iç
  TLS içinde gider; relay görmez.
- **Yalnızca Kerberos.** Viewer NTLM'e düşmez. Host'ta ve viewer'da ayrı ayrı `DomainAuthAllowNtlm=1` Grup İlkesi varsa
  host `pkg:"Negotiate"` ister ve NTLM kabul edilebilir (varsayılan kapalı). Viewer ilkesini HELLO'da `caps.domainNtlm`
  ile bildirir; bu yoksa host kendi ilkesi açık olsa da `pkg:"Kerberos"` ister (hata avı 2: NTLM izni olmayan viewer
  Kerberos'u kaybetmesin). Viewer, kendi ilkesi izin vermiyorsa `Negotiate`/`NTLM` isteyen (eski) host'a belirteç
  üretmez (oturum kapanır).
- **Kanal bağı zorunlu:** iki taraf da iç TLS'in `tls-server-end-point` değerini (RFC 5929; host sertifikasının özeti)
  SSPI'ye verir. Belirteç başka bir TLS bağlantısına aktarılırsa (MITM/relay saldırısı) SSPI reddeder.
- **SPN:** `HOST/<bilgisayar>.<dns soneki>` (bilgisayar hesabının kendiliğinden kayıtlı adı; servis SYSTEM olarak çalışır).
  Viewer bileti bu SPN için ister; host'ta SPN ilkesi (ExtendedProtectionPolicy) de denetlenir.
- **Viewer SPN'i denetler (hata avı 2):** SPN tamamen host'tan geldiği için viewer bilet istemeden önce: yalnızca `HOST/`
  sınıfı; kullanıcı adla/DNS adıyla bağlandıysa SPN'in bilgisayar kısmı o adla eşleşmeli (kısa ad ↔ FQDN'in ilk etiketi,
  büyük/küçük harf duyarsız); ID veya IP ile bağlandıysa SPN o cihaz için **TOFU ile sabitlenir** (ilk başarılı karşılıklı
  doğrulamada) ve sonra değişirse bilet üretilmez. Uymazsa viewer belirteç göndermeden kapatır (yerel neden
  `domain_spn_mismatch`, kabloda `error`). Amaç: kötü niyetli host'un başka bir hizmete (ör. `HOST/dc01…`) bilet aldırıp
  aktarması (KrbRelay sınıfı). Viewer, doğrulanan bilgisayar adını bağlanırken gösterir.
- **Karşılıklı doğrulama zorunlu:** viewer, kabul eden CONSENT geldiğinde kendi bağlamı Kerberos ile *tamamlanmış ve
  karşılıklı doğrulanmış* değilse oturumu kapatır (protokol). Taklit düzeyi yalnızca **Identification**: host belirteçle
  teknisyen adına hiçbir kaynağa erişemez.
- **Yetki:** doğrulanan hesabın jetonunda (iç içe gruplar dahil) yöneticinin izin verdiği grup SID'lerinden biri olmalı
  (`CheckTokenMembership`). Geniş gruplar (Domain Users -513, Domain Computers -515, Everyone, Authenticated Users …)
  izinli grup olarak kabul edilmez. Anonim/konuk/SYSTEM reddedilir. İsteğe bağlı `DomainAuthRequireKnownDevice=1`: viewer
  SPKI'si de katılımsız izin listesinde olmalı.
- **Hız sınırı (şifre yolundan ayrı):** cihaz (viewer SPKI) başına 3 ücretsiz deneme, sonra 1, 2, 4 … sn bekleme,
  10 başarısızlıkta 1 saat kilit (bellekte, en fazla 1024 cihaz); ayrıca tüm cihazlar için dakikada 30 deneme.
- **Sınırlar:** INFO ≤ 1 KiB; belirteç 1..64 KiB; viewer'dan en fazla 6 belirteç; her adım HELLO zaman aşımı (10 sn),
  tüm değişim 30 sn.
- Tüm retler aynı yanıt: `unattended_denied` (neden söylenmez). Denetim kaydı ayrıntı kodu (`domain_not_member`,
  `domain_locked`, `domain_badbinding` …) ve doğrulanan `ALAN\kullanıcı` + SID yazar; belirteç asla.
- Varsayılan **kapalı**: Grup İlkesi (`DomainAuthEnabled`, `DomainAuthGroups`) veya servis ayarı açar; ilke ayarı ezer.
  Bant oturum boyunca görünür ve doğrulanan kullanıcıyı gösterir (PLAN.md §5 kural 1).
- SPN (bilgisayarın tam adı) yalnızca özellik açıkken ve viewer istediğinde gönderilir.

### 4.3 Video (Faz 7, H.264)

```
V: HELLO caps.codecs=["h264","jpeg-tiles"] →    ← H: HELLO caps.codecs=["h264","jpeg-tiles"]
                      ← H: CONSENT, SCREEN_INFO
                      ← H: VIDEO_CONFIG {codec:"h264",width,height,...}
                      ← H: VIDEO_FRAME(1, anahtar kare) / CURSOR ...
V: ACK(1) →           ← H: VIDEO_FRAME(2) ...
                      (ekran ~1 sn değişmez) ← H: TILES(n) — yüksek kaliteli JPEG, videonun üstüne
V: KEYFRAME_REQ →     ← H: VIDEO_FRAME(m, anahtar kare)
```
- **Pazarlık:** viewer kodekleri tercih sırasıyla ilan eder; host listedeki **ilk desteklediği** kodeği seçer. `jpeg-tiles` her iki tarafta zorunlu yedektir (viewer listesinde yoksa host `unsupported` ile reddeder). Eski viewer (`["jpeg-tiles"]`) ve eski host (VIDEO_* göndermez) değişmeden çalışır. Bilinmeyen kodek adları yok sayılır.
- **Akış:** host ilk karede ve her çözünürlük/kodlayıcı değişiminde VIDEO_CONFIG gönderir; ardından gelen ilk VIDEO_FRAME anahtar karedir (SPS/PPS içerir). Monitör değişince anahtar kare. S7 (P4): bunlar ve KEYFRAME_REQ dışında anahtar kare **yoktur** (GOP ≈ sonsuz/600 sn; takılma sonrası anahtar kare kaldırıldı) — viewer çözemediği karede KEYFRAME_REQ göndermelidir. Kodlayıcı açılamaz/bozulursa host oturumu kapatmadan `jpeg-tiles`'a düşer ve bir sonraki TILES'ta **tüm ekranı** gönderir.
- **Hibrit netlik:** ekran ~1 sn değişmezse host, video ile gönderdiği bölgeleri yüksek kaliteli JPEG TILES olarak (≤ ~512 KiB'lık mesajlarla) yeniden gönderir. Viewer bu karoları videonun üstüne çizer ve sonraki video karelerinde, video o karoda gerçekten değişmedikçe (piksel farkı eşiği) korur.
- **Uyarlanabilir kalite (host, AIMD):** ACK gecikmesi − taban gecikme − karenin kendi aktarım süresi > 150 ms veya 1 sn ACK yoksa: bit hızı ÷2 (≥ 1 Mbit/sn), fps ×⅔ (≥ 5), JPEG kalitesi −10 (≥ 40). Aksi hâlde kareler akarken saniyede +1 Mbit/sn (≤ 20), +5 fps (≤ 30; S7 P7: donanım H.264 kodlayıcıda ≤ 60), +5 kalite (≤ 85). Taban: son 10 sn'deki en küçük ACK gecikmesi / PING RTT.
- **RTT:** PING yükü gönderenin zaman damgasıdır; PONG gelince süre gönderenin tekdüze saatiyle ölçülür. Viewer RTT ölçümü için ~2 sn'de bir PING gönderir (sessizlik kuralı değişmez).
- **Güvenlik:** VIDEO_FRAME baytları çözücüye gitmeden önce boyut/biçim denetlenir; çözücü hatası oturumu düşürmez, viewer KEYFRAME_REQ gönderir. Relay video içeriğini görmez (iç TLS).
- **VIDEO_STATS (0x19, H→V, S7):** viewer HELLO'da `caps.stats=true` derse host saniyede bir gönderir (eski viewer bu bayrağı göndermez → hiç gönderilmez; eski host hiç göndermez → viewer panelinde yalnızca kendi ölçümleri). Yük, büyük endian, **34 bayt** (sürüm 1):

  | Bayt | Alan | Açıklama |
  |---|---|---|
  | 0 | `u8 version` | 1. Başka bir değer: mesaj **yok sayılır** (ileri uyumluluk) |
  | 1 | `u8 flags` | bit0 = donanım kodlayıcı, bit1 = H.264 etkin (0: JPEG karolar). Diğer bitler 0; değilse ihlal |
  | 2 | `u16 fps` | son ~1 sn'de gönderilen görüntü karesi (VIDEO_FRAME + TILES) / sn |
  | 4 | `u32 encodeAvgUs` | kare başına ortalama kodlama süresi (µs; renk dönüşümü + kodlayıcı) |
  | 8 | `u32 encodeMaxUs` | aralıktaki en uzun kodlama süresi (µs) |
  | 12 | `u32 sentBps` | gönderilen görüntü verisi (bit/sn) |
  | 16 | `u32 targetBps` | uyarlanabilir kalitenin hedef bit hızı |
  | 20 | `u16 skipped` | pencere dolu olduğu için kaçırılan kare fırsatı (kare aralığı başına en fazla 1) |
  | 22 | `u16 keyframes` | aralıktaki anahtar kare sayısı |
  | 24 | `u16 window` | uçuştaki kare penceresi (o anki sınır) |
  | 26 | `u16 inFlightMax` | aralıkta gözlenen en çok onaysız kare |
  | 28 | `u16 rttMs` | host'un taban gecikmesi (ms); `0xFFFF` = bilinmiyor |
  | 30 | `u32 avgFrameBytes` | ortalama kare boyutu (bayt) |

  34 bayttan kısa yük ihlaldir; fazlası (gelecek alanlar) yok sayılır (üst sınır 64 KiB). İçerik, ad, ID, dosya veya pano bilgisi **taşımaz**; iç TLS içindedir, relay görmez ve loglamaz. Viewer bu sayıları Ctrl+Shift+D ölçüm panelinde gösterir ve kullanıcı isterse yerel bir CSV'ye (yalnızca sayılar) yazar.

### 4.2 Dosya aktarımı (v1: yalnızca viewer → host)

```
V: FILE_OFFER {id,name,size,sha256} →
                      ← H: FILE_ACCEPT {id,offset}      (veya FILE_RESULT ok=false)
V: FILE_CHUNK(id, offset, ≤64 KiB) → ...
                      ← H: FILE_ACK {id,offset}         (en geç her 1 MiB'ta)
V: FILE_DONE(id) →
                      ← H: FILE_RESULT {id,ok}          (host SHA-256'yı doğrular)
```
- **İzin:** yalnızca CONSENT'te `perms.file=true` ise. Oturum düzeyinde izindir; v1'de her dosya için ayrıca sorulmaz. İzin yoksa host `FILE_RESULT no_permission` döner.
- **Sınırlar:** dosya en fazla **4 GiB** (aşarsa `too_large`). Oturum başına en fazla **1 etkin aktarım**; ikinci teklif `busy` ile reddedilir (ilki etkilenmez). `id` oturum içinde yeniden kullanılamaz (protokol ihlali).
- **Ad:** host adı değiştirmez, yalnızca kabul/ret eder (`bad_name`): boş, `.`/`..`, `/ \ : < > " | ? *`, denetim/biçim (bidi: U+202E vb.)/satır-paragraf ayırıcı/eşi olmayan vekil karakter, sonda nokta veya boşluk, Windows ayrılmış adları (`CON PRN AUX NUL COM0-9 LPT0-9`, üst simge rakamlı `COM¹²³ LPT¹²³`, `CONIN$ CONOUT$`; uzantılı da: `CON.txt`), 200 karakterden uzun.
- **Devam:** host, aynı (ad, boyut, sha256) için önceki denemeden kalan veriyi tutuyorsa `FILE_ACCEPT.offset` > 0 verir; viewer o ofsetten devam eder, host özeti eldeki veriden başlatır. v1 Windows alıcısı kısmi dosyayı kopmada sildiği için her zaman `offset=0` verir.
- **Parçalar** sıralıdır: `offset` = o ana kadar alınan bayt; boşluk, taşma (`offset+len > size`), bilinmeyen `id` veya `offset < size` iken FILE_DONE → protokol ihlali (bağlantı kapatılır). İptal/hata sonrası yolda kalan parçalar ve FILE_DONE yok sayılır.
- **Akış denetimi:** viewer FILE_ACK almamış en fazla **1 MiB** veri tutar (FILE_ACCEPT.offset ilk onaydır). Host en geç her 1 MiB'ta (bu uygulama: 256 KiB) FILE_ACK gönderir; ACK `offset` ≤ gönderilen ve azalmayan olmalı. Host, son gönderdiği ACK'tan 1 MiB'tan fazla ileri giden parçayı ihlal sayar.
- **Öncelik:** FILE_CHUNK düşük önceliklidir: viewer, bekleyen başka bir çerçeve (girdi, ACK, PING) varsa önce onu yazar. Ekran karoları ters yönde akar; pencere 1 MiB ile sınırlı olduğu için TILES ACK gecikmesi de sınırlıdır.
- **Bitiş:** FILE_DONE'da host SHA-256'yı karşılaştırır: eşitse dosyayı kalıcı adına taşır (`ok=true`), değilse kısmi dosyayı siler (`hash_mismatch`). FILE_CANCEL (V→H) → host kısmi dosyayı siler ve `FILE_RESULT cancelled` döner. H→V FILE_CANCEL viewer'da aktarımı `cancelled` ile bitirir. Bağlantı koparsa host kısmi dosyayı siler. Disk hatası → `io`; platform dosya kabul etmiyorsa → `rejected`.
- Viewer v1'de FILE_OFFER/CHUNK/DONE almaz (protokol ihlali); host FILE_ACCEPT/ACK/RESULT almaz.

### 4.4 Sohbet ve ekranda çizim (S5-1, kodlar 0x60–0x6F)

**Ortak:** üç mesaj da yalnızca CONSENT (kabul) sonrasında anlamlıdır. Onaydan önce gelen CHAT/ANNOTATE **biçim olarak doğrulanır** (bozuksa protokol ihlali) ama içerik **yok sayılır**. Relay hiçbirini göremez (iç TLS); Core içerik loglamaz, denetim kaydına yazmaz, diske yazmaz.

**CHAT (0x60, ↔):** yalnızca iki taraf da HELLO'da `caps.chat=true` dediyse gönderilir; host sohbeti kapalıysa gelen CHAT yok sayılır.
- Yük: `u8 n`, `n` bayt gönderen adı, kalan bayt metin. Katı UTF-8 (geçersiz bayt → ihlal). `n ≤ 192` ve ad ≤ 64 karakter; metin 1..12000 bayt ve ≤ 4000 UTF-16 karakter. Aşım/eksik → protokol ihlali.
- **Düz metin:** alıcı metni temizler (satır sonları `\n`, sekme → boşluk; denetim, biçim/bidi (U+202E…), özel kullanım, eşi olmayan vekil ve görünmez dolgu karakterleri atılır; en fazla 2 ardışık satır sonu, harf başına en fazla 3 aksan; baş/son boşluk kırpılır). Boş kalan mesaj atılır. Biçim, HTML ve bağlantılar yorumlanmaz/çalıştırılmaz.
- **Gönderen adı:** host → viewer yönünde isteğe bağlıdır (çoklu viewer'da kimin yazdığını göstermek için); görünen ad kurallarıyla temizlenir; kimlik kanıtı değildir. Host, viewer'ın yazdığı adı **yok sayar** ve gönderen olarak oturumun (onayda gösterilen) adını kullanır.
- **Hız sınırı:** her iki yönde, gönderen ve alıcıda kova: 10 mesaj birikir, saniyede 2 dolar. Alıcıda sınırı aşan mesajlar atılır (bağlantı kapatılmaz).

**ANNOTATE_STATE (0x61, H→V):** host `caps.annotate=true` ve viewer `caps.annotate=true` ise, CONSENT'ten hemen sonra ve host kullanıcısının "çizime izin ver" seçimi değiştikçe (yalnızca değişince) gönderilir. `enabled` zorunlu; eksik → ihlal. Viewer'dan gelirse ihlal. `enabled=false` iken viewer ANNOTATE göndermez; host gelenleri yok sayar.
- **İzin (S6-0):** çizim oturumun **kontrol** iznini (`perms.control=true`) gerektirir. `enabled = host destekliyor ∧ "çizime izin ver" ∧ perms.control`. Yalnızca izleme oturumuna her zaman `enabled=false` gider (host kullanıcısı izni açsa da) ve gelen ANNOTATE (biçim yine doğrulanır, kimlik sayacı ilerler) yok sayılır. Viewer kontrol izni yoksa çizim düğmesini pasif gösterir (ipucu: kontrol izni gerekir).

**ANNOTATE (0x62, V→H):** koordinatlar o an yakalanan monitöre göre 0..65535 normalize (INPUT_MOUSE gibi). Yük uzunluğu komuta göre **tam** olmalı; aksi ihlal. Host'tan gelirse ihlal.

| op | Ad | Yük | Uzunluk |
|---|---|---|---|
| 1 | BEGIN | `u8 op, u32 id, u8 tool, u8 color, u8 width, u16 x, u16 y` | 12 |
| 2 | POINTS | `u8 op, u32 id, u16 n, n × (u16 x, u16 y)`, 1 ≤ n ≤ 128 | 7 + 4n |
| 3 | END | `u8 op, u32 id` | 5 |
| 4 | CLEAR | `u8 op` | 1 |
| 5 | UNDO | `u8 op` (son lazer olmayan çizgiyi siler) | 1 |

- `tool`: 0 kalem, 1 ok, 2 dikdörtgen, 3 elips, 4 lazer işaretçi. `color` 0..7 (palet: kırmızı, turuncu, sarı, yeşil, mavi, mor, beyaz, siyah). `width` (uzak piksel): gönderen **1..12** yazar (S6-0; eskiden 32). Alıcı **1..32**'yi kabul eder ve 12'den kalını **12'ye kırpar** (eski sürümlerle uyum; ihlal değil); 0 veya 33+ → ihlal. Diğer alanlarda aralık dışı → ihlal.
- BEGIN `id`'leri oturum içinde **kesin artan** olmalı (eşit/küçük → ihlal; izin yokken gelenler de sayılır). Yeni BEGIN önceki açık çizgiyi bitirir. Bilinmeyen/bitmiş `id`'ye POINTS/END yok sayılır.
- Şekillerde (ok/dikdörtgen/elips) yalnızca başlangıç ve son nokta tutulur. Çizgi başına en fazla 4096 nokta, tahtada en fazla 200 çizgi (en eskisi silinir). Lazer izi son 32 noktadır ve son hareketten sonra 1,5 sn içinde söner.
- **Hız sınırı:** host'ta kova 240 komut, saniyede 120 dolar; aşan komutlar atılır (END hiç atılmaz).
- **Gösterim (host):** yakalanan monitörün üstünde saydam, tıklama geçirgen, odak almayan bir kaplama; yalnızca çizgi (dolgu yok), oturum bandının altında kalır. **Tek katman, tek saydamlık (S6-0):** tüm çizgiler (lazer dahil) tek yüzeyde birleştirilip bir kez **≤ %50** grup saydamlığıyla basılır; üst üste binen çizgiler koyulaşmaz, yani 200 çizgi × 4096 nokta ile bile ekranın hiçbir noktası yarıdan fazla örtülemez (PLAN §5 kural 1, gizlilik perdesi yok). Viewer'ın yerel önizlemesi de aynı kuralla çizilir. Host kullanıcısı istediği an temizler veya izni kapatır (kaplama kapanır). Kaplama yakalamadan hariç tutulmaz: viewer çizimleri ekran görüntüsünde görür (GDI yedek yakalayıcısı da `CAPTUREBLT` ile katmanlı pencereleri kopyalar — host ne görüyorsa viewer da onu görür). Viewer monitör değiştirirse host çizimleri siler.

### 4.2.1 Dosya göz atma ve indirme (S5-2: host → viewer) + klasör gönderimi

```
V: FS_LIST_REQ {req,path} →           ← H: FS_LIST {req,ok,path,entries,more} (veya ok=false,reason)
V: FS_GET {id,path} →                 ← H: FS_FILE {id,name,size}   (veya FS_END ok=false)
                                      ← H: FS_CHUNK(id, offset, ≤64 KiB) ...
V: FS_ACK {id,offset} →               (viewer her 256 KiB'ta; pencere 1 MiB)
                                      ← H: FS_END {id,ok,sha256}    (viewer SHA-256'yı doğrular)
V: FS_CANCEL(id) →                    ← H: FS_END {id,ok=false,reason=cancelled}
                                      ← H: FS_PERMS {fileRead}      (izin değişince, her an)
```
- **Kodlar:** yalnızca 0x47–0x4F yeni. 0x40–0x46'nın ikili/JSON biçimleri (CHUNK, ACK) aynen yeniden kullanılır ama ayrı kodlarla — yön karışmasın diye viewer 0x40–0x46'yı almaz, host 0x48/0x4A/0x4B/0x4D/0x4F'yi almaz (protokol ihlali).
- **İzin:** CONSENT `perms.fileRead=true` (onayda **"Dosya alabilir"**, varsayılan **kapalı**; `perms.file`'dan ayrı). Göz atma da bu izne bağlıdır. Host izni oturum sırasında açıp kapatabilir → FS_PERMS. Kapatınca süren indirme `no_permission` ile biter. İzin yokken istekler `ok=false,reason=no_permission` alır (bağlantı kapanmaz). Platform göz atmayı desteklemiyorsa (servis modu) onayda seçenek çıkmaz, izin hep kapalıdır.
- **Yol biçimi:** `/` ile ayrılmış parçalar; ilk parça host'un verdiği **kök kimliği** (`desktop`, `documents`, `downloads`, sürücü harfi `C`…), `""` = kök listesi. Her parça FILE_OFFER ad kurallarına uyar (`..`, `:`, `\`, ayrılmış ad, denetim karakteri yok); en fazla 4096 karakter, 64 parça. Aksi `bad_path`. Viewer gerçek host yolunu hiç görmez.
- **Host denetimleri:** yol kökten çözülür ve kökün altında kaldığı denetlenir; gizli/sistem öğeler listelenmez ve çözülemez (`not_found`), bağlantılar (symlink/junction) `link:true` olarak gösterilir ama izlenmez (`link`), uygulama veri klasörleri (denetim kaydı, anahtarlar) hariç tutulur (`not_found`). Dosya ≤ 4 GiB (`too_large`). Oturum başına aynı anda 1 listeleme + 1 indirme (`busy`). FS_GET `id` öncekinden büyük olmalı (aksi protokol ihlali).
- **Sebepler:** `no_permission`, `not_found`, `bad_path`, `link`, `wrong_type`, `too_large`, `io`, `busy`, `cancelled`.
- **Viewer denetimleri:** FS_FILE `name` istenen yolun son parçasıyla aynı olmalı, `size` ≤ 4 GiB; parçalar sıralı, `offset+len ≤ size`, pencere aşımı → protokol ihlali. Dosya seçilen klasöre gizli `.part` olarak yazılır, FS_END'de SHA-256 doğrulanır, Mark-of-the-Web eklenir ve var olanın üzerine yazmadan (`ad (1).uz`) kalıcı adına taşınır. İndirilen dosya asla otomatik açılmaz.
- **Klasör gönderimi (viewer → host):** FILE_OFFER'a isteğe bağlı `dir` ("Proje/alt", her parça ad kurallarına uyar, en fazla 64 parça); host dosyayı `İndirilenler\<Ürün>\Proje\alt` altına yazar, bağlantı olan alt klasörleri reddeder (`bad_name`). Eski host `dir`'i bilmez → viewer yalnızca tek dosya gönderir. Klasör indirmesi (host → viewer) viewer'da yinelemeli FS_LIST + FS_GET ile yapılır (en fazla 10 000 dosya, 32 derinlik).

### 4.5 Oturum araçları (S5-3, 0x70–0x7C)

```
                      ← H: CONSENT accepted=true
                      ← H: TOOLS_INFO {restart, lock, sysinfo, mac}      (host araç sağlıyorsa; bir kez)
V: SYSINFO_REQ →      ← H: SYSINFO {...}
V: QUALITY_PREF →     ← H: QUALITY_STATE {preset, fps, bitrate, jpeg}
V: LOCK_REQ →         (host kullanıcı oturumunu kilitler)
V: RESTART_REQ →      (host kullanıcısına ayrı onay penceresi; varsayılan "Hayır", ≤ 60 sn)
                      ← H: RESTART_RESULT {ok:true}  → ~0,5 sn sonra yeniden başlatma, ← H: CLOSE {"reason":"restart"}
                   ya ← H: RESTART_RESULT {ok:false, reason}
```
- **Ne zaman:** yalnızca onaylı oturumda. Host, CONSENT'ten önce gelen araç isteklerini **yok sayar**; viewer CONSENT'ten önce
  araç mesajı alırsa protokol ihlali sayar. Yanlış yönde gelen bilinen tip (ör. viewer → host SYSINFO) → protokol ihlali.
  Aralıktaki bilinmeyen kodlar (0x78–0x7C) yok sayılır (ileri uyumluluk). TOOLS_INFO hiç gelmezse (eski/araçsız host)
  viewer araçları pasif gösterir.
- **TOOLS_INFO:** `restart` = kontrol izni + platform destekliyor + (katılımsız oturumda) makine sahibi izin verdi;
  `lock` = kontrol izni + platform kilitleyebiliyor; `sysinfo` her zaman true; `mac` isteğe bağlı (yalnızca Wake-on-LAN için
  viewer'ın "son bağlantılar" kaydına yazılır; geçersiz/çoklu yayın/sıfır MAC atılır).
- **SYSINFO:** `{"os","machine","user","cpu","cores","ramTotal","ramFree","disks":[{"name","total","free"}],
  "displays":[{"name","w","h","primary"}],"uptime"(sn),"ips":["192.168.1.20"]}`. Metinler ≤ 128 karakter ve temizlenir
  (denetim/bidi karakteri yok); disk ≤ 26, ekran ≤ 16, IP ≤ 16 (aşarsa protokol ihlali); negatif sayılar 0 sayılır.
  `user` yalnızca oturum açmış kullanıcının adıdır — **seri numarası, ürün anahtarı, kullanıcı listesi, donanım kimliği
  gönderilmez**. Host en fazla 2 sn'de bir toplar (sıkça istek yok sayılır); her gönderim denetim kaydına `sysinfo` yazılır.
- **QUALITY_PREF:** `quality` (En iyi kalite), `balanced` (Dengeli, varsayılan), `speed` (En hızlı); bilinmeyen değer =
  `balanced`. Görüntü izni gerekir. Host uyarlanabilir kalitenin (§4.3) sınırlarını değiştirir: `quality` → JPEG 70..90,
  en düşük bit hızı = üst sınırın ¼'ü; `speed` → JPEG ≤ 55, bit hızı ≤ 4 Mbit/sn (≥ 0,5), fps ≤ 20; `balanced` → §4.3
  varsayılanları. QUALITY_STATE yalnızca bilgi içindir (viewer FPS'i ve gelen veri hızını kendisi ölçer).
- **LOCK_REQ:** kontrol izni gerekir; host saniyede en fazla 1 işler; denetim kaydı `lock`. Servis modunda kilitleme
  kullanıcının arayüz ajanında yapılır.
- **RESTART_REQ:** kontrol izni gerekir. Onaylı oturumda host kullanıcısı **ayrı** bir pencerede onaylamalıdır
  (bağlantı onayı yeterli değildir; varsayılan ve × = Hayır, 55 sn'de kendiliğinden Hayır; aynı anda tek pencere — birden
  çok viewer olsa da kullanıcıya bir kez sorulur, ikinci istek `busy`/`rejected`). Katılımsız oturumda pencere açılmaz;
  yalnızca makine sahibi Katılımsız erişim yönetiminde "uzaktan yeniden başlatmaya izin ver"i açtıysa kabul edilir
  (varsayılan kapalı, aksi `no_permission`). Onay verecek arayüz yoksa `unavailable`. Denetim kaydı:
  `restart_request`, `restart` (ayrıntı `confirmed`/`unattended`) veya `restart_denied` (ayrıntı = neden). Oturum başına
  aynı anda bir istek (`busy`). Onay okuma döngüsünü bekletmez (PING sürer).
- **Yeniden bağlanma (viewer):** `ok:true` alındıktan sonra oturum kapanınca viewer "Yeniden başlatılıyor, bekleniyor…"
  gösterir; 15 sn sonra başlayıp 5 sn arayla en fazla 10 dk aynı bağlantı isteğiyle (aynı hedef, aynı kimlik doğrulama)
  yeniden dener. Yeni oturum her zamanki gibi onay (veya katılımsız parola + izin listesi) ister. Host anahtarı
  değişmişse otomatik deneme durur.

## 5. Yerel ağ modu (sunucusuz)

Aynı ağdaki (ev/ofis Wi-Fi) iki cihaz relay olmadan bağlanır. Relay modu (§2) değişmez; uygulama relay ayarlı değilse
varsayılan olarak bu modda açılır (Ayarlar → "Yerel ağ (sunucusuz)" / "Relay sunucusu").
§3 (iç TLS, TOFU, güvenlik kodu) ve §4 (mesajlar, onay, izinler) **aynen** geçerlidir; yalnızca taşıma ve ID farklıdır.

### 5.1 Kendini doğrulayan ID
```
id = BE_u64(SHA-256(SPKI DER)[0..8]) % 900_000_000 + 100_000_000      → 9 hane, ilk hane 1–9
```
Test vektörü: `SHA-256(SPKI) = 00 01 02 … 1f` → `752306183`.
Viewer, iç TLS el sıkışmasında host sertifikasının SPKI'sinden ID'yi hesaplar; aradığı ID'ye **eşit değilse bağlantıyı
keser** (`LanIdMismatchException`, HELLO/onay yok). TOFU anahtarı `lan:<id>` (relay ID'leriyle karışmaz).
IP ile bağlanırken ID bilinmiyorsa kontrol yapılamaz; koruma güvenlik kodu + TOFU'dur ve viewer'a türetilen ID gösterilir.

> Tehdit notu: ID ~30 bittir; çevrimdışı ~1e9 anahtar üretimiyle aynı ID'yi veren bir anahtar bulunabilir. Yerel ağ
> prototipi için kabul edildi: güvenlik kodu (iki ekranda karşılaştırılır) ve daha önce bağlanılmış cihazlarda TOFU
> uyarısı korur. Relay modu etkilenmez.

### 5.2 Taşıma (TCP)
- Host tüm IPv4 arayüzlerinde **TCP 45000**'i dinler (doluysa 45001–45009). Windows'ta `ExclusiveAddressUse`.
- Kabul edilen soket doğrudan iç TLS'in sunucu tarafıdır (relay el sıkışması yok); sonrası §4.1.
- Sınırlar: TLS el sıkışması 15 sn; aynı anda en fazla **4** el sıkışması; IP başına dakikada **10** yeni bağlantı
  (aşan TLS'ten önce sessizce kapatılır); eşzamanlı oturum sınırı relay moduyla aynı (§4.1; sınırı aşan viewer `CONSENT accepted=false reason="busy"`).
- Uygulama yalnızca pencere görünürken dinler (gizli mod yok).

### 5.3 Keşif (UDP 45100)
UTF-8 JSON, en fazla **512 bayt**, tek düzey nesne; bilinmeyen/yinelenen alan, yanlış tür → paket yok sayılır.

| Paket | Biçim |
|---|---|
| Duyuru | `{"p":"foxidesk-lan","v":1,"id":"482913075","port":45000}` — `port` 1024–65535; S6-4: isteğe bağlı `"name":"MUHASEBE-PC03"` |
| Sorgu | `{"p":"foxidesk-lan","v":1,"q":1}` |

- Host 2 sn'de bir duyuru yayınlar: `255.255.255.255:45100` ve her arayüzün yönlendirilmiş yayın adresi.
  **Kullanıcı adı yoktur (W-6).** S6-4: bilgisayar adı (`name`) **yalnızca** Grup İlkesi `AllowLanNameBroadcast=1` ise
  eklenir (varsayılan yok). `name` tek etiketli NetBIOS/DNS adı olmalı (1–63, harf/rakam/tire, baş/son tire yok, yalnızca
  rakam değil); geçersizse **tüm paket** yok sayılır. Sorguda `name` olamaz. Ad yoksa paket v1 ile bayt bayt aynıdır.
- **Ad kimlik değildir:** herkes her adı duyurabilir. Viewer adı her zaman doğrulanan ID'nin yanında gösterir; aynı ad
  birden fazla cihazda görünürse uyarır ve yazılan ad belirsizse ID ile seçilmesini ister. Listeden seçilen cihaza
  bağlanırken duyurulan ID TLS'te doğrulanır (§5.1).
- **DNS adı/IP ile bağlanma (S6-4):** viewer yazılan adı DNS ile çözer (yalnızca IPv4, en fazla 4 adres), her adreste
  45000–45009'u sırayla dener (deneme başına ~1,5 sn) ve iç TLS'e geçer. ID biliniyorsa doğrulanır; bilinmiyorsa TOFU +
  güvenlik kodu korur ve türetilen ID gösterilir. Hatalar: `bad_request` (geçersiz ad), `lan_name_not_found` (çözülemedi),
  `unreachable`.
- Viewer 45100'ü paylaşımlı (`SO_REUSEADDR`) dinler, başlangıçta ve "Yenile"de sorgu yayınlar. Duyuru yapan host,
  sorgunun kaynağına unicast duyuru ile yanıt verir (saniyede en fazla 20 yanıt). 45100 alınamazsa rastgele port
  kullanılır ve her 2 sn'de sorgu gönderilir (yalnızca yanıtlar alınır).
- Kayıt 8 sn duyuru gelmezse silinir; kendi ID'si yok sayılır; en fazla 64 cihaz. Viewer **duyurunun kaynak IP'sine +
  duyurulan porta** bağlanır. Duyuru kimlik kanıtı değildir: kimlik §5.1'deki TLS kontrolüyle doğrulanır.
