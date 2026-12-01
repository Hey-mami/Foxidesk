# FoxiDesk kontrol düzlemi (`foxidesk-server`)

Firma ve teknisyen hesapları, zorunlu iki adımlı doğrulama (TOTP), cihaz kaydı ve **teknisyen sertifikası** imzalama (tehdit modeli B-1'in temeli). Web konsolu Türkçedir; masaüstü uygulaması JSON API'yi kullanır.

Yalnızca Go standart kütüphanesi kullanılır (ADR-006). Ayrıntılı tasarım, API ve sertifika profili: [`docs/control-plane.md`](../docs/control-plane.md).

## Çalıştırma (geliştirme)

```bash
cd server
go run . -addr :9443 -state ./state
```

Tarayıcıda `https://localhost:9443` açın. Sertifika kendinden imzalıdır; tarayıcı uyarısını geliştirme için kabul edin.

Açılışta iki değer yazılır:

```
Dev TLS certificate (self-signed). SPKI SHA-256 pin: 92ce…de87
Technician CA SPKI SHA-256: 1c5d…a1c0
```

| Bayrak | Varsayılan | Açıklama |
|---|---|---|
| `-addr` | `:9443` | Dinlenecek adres (üretimde `:443`) |
| `-state` | `./state` | CA anahtarı, `state.json`, geliştirme TLS anahtarı |
| `-tls-cert`, `-tls-key` | boş | Gerçek sertifika (PEM). İkisi birlikte verilir. Boşsa kendinden imzalı geliştirme sertifikası üretilir |
| `-log-level` | `info` | `debug`, `info`, `warn`, `error` |

`state/` içinde oluşan dosyalar:

| Dosya | İçerik | İzin |
|---|---|---|
| `ca-key.pem` | **Teknisyen CA özel anahtarı** — en değerli sır | 0600 (grup/diğerleri okuyabiliyorsa sunucu açılmaz) |
| `ca-cert.pem` | CA sertifikası (host uygulamasına gömülecek) | 0644 |
| `state.json` | Firmalar, kullanıcılar (parola hash'i, TOTP anahtarı), kayıt kodu hash'leri, cihazlar | 0600 |
| `tls-key.pem`, `tls-cert.pem` | Yalnızca `-tls-cert` verilmezse | 0600 / 0644 |

**Bu klasörü şifreli yedekleyin, asla repoya koymayın.** CA anahtarı kaybolursa tüm host'lardaki gömülü CA değişmek zorunda kalır; çalınırsa saldırgan "doğrulanmış firma" sertifikası üretebilir.

## İlk kullanım

1. `https://localhost:9443/kayit` → firma unvanı, adınız, e-posta, parola (en az 12 karakter).
2. Giriş yapın. İlk girişte telefonunuzdaki doğrulayıcı uygulamaya (Google Authenticator, Microsoft Authenticator, Aegis…) ekranda yazan **anahtarı elle** ekleyin ve 6 haneli kodu girin.
3. **Teknisyenler** sayfasında teknisyen oluşturun. Ekranda bir kez görünen geçici parolayı teknisyene güvenli yoldan iletin. Teknisyen ilk girişte TOTP kurar ve parolasını değiştirir.
4. **Kayıt kodları** sayfasında müşteri bilgisayarları için kod üretin (`XXXX-XXXX-XXXX-XXXX`).

## Platform yöneticisi (yalnızca komut satırı)

Web'de süper kullanıcı yoktur. Firma doğrulama ve askıya alma sunucuda komutla yapılır (sunucu çalışırken de güvenlidir):

```bash
foxidesk-server admin list-firms     -state ./state
foxidesk-server admin verify-firm    -state ./state fm_3f14abd97da6e07402c0a928c9a29715
foxidesk-server admin unverify-firm  -state ./state fm_...
foxidesk-server admin suspend-firm   -state ./state fm_...
foxidesk-server admin activate-firm  -state ./state fm_...
```

Doğrulamadan önce vergi levhasını elle kontrol edin. Askıya alınan firmanın kullanıcıları bir sonraki istekte dışarıda kalır.

Komut, sunucuyla **aynı kullanıcıyla** çalışıyorsa sunucu açıkken kullanılabilir (yazmalar kilit dosyasıyla sıraya girer, sunucu değişikliği hemen görür). systemd (`DynamicUser`) altında komut root olarak çalışacağı için yazdığı `state.json` root'a ait olur ve çalışan servis onu okuyamaz. Bu yüzden önce durdurun:

```bash
sudo systemctl stop foxidesk-server
sudo /usr/local/bin/foxidesk-server admin verify-firm -state /var/lib/private/foxidesk-server fm_...
sudo systemctl start foxidesk-server   # systemd dosya sahipliğini servise geri verir
```

## Test

```bash
cd server
go vet ./... && go test -race ./...
go test -run '^$' -fuzz '^FuzzParseEnrollRequest$' -fuzztime 1m ./internal/web
```

## Sunucuya kurulum (systemd)

```bash
cd server
CGO_ENABLED=0 go build -trimpath -o foxidesk-server .
sudo install -m 0755 foxidesk-server /usr/local/bin/
sudo install -m 0644 deploy/foxidesk-server.service /etc/systemd/system/
sudo systemctl daemon-reload
# Gerçek sertifikayı durum klasörüne kopyalayın (anahtar 0600):
sudo install -d -m 0700 /var/lib/private/foxidesk-server/tls
sudo install -m 0600 fullchain.pem privkey.pem /var/lib/private/foxidesk-server/tls/
sudo systemctl enable --now foxidesk-server
sudo journalctl -u foxidesk-server | grep "Technician CA"
```

Sertifika yenilendiğinde (ör. certbot) dosyaları tekrar kopyalayıp `sudo systemctl restart foxidesk-server` çalıştırın.

Sunucu ters vekil (reverse proxy) arkasına **konmamalıdır**: hız sınırları TCP eş adresine göre çalışır, `X-Forwarded-For` kullanılmaz.

## Kod düzeni

| Klasör | İçerik |
|---|---|
| `main.go` | Bayraklar, `admin` komutları, TLS, düzgün kapanış |
| `internal/web` | HTTP: JSON API + Türkçe web konsolu, oturum/CSRF, güvenlik başlıkları, çok kiracılı yetki testleri |
| `internal/auth` | PBKDF2 parola, TOTP (RFC 6238), hız sınırı ve hesap kilidi, oturum deposu |
| `internal/ca` | Teknisyen CA'sı, sertifika profili, PoP doğrulama, host için referans doğrulama |
| `internal/store` | Depolama arayüzü + JSON dosyası (atomik yazma, süreçler arası kilit) |
| `internal/keyfile`, `internal/devtls` | Anahtar dosyaları (0600 denetimi), geliştirme TLS sertifikası |
| `internal/brand` | Ürün adı (`brand/brand.json` ile testte karşılaştırılır) |
