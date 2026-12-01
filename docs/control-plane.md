# Kontrol düzlemi (Faz 6, v1)

`server/` — Go, yalnızca standart kütüphane (ADR-006). İkili: `foxidesk-server`. Kurulum ve komutlar: [`server/README.md`](../server/README.md).

Bu belge: mimari, API başvurusu, **teknisyen sertifikası profili**, host'un sertifikayı nasıl doğrulaması gerektiği, tehdit notları ve kalan işler.

---

## 1. Mimari

```
  Teknisyen (viewer)                 foxidesk-server                    Müşteri (host)
  ──────────────────                 ───────────────                    ──────────────
  1. POST /api/v1/auth/login  ───▶  parola + TOTP → erişim jetonu (15 dk)
  2. GET  /api/v1/tech-cert/nonce ▶ 32 bayt nonce (5 dk, tek kullanımlık)
  3. POST /api/v1/tech-cert   ───▶  PoP imzasını doğrula → CA ile 24 saatlik
                                    sertifika imzala (cihaz SPKI'si üzerine)
                                                                         MSI: ENROLL=XXXX-…
                                    POST /api/v1/devices/enroll  ◀──────  kod + SPKI + PoP
  4. İç TLS'te (relay üzerinden) istemci sertifikası olarak kendi cihaz sertifikası,
     yanında teknisyen sertifikası ──────────────────────────────────▶  gömülü CA ile doğrula,
                                                                         "✔ X Bilişim — Ali" göster
```

- **Relay'den ayrıdır** (ADR-003). Relay hesap veritabanına bağlı değildir; ileride relay de teknisyen sertifikasını aynı CA açık anahtarıyla doğrulayabilir (§7).
- **İçerik görmez** (Kural 4). Sunucu yalnızca hesap, cihaz anahtarı özeti ve meta veri tutar.
- **Durum:** `state/state.json` (tek JSON dosyası) + bellek içi oturumlar. Yeniden başlatma herkesi çıkışa zorlar (bilinçli).

### Paketler

| Paket | Görev |
|---|---|
| `internal/store` | `Store` arayüzü + `JSONFile`: her yazma `state.json.lock` (O_EXCL) alır, dosyayı diskten yeniden okur, değişikliği uygular, geçici dosya → fsync → rename → klasör fsync ile yazar. Okumalar dosya değiştiyse yeniden yükler. Böylece çalışan sunucu ve `admin` komutu birbirinin yazmasını kaybetmez. |
| `internal/auth` | PBKDF2-SHA256 (600 000 tekrar, 16 bayt tuz, sabit zamanlı karşılaştırma), TOTP, IP/hesap sınırları, oturum deposu |
| `internal/ca` | CA anahtarı, sertifika üretimi, PoP doğrulama, **host için referans doğrulama** (`VerifyTechCert`) |
| `internal/web` | JSON API + `html/template` konsol, CSRF, güvenlik başlıkları |

**SQLite:** Depolama `Store` arayüzünün arkasındadır. JSON dosyası v1 ölçeği (yüzlerce firma) içindir; her yazma tüm dosyayı yeniden yazar. SQLite'a (`modernc.org/sqlite`) geçiş yeni bir bağımlılıktır → önce yeni bir **ADR** (ADR-008; ADR-007 WPF kararıdır) ve kullanıcı onayı (ADR-006).

---

## 2. Kimlik doğrulama

| Konu | Uygulama |
|---|---|
| Parola | PBKDF2-HMAC-SHA256, ≥ 600 000 tekrar (`auth.MinIterations`), 16 bayt rastgele tuz, 32 bayt çıktı; parametreler kayıtla saklanır. Politika: 12–256 karakter, kontrol karakteri yok, e-postayla aynı olamaz, bileşim kuralı yok (ASVS 2.1). |
| TOTP | RFC 6238: HMAC-SHA1, 30 sn, 6 hane, 160 bit anahtar. ±1 adım pencere. Kabul edilen son adım (`totp_last_step`) kaydedilir; aynı veya daha eski adımın kodu reddedilir (pencere içinde tekrar kullanım yok). Kontrol ve güncelleme tek atomik depolama işleminde. RFC 6238 Ek B test vektörleriyle (SHA-1/256/512) doğrulanır. **Tüm kullanıcılar için zorunlu**: TOTP kurulmadan konsol ve API açılmaz. |
| Kurulum | İlk girişte anahtar metin olarak (4'lü gruplar) ve `otpauth://totp/FoxiDesk:e-posta?secret=…&issuer=FoxiDesk&algorithm=SHA1&digits=6&period=30` adresi gösterilir (QR kütüphanesi yok). Anahtar ancak doğru kod girilince kullanıcıya yazılır. |
| IP sınırı | IP (IPv6'da /64) başına 10 dakikada 30 giriş denemesi (parola + TOTP adımları birlikte) → `429`. Kayıt: 10 dakikada 5; cihaz kaydı + kayıt nonce'u: 10 dakikada 30. |
| Hesap kilidi | E-posta başına (var olmayan e-postalar dahil — hesap varlığı sızmasın) 5 ücretsiz hata, sonra 1, 2, 4 … en fazla 60 dakika kilit. Başarılı TOTP sıfırlar. Bilinmeyen e-postada da aynı PBKDF2 süresi harcanır. |
| Web oturumu | 32 bayt rastgele jeton, sunucuda yalnızca SHA-256'sı tutulur. Çerez `__Host-fd_session; Path=/; Secure; HttpOnly; SameSite=Strict`. Boşta 30 dk, mutlak 12 saat. Parola adımından sonra 10 dakikalık ön oturum (TOTP bekliyor); TOTP sonrası **yeni jeton** (oturum sabitleme yok). Ön oturumda 5 yanlış kod → oturum silinir. |
| CSRF | Oturumlu her POST formunda oturuma bağlı `csrf` alanı (sabit zamanlı karşılaştırma). Oturumsuz formlar (kayıt, giriş): `__Host-fd_pre` çerezinden HMAC ile türetilen jeton. Eksik/yanlış → `403`. |
| API jetonu | `POST /api/v1/auth/login` (e-posta + parola + TOTP tek istekte) → 15 dakikalık `Bearer` jeton. Web çerezi API'de, API jetonu web'de geçmez. |
| İptal | Teknisyen devre dışı bırakılınca tüm oturum ve jetonları silinir; ayrıca her istek kullanıcıyı ve firmayı depodan yeniden okur (devre dışı / askıda → anında ret). Parola değişince diğer tüm oturumlar kapanır. |

Güvenlik başlıkları (her yanıtta): `Content-Security-Policy: default-src 'none'; style-src 'self'; img-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'` (satır içi betik/stil yok, sayfalarda hiç JavaScript yok), `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `X-Frame-Options: DENY`, `Cross-Origin-Opener-Policy: same-origin`, `Cross-Origin-Resource-Policy: same-origin`, `Cache-Control: no-store`, TLS'te `Strict-Transport-Security: max-age=63072000; includeSubDomains`. Sunucu yalnızca HTTPS dinler (TLS ≥ 1.2).

---

## 3. Roller ve çok kiracılı yetki

- `owner` (kayıt olan kişi): teknisyen oluşturur / devre dışı bırakır, kayıt kodu üretir / iptal eder, cihaz kaldırır.
- `technician`: kendi sertifikasını alır, firmanın cihaz listesini görür.
- **Platform yöneticisi** web'de yoktur: `foxidesk-server admin list-firms | verify-firm | unverify-firm | suspend-firm | activate-firm`.

Her kimlikli istek `apiAuth`/`webAuth` içinden geçer: kullanıcı ve firma depodan taze okunur; kaynak (cihaz, kullanıcı, kod) okunduktan sonra `FirmID` çağıranınkiyle karşılaştırılır, farklıysa **404** (kaynak yokmuş gibi). Sahip-yalnız rotalar teknisyene **403**.

`internal/web/tenant_test.go` (`TestCrossTenantMatrix`) sunucunun kayıtlı **tüm** rotalarını (`Server.Routes()`) A firmasının sahibi/teknisyeni olarak B firmasının kaynaklarına karşı çağırır; matriste olmayan yeni bir rota testi kırar. Sonunda B'nin cihazının, teknisyeninin, kodunun ve oturumunun değişmediği doğrulanır.

---

## 4. API başvurusu

Taban: `https://<sunucu>/api/v1`. İstek gövdesi `Content-Type: application/json`, en fazla 16 KiB, **bilinmeyen alan veya sondaki fazlalık → 400**. Hatalar: `{"error":"<kod>"}`. Base64 = standart, dolgulu (`StdEncoding`). Zamanlar RFC 3339.

| Yöntem ve yol | Kimlik | Açıklama |
|---|---|---|
| `GET /ca` | — | CA sertifikası |
| `POST /auth/login` | — | Jeton al |
| `POST /auth/logout` | Bearer | Jetonu iptal et → `204` |
| `GET /me` | Bearer | Kullanıcı ve firma |
| `GET /tech-cert/nonce` | Bearer | PoP nonce'u |
| `POST /tech-cert` | Bearer | Teknisyen sertifikası |
| `GET /technicians` | Bearer, owner | Firmanın kullanıcıları |
| `GET /devices` | Bearer | Firmanın cihazları |
| `GET /devices/{id}` | Bearer | Tek cihaz (başka firmanınki → 404) |
| `DELETE /devices/{id}` | Bearer, owner | Cihazı kaldır → `204` |
| `GET /devices/enroll/nonce` | — (IP sınırı) | Kayıt nonce'u |
| `POST /devices/enroll` | — (kayıt kodu) | Host'u firmaya bağla |

### `POST /auth/login`
```json
{"email":"ali@ornek.com","password":"…","totp":"123456"}
```
`200` → `{"access_token":"…","token_type":"Bearer","expires_at":"2026-12-01T10:15:00Z"}`.
Hatalar: `401 invalid_credentials` (e-posta, parola veya kod — hangisi olduğu söylenmez), `429 rate_limited` / `429 locked` (+ `Retry-After`), `403 account_disabled`, `403 firm_suspended`, `403 totp_enrollment_required` / `403 password_change_required` (önce web konsolunda tamamlanmalı).

### `GET /me`
```json
{"user":{"id":"us_…","display_name":"Ali Yılmaz","email":"ali@ornek.com","role":"technician","disabled":false,"totp_enabled":true},
 "firm":{"id":"fm_…","name":"X Bilişim Ltd. Şti.","verified":true,"status":"active"}}
```

### `GET /tech-cert/nonce`
`200` → `{"nonce":"<base64 32 bayt>","expires_at":"…"}`. Nonce 5 dakika geçerli, tek kullanımlık, **isteyen kullanıcıya bağlı**. Kullanıcı başına en fazla 5 bekleyen nonce (`429`).

### `POST /tech-cert`
```json
{"spki":"<base64 SubjectPublicKeyInfo DER>","nonce":"<base64>","signature":"<base64 DER ECDSA>"}
```
- `spki`: cihaz anahtarı, **kanonik ECDSA P-256 SPKI DER** (.NET `ExportSubjectPublicKeyInfo`; protocol.md §2.1 ile aynı biçim). En fazla 256 bayt.
- **Sahiplik kanıtı (PoP):** `signature = ECDSA-P256-SHA256-DER( SHA-256( "foxidesk-techcert-v1" ‖ nonce ‖ spki ) )` — ASCII etiket, 32 bayt nonce ve SPKI DER baytları art arda (ayraç yok). .NET: `ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)`.
- Nonce imza denetiminden **önce** tüketilir (bir nonce = bir deneme).

`200` →
```json
{"certificate":"<base64 DER>","certificate_pem":"-----BEGIN CERTIFICATE-----…",
 "ca_certificate":"<base64 DER>","serial":"<hex>",
 "not_before":"…","not_after":"…","firm_verified":false}
```
Hatalar: `400 bad_request` (biçim), `403 bad_nonce` (yok, süresi dolmuş, başka kullanıcının, tekrar), `403 bad_proof` (imza yanlış, P-256 değil, kanonik değil), `401` (jeton geçersiz, kullanıcı devre dışı), `403 firm_suspended`.

### `GET /devices`, `GET /devices/{id}`
```json
{"devices":[{"id":"dv_…","name":"Muhasebe PC","spki_sha256":"<hex>","enrolled_at":"…","last_seen":null}]}
```
`last_seen` şimdilik her zaman `null` (relay bildirimi gelecekte).

### `GET /devices/enroll/nonce`
`200` → `{"nonce":"…","expires_at":"…"}` (kimliksiz; IP başına sınırlı; toplam bekleyen nonce sınırı 20 000 → `503`).

### `POST /devices/enroll`
```json
{"code":"ABCD-EFGH-IJKL-MNOP","spki":"<base64>","nonce":"<base64>","signature":"<base64>","name":"Muhasebe PC"}
```
- `code`: 16 base32 karakter (80 bit); büyük/küçük harf, `-` ve boşluk önemsiz.
- PoP etiketi **`"foxidesk-enroll-v1"`**, gerisi `tech-cert` ile aynı.
- `name` isteğe bağlı (1–64 karakter, kontrol/biçim karakteri yok; boşsa "Cihaz").

`200` → `{"device_id":"dv_…","firm_id":"fm_…","firm_name":"…","firm_verified":false}`.
Hatalar: `403 invalid_code` (bilinmeyen, iptal, süresi dolmuş, tükenmiş veya firma askıda — ayrım yapılmaz), `409 already_enrolled` (bu SPKI zaten bir firmada kayıtlı), `403 bad_nonce`, `403 bad_proof`, `429`.

Kayıt kodu yalnızca SHA-256 özetiyle saklanır; düz kod sahibine bir kez gösterilir. Tek veya N kullanımlık (1–1000), 1–30 gün geçerli; kod tüketimi ve cihaz kaydı tek atomik işlemdir.

### Web konsolu rotaları

`/kayit`, `/giris`, `/giris/2fa`, `/2fa-kurulum`, `/cikis` (POST), `/konsol`, `/parola`, `/teknisyenler` (+ `/{id}/devre-disi`, `/{id}/etkinlestir`), `/kayit-kodlari` (+ `/{id}/iptal`), `/cihazlar` (+ `/{id}/sil`). Tüm durum değiştiren istekler POST + CSRF.

---

## 5. Teknisyen sertifikası profili

| Alan | Değer |
|---|---|
| Sürüm / imza | X.509 v3, `ecdsa-with-SHA256`, veren: CA |
| Seri no | 127 bit rastgele, pozitif |
| Geçerlilik | `NotBefore = verilme − 5 dk` (saat kayması), `NotAfter = verilme + 24 saat`. İptal listesi yok: kısa ömür + devre dışı teknisyen yeni sertifika alamaz |
| Açık anahtar | İstekteki cihaz SPKI'si (P-256), **bayt bayt aynı** |
| Subject | `CN` = teknisyenin görünen adı · `O` = firma unvanı · `OU` = firma no (`fm_…`) · `serialNumber` (2.5.4.5) = teknisyen no (`us_…`) |
| Basic Constraints | `CA:FALSE` |
| Key Usage (kritik) | `digitalSignature` |
| Extended Key Usage | `clientAuth` (1.3.6.1.5.5.7.3.2) yalnızca |
| Certificate Policies | Profil politikası **ve** doğrulama politikalarından tam olarak biri (aşağıda) |
| AKI | CA'nın SKI'si |

**OID'ler.** Kayıt gerektirmeyen UUID yayı (ITU-T X.667): `2.25.2190462923984582157790991326519475900` (= UUID `01a5de29-0a84-4344-9b0b-7fb845afbebc`).

| OID | Anlam |
|---|---|
| `<yay>.1.1` | FoxiDesk teknisyen sertifikası profili v1 (her zaman var) |
| `<yay>.1.2.1` | `firmVerified = true` — firma platform tarafından doğrulanmış |
| `<yay>.1.2.0` | `firmVerified = false` — firma doğrulanmamış |

Özel uzantı yerine politika OID'si seçildi: UUID yayı 64 bitlik sayıya sığmaz; Go'nun `x509.OID` türü politikalar için sınırsız yay destekler. Politika uzantısı kritik değildir; bilmeyen yazılım yok sayar.

**CA sertifikası.** Kendinden imzalı, `CN = FoxiDesk Teknisyen CA, O = FoxiDesk`, ECDSA P-256, 10 yıl, `CA:TRUE, pathlen:0`, Key Usage `keyCertSign`, EKU `clientAuth`. Sertifika süresi dolmaya 1 yıl kala aynı anahtar ve aynı Subject ile yeniden üretilir; eski teknisyen sertifikaları zincirlenmeye devam eder. `GET /api/v1/ca` ve konsol, CA açık anahtar özetini (SHA-256 SPKI) gösterir.

### Host bu sertifikayı nasıl doğrulamalı (entegrasyon görevi için sözleşme)

Referans uygulama: `server/internal/ca/ca.go` → `VerifyTechCert` (testleri `ca_test.go`). C# tarafı birebir aynı adımları uygulamalıdır; herhangi biri başarısızsa sonuç **"Doğrulanmamış kişi"** olur (bağlantı yine onay penceresine düşer, ama rozet gösterilmez).

1. **Gömülü CA.** Host'a CA sertifikası (veya en azından SPKI'si) derleme sırasında gömülür. Sistem sertifika deposu **kullanılmaz**; zincir yalnızca bu CA'ya kurulur, ağdan hiçbir şey indirilmez (çevrimdışı politika — AIA/CRL/OCSP yok; bkz. `TlsPolicy.cs`, S1-4).
2. **Zincir.** Yaprak, gömülü CA'nın anahtarıyla imzalanmış olmalı, ara sertifika yok (yol uzunluğu 0). İmza algoritması ECDSA-SHA256.
3. **Süre.** `NotBefore ≤ şimdi < NotAfter` (host saatiyle).
4. **Kullanım.** EKU `clientAuth` içermeli; Key Usage `digitalSignature`; `CA:FALSE`.
5. **Anahtar bağı.** Yaprağın `SubjectPublicKeyInfo` DER baytları, iç TLS el sıkışmasında viewer'ın **gerçekten kullandığı** istemci sertifikasının SPKI DER baytlarına **tam eşit** olmalı (sabit zamanlı karşılaştırma gerekmez, ikisi de açık). Bu adım B-1'in çözümüdür: kötü niyetli relay kendi anahtarıyla bu teknisyen sertifikasını sunamaz, çünkü CA'dan kendi anahtarına sertifika alamaz.
6. **Kanonik P-256.** SPKI tam P-256 olmalı (`Spki.cs` kuralı).
7. **Politikalar.** `<yay>.1.1` bulunmalı; `<yay>.1.2.1` ve `<yay>.1.2.0`'dan **tam olarak biri** bulunmalı (ikisi de / hiçbiri → ret).
8. **Alanlar.** `CN`, tek bir `O`, tek bir `OU` ve `serialNumber` boş olmamalı. Gösterim: `✔ <O> (doğrulanmış firma) — <CN>` veya doğrulanmamışsa `<O> (doğrulanmamış firma) — <CN>` + uyarı. Metinler kullanıcı girdisidir: denetim logunda ve arayüzde kaçışlanarak gösterilir (sunucu kontrol ve biçim karakterlerini — bidi dahil — zaten reddeder).

Sertifikanın viewer'dan host'a nasıl taşınacağı (iç TLS'te zincir olarak mı, yoksa ayrı bir mesajla mı) entegrasyon görevinin protokol kararıdır (`docs/protocol.md` güncellenecek); yukarıdaki doğrulama her iki durumda da aynıdır.

---

## 6. Tehdit notları

| Tehdit | Önlem / kalan risk |
|---|---|
| **CA anahtarının çalınması** (Kural 8) | Dosya 0600, açılışta izin denetimi, systemd sertleştirmesi (`DynamicUser`, `ProtectSystem=strict`, seccomp). **Kalan risk yüksek:** anahtar sunucu diskinde ve şifresiz. Sonraki adım: parola ile şifreli anahtar veya ayrı imzalama servisi/HSM (YOL-HARITASI 6.2). Sızıntıda: yeni CA + tüm host'lara güncelleme. |
| `state.json` sızıntısı | PBKDF2 hash'leri (600k), **TOTP anahtarları düz metin** (TOTP'nin doğası gereği sunucu anahtarı bilmek zorunda), kayıt kodları yalnızca özet. Dosya 0600. Sonraki adım: TOTP anahtarlarını ayrı bir anahtarla şifrelemek. |
| Parola tahmini / doldurma | IP + hesap sınırı, artan kilit, zorunlu TOTP. Kilit, bir saldırganın teknisyeni en fazla 60 dk dışarıda tutmasına izin verir (tasarım gereği). |
| TOTP tekrar oynatma | Son adım kaydı, atomik güncelleme; test `TestWrongAndReplayedTOTP`. |
| Oturum çalma / sabitleme | `HttpOnly`, `Secure`, `SameSite=Strict`, `__Host-` öneki, giriş ve 2FA sonrası yeni jeton, CSP ile betik yok. |
| CSRF | Form jetonu + `SameSite=Strict`; API yalnızca `application/json` + Bearer. Test `TestCSRFRequired`. |
| Çok kiracılı veri sızıntısı | Her istek firma denetimi; `TestCrossTenantMatrix` tüm rotaları kapsar. |
| Hesap varlığı sızıntısı | Giriş: aynı hata ve süre, bilinmeyen e-postada da kilit. **Kalan:** kayıt sayfası "bu e-posta kullanılamıyor" der (e-posta doğrulaması gelince düzeltilecek). |
| Sahte/eski nonce ile sertifika | Nonce tek kullanımlık, kullanıcıya bağlı, 5 dk; PoP etiketi işlem türünü ayırır (`techcert` ≠ `enroll`). |
| Onay penceresinde ad aldatmacası | Adlarda kontrol ve Unicode biçim karakterleri (bidi geçersiz kılma vb.) reddedilir. **Kalan:** benzer görünen harfler (homoglif) — "doğrulanmış firma" rozeti ancak elle doğrulanan firmada çıkar. |
| Log sızıntısı | Yalnızca meta veri (olay, kullanıcı/firma no, IP, durum). Parola, jeton, TOTP anahtarı/kodu, kayıt kodu, e-posta loglanmaz; test `TestLogsContainNoSecrets`. |
| DoS | Gövde 16 KiB, başlık 16 KiB, zaman aşımları, oturum/nonce/sınırlayıcı tavanları (dolunca kapalı başarısız). PBKDF2 CPU maliyeti IP sınırıyla sınırlı. |
| Ters vekil arkasında yanlış IP | `X-Forwarded-For` kullanılmaz; sunucu doğrudan yayınlanmalı. |

---

## 7. Kalan işler

1. **İstemci entegrasyonu** (ayrı görev): viewer giriş ekranı + `tech-cert` alma/yenileme (24 saatten önce), sertifikayı iç TLS'te sunma; host'ta §5 doğrulaması, onay penceresinde rozet; MSI `ENROLL=` ile cihaz kaydı. `docs/protocol.md` güncellemesi.
2. **Relay yetkilendirmesi:** viewer `connect` mesajında teknisyen sertifikası + PoP; relay aynı CA açık anahtarıyla doğrular (hesap veritabanına bağlanmadan). Host isterse anonim bağlantıya izin verir.
3. **Cihaz çevrimiçi durumu:** relay → sunucu "ID + zaman" bildirimi; `last_seen` doldurulur.
4. **SQLite** (ADR-008 + onay), günlük şifreli yedek.
5. **E-posta** (doğrulama, parola sıfırlama; Türkiye'de sağlayıcı — KVKK). Şimdilik parola sıfırlama yok: sahip teknisyeni devre dışı bırakıp yenisini oluşturur; sahibin parolası/TOTP'si kaybolursa platform yöneticisi elle müdahale eder.
6. TOTP sıfırlama ve kurtarma kodları; sahip devri; firma başına ikinci sahip.
7. CA anahtarının şifrelenmesi / ayrı imzalama servisi; TOTP anahtarlarının şifrelenmesi.
8. Firma doğrulama için vergi levhası yükleme akışı (şimdilik elle, e-posta ile).
9. OWASP ASVS L2 tam kontrol listesi (`docs/security-checklist.md`'ye eklenecek).
