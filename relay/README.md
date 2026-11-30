# FoxiDesk relay

Relay, viewer ile host'u eşleştirir ve aradaki baytları kopyalar. İçerik uçtan uca şifrelidir (iç TLS); relay yalnızca meta veri görür ve loglar (IP, ID, oturum no, bayt sayısı, süre). Sözleşme: `docs/protocol.md` §2.

Yalnızca Go standart kütüphanesi kullanılır.

## Çalıştırma (geliştirme)

```bash
cd relay
go run . -addr :8443 -state ./state
```

Bayraklar:

| Bayrak | Varsayılan | Açıklama |
|---|---|---|
| `-addr` | `:8443` | Dinlenecek adres (üretimde `:443`) |
| `-state` | `./state` | Anahtar, sertifika ve `ids.json` klasörü |
| `-log-level` | `info` | `debug`, `info`, `warn`, `error` |

İlk çalıştırmada `state/` içinde `relay-key.pem` (izin 0600), `relay-cert.pem` ve sonra `ids.json` oluşur. **Bu klasörü yedekleyin, repoya koymayın.** Anahtar kaybolursa pin değişir ve tüm istemcilerin güncellenmesi gerekir.

## Pin'i öğrenme

Relay açılışta pin'i yazar:

```
Relay SPKI SHA-256 pin: 32f7ff1c...b051c8
```

Bu 64 karakterlik değer uygulamanın relay ayarına girilir. Çalışan bir relay'den de alınabilir:

```bash
echo | openssl s_client -connect RELAY_ADRESI:443 2>/dev/null \
  | openssl x509 -pubkey -noout | openssl pkey -pubin -outform DER | sha256sum
```

Sertifika süresi dolmaya yaklaşınca aynı anahtarla yenilenir; pin değişmez.

## Test

```bash
cd relay
go vet ./... && go test -race ./...
go test -run='^$' -fuzz=FuzzHandshakeLine -fuzztime=5m ./internal/proto/
```

## Sunucuya kurulum (systemd)

```bash
cd relay
CGO_ENABLED=0 go build -trimpath -o foxidesk-relay .
sudo install -m 0755 foxidesk-relay /usr/local/bin/
sudo install -m 0644 deploy/foxidesk-relay.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now foxidesk-relay
sudo journalctl -u foxidesk-relay | grep "pin:"
```

Durum klasörü: `/var/lib/foxidesk-relay` (systemd `StateDirectory`; `DynamicUser` ile gerçek yol `/var/lib/private/foxidesk-relay`).
Güvenlik yamaları için Go'nun en son 1.26.x sürümüyle derleyin.

## Kod düzeni

| Klasör | İçerik |
|---|---|
| `main.go` | Bayraklar, log, sinyal ile düzgün kapanış |
| `internal/proto` | Satır okuma (en fazla 4096 bayt), JSON mesajları, doğrulama, fuzz testi |
| `internal/server` | TLS dinleyici, host kaydı, eşleştirme, bayt aktarımı, sınırlar |
| `internal/idstore` | `ids.json` (ID → anahtar hash'i), atomik yazma |
| `internal/ratelimit` | Token bucket ve eşzamanlı bağlantı sayacı |
| `internal/certs` | Kendinden imzalı sertifika, SPKI pin |
