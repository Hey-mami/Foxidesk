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
| 0x01 | HELLO | ↔ | JSON `{"v":1,"name":"Ali","role":"viewer"\|"host","caps":{"codecs":["jpeg-tiles"],"keyboard":["scancode","unicode"]}}` |
| 0x02 | CONSENT | H→V | JSON `{"accepted":true,"perms":{"view":true,"control":true,"clipboard":false},"reason":null}` |
| 0x10 | SCREEN_INFO | H→V | JSON `{"monitors":[{"index":0,"name":"DISPLAY1","x":0,"y":0,"w":1920,"h":1080,"primary":true}],"active":0}` |
| 0x11 | TILES | H→V | ikili: `u32 frameNo, u16 screenW, u16 screenH, u16 count`, sonra her karo: `u16 x, u16 y, u16 w, u16 h, u32 len, len bayt JPEG`. JPEG Huffman temel/genişletilmiş/aşamalı (SOF0/1/2) olmalı ve SOF'taki boyut karonun `w×h` değerine **eşit** olmalı; değilse viewer protokol ihlali sayıp kapatır |
| 0x12 | CURSOR | H→V | ikili: `i32 x, i32 y, u8 visible, u8 hasShape`, hasShape=1 ise: `u16 w, u16 h, u16 hotX, u16 hotY, u32 len, len bayt BGRA32 (w*h*4)` |
| 0x13 | ACK | V→H | `u32 frameNo` |
| 0x14 | SELECT_MONITOR | V→H | JSON `{"index":1}` |
| 0x15 | REFRESH | V→H | boş — host bir sonraki karede tüm ekranı gönderir |
| 0x20 | INPUT_KEY | V→H | `u16 scancode, u8 flags` (bit0 = bırakma, bit1 = extended) |
| 0x21 | INPUT_MOUSE | V→H | `u8 kind (0 hareket,1 bas,2 bırak,3 tekerlek,4 yatay tekerlek), u8 button (0 sol,1 sağ,2 orta,3 X1,4 X2), u16 x, u16 y, i16 delta` — x,y seçili monitöre göre 0..65535 normalize |
| 0x22 | INPUT_TEXT | V→H | UTF-8 metin (en fazla 4 KiB) |
| 0x23 | RELEASE_ALL | V→H | boş — basılı tüm tuş/fare düğmelerini bırak |
| 0x30 | CLIPBOARD | ↔ | UTF-8 metin (en fazla 1 MiB) |
| 0x7D | PONG | ↔ | `u64` (PING'deki değer) |
| 0x7E | PING | ↔ | `u64` gönderenin zaman damgası (ms) |
| 0x7F | CLOSE | ↔ | JSON `{"reason":"user"}` |

### 4.1 Akış

```
V: HELLO →            ← H: HELLO
                      (host onay penceresi; en fazla 30 sn)
                      ← H: CONSENT (accepted=false ise H kapatır)
                      ← H: SCREEN_INFO
                      ← H: TILES (frameNo=1, tüm ekran) / CURSOR ...
V: ACK(1) →           ← H: TILES(2) ...
```
- **Geri basınç:** Host, en fazla **2** onaylanmamış TILES karesi tutar. Beklerken değişen bölgeleri biriktirir; onay gelince birikimi tek karede gönderir.
- Viewer izinsiz mesaj gönderirse (control=false iken INPUT_*, clipboard=false iken CLIPBOARD) host mesajı **yok sayar**.
- Herhangi bir ayrıştırma hatası → bağlantı kapatılır.
- Taraflardan biri 30 sn boyunca hiçbir çerçeve almazsa kapatır (PING her 10 sn).
