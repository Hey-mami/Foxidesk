# Nerede kaldık?

**Dal:** `faz/2-uygulama` (Faz 1 relay + Core + Windows/arayüz). `main`'e henüz birleştirilmedi.

## Durum
- Faz 0 ✅ · Faz 1 (relay) ✅ testler + 5 dk fuzz temiz
- Core ✅ 61 birim/uçtan uca test (Linux)
- **Gerçek Go relay + C# host/viewer entegrasyon testi ✅** (`GoRelayIntegrationTests`)
- Windows katmanı + WinForms arayüzü: **derleniyor, Windows'ta henüz çalıştırılmadı.**

## Sıradaki 3 adım
1. Kullanıcı iki Windows VM'de `app/FoxiDesk.App/TESTING.md` adımlarını uygular (önce riskli noktalar: DXGI yakalama, AltGr, sol monitör koordinatları, pano, CNG anahtar + SslStream, bant).
2. Bulunan hatalar düzeltilir → Faz 2–4 kapanır → `main`'e birleştirilir, `v0.1.0` etiketi.
3. Windows CI'da iç TLS + CNG kimlik testi eklenir; govulncheck CI'da çalıştırılır (bu ortamda vuln.go.dev engelli).

## Bilinen eksikler
- Yönetici olarak çalışan pencerelere girdi gitmez (Faz 5'te çözülecek).
- Win / Alt+Tab viewer makinesinde kalır (düşük seviye kanca yok).
- Denetim logu dosya izinleri kurulum paketinde (Faz 8) ayarlanacak.
- **Güvenlik (S1-4):** açık bulgular `docs/threat-model.md` §5'te. En önemlisi **B-1**: 6 haneli güvenlik kodu, ilk bağlantıda kötü niyetli relay'e karşı yetersiz (protokol kararı gerekiyor). Viewer panosu otomatik paylaşılıyor (W-1, Windows geliştiricisi).
