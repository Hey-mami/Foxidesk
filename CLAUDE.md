# CLAUDE.md — FoxiDesk çalışma kuralları

Önce oku: `PLAN.md` (ne/neden), `docs/YOL-HARITASI.md` (nasıl), `docs/protocol.md` (sözleşme), `docs/core-api.md` (C# genel API).

## Kesin kurallar
- `PLAN.md` Bölüm 5 (Güvenlik kuralları) pazarlık konusu değildir. Aykırı istek → uyar, yapma.
- Kendi kripto algoritmamızı/protokolümüzü yazmıyoruz: kanal şifrelemesi TLS (ADR-001).
- Relay içerik görmez ve loglamaz; yalnızca meta veri.
- Ürün adı yalnızca `brand/brand.json`'da. Kodda `Brand.ProductName` kullan.
- Sırlar (anahtar, sertifika, şifre) repoya girmez.
- Yeni bağımlılık = önce ADR + kullanıcı onayı (ADR-006). Go tarafı yalnızca standart kütüphane.
- Başkasının kodu kopyalanmaz (özellikle RustDesk/AGPL).

## Çalışma şekli
- Her faz ayrı branch (`faz/N-ad`); test edilince `main`'e birleştirilir.
- Kullanıcı yeni başlıyor: açıklamalar kısa ve basit, komutlar kopyala-yapıştır hazır.
- Belirsizlikte tahmin yürütme, sor.
- Faz sonunda: güvenlik özeti, test adımları, `CHANGELOG.md` ve `docs/NEXT.md` güncellemesi.

## Komutlar
```bash
# Go relay (Go 1.26; yoksa GOTOOLCHAIN=go1.26.0 otomatik indirir)
cd relay && go vet ./... && go test -race ./...
# .NET (Linux'ta da derlenir; Windows projeleri yalnızca Windows'ta çalışır)
dotnet build FoxiDesk.sln
dotnet test app/FoxiDesk.Tests
```

## Kod düzeni
- `app/FoxiDesk.Core` (net10.0): platformdan bağımsız — protokol, kimlik, iç TLS, oturumlar. Linux'ta test edilir.
- `app/FoxiDesk.Windows` (net10.0-windows): DXGI/GDI yakalama, SendInput, pano, CNG kimlik, JPEG.
- `app/FoxiDesk.Desktop` (net10.0-windows): WPF arayüzü (tek arayüz; eski WinForms `FoxiDesk.App` kaldırıldı).
- `app/FoxiDesk.Service` (net10.0-windows): katılımsız erişim servisi.
- Nullable açık, uyarılar hata sayılır.
