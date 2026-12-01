# Nerede kaldık?

**Dal:** `faz/2-uygulama` — Sprint 1 bitti. `main`'e henüz birleştirilmedi (v0.1.0 kullanıcı VM testinden sonra).

## Durum
- Relay (Go), Core, Windows katmanı ve WinForms arayüzü tamam; tüm CI işleri (Linux + Windows) yeşil.
- Her push'ta indirilebilir `FoxiDesk-win-x64` (tek exe) ve `foxidesk-relay` üretiliyor (Actions → çalıştırma → Artifacts).
- Güvenlik: `docs/threat-model.md`, `docs/security-checklist.md` (tek açık ❌: B-1, ürün sahibi kararıyla v0.1'de kabul).

## Yerel ağ modu (faz/ci-lan)
- Relay olmadan aynı Wi-Fi'da test: `docs/HIZLI-TEST.md`. Ürün sahibinin ilk testi bekleniyor.
- Bilinen: ID ~30 bit (öğütülebilir, güvenlik kodu korur); misafir Wi-Fi / Ortak ağ profili keşfi engeller → IP ile bağlan.

## Sıradaki adımlar
1. **Kullanıcı (S2-1):** `docs/KURULUM.md` ile kurulum, ardından `app/FoxiDesk.App/TESTING.md` adımları iki VM'de.
2. Bulunan hatalar → Windows geliştirici (S2-2).
3. `main`'e birleştirme + `v0.1.0` etiketi (S2-3).

## Bilinen sınırlamalar
- Yönetici pencerelerine girdi ve Ctrl+Alt+Del → Faz 5 (servis modu).
- Win / Alt+Tab viewer makinesinde kalır.
- B-1: ilk bağlantıda ele geçirilmiş relay'e karşı 6 haneli kod yetersiz → müşteriye çıkmadan önce Faz 6.
- Exe imzasız (SmartScreen uyarısı) → Faz 8.
