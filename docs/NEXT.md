# Nerede kaldık?

**Dal:** `faz/2-uygulama` — Sprint 1 bitti. `main`'e henüz birleştirilmedi (v0.1.0 kullanıcı VM testinden sonra).

## Durum
- Relay (Go), Core, Windows katmanı ve WinForms arayüzü tamam; tüm CI işleri (Linux + Windows) yeşil.
- Her push'ta indirilebilir `FoxiDesk-win-x64` (tek exe) ve `foxidesk-relay` üretiliyor (Actions → çalıştırma → Artifacts).
- Güvenlik: `docs/threat-model.md`, `docs/security-checklist.md` (tek açık ❌: B-1, ürün sahibi kararıyla v0.1'de kabul).

## Yeni WPF arayüzü (S3-11, dal `faz/ci-s3-11`)
- Ürün sahibinin ilk denemesi için birincil exe: Artifacts → **FoxiDesk-Desktop-win-x64** → `FoxiDesk.exe` (adımlar `docs/HIZLI-TEST.md`; WinForms `FoxiDesk-win-x64` yedek).
- Görsel öz denetim: `FoxiDesk.exe --layout-report <klasör>`; CI günlüğünde "Düzen raporu ve PNG özeti". Son koşuda kırpma/taşma/karşıtlık bulgusu yok
  (yalnızca bilgi: sheet arkasındaki pasif içerik karşıtlığı, birkaç belirteç dışı boyut).
- Gerçek makinede bakılacaklar: Mica (CI'da çizilemez), bant alt köşeleri (pencere bölgesi), ikinci kopyanın öne gelmesi, çıkışta tepsi simgesinin kalkması.

## Yerel ağ modu (faz/ci-lan)
- Relay olmadan aynı Wi-Fi'da test: `docs/HIZLI-TEST.md`. Ürün sahibinin ilk testi bekleniyor.
- Bilinen: ID ~30 bit (öğütülebilir, güvenlik kodu korur); misafir Wi-Fi / Ortak ağ profili keşfi engeller → IP ile bağlan.

## Kararsız testler (S3-10, dal `faz/ci-s3-10`)
- Düzeltildi; yük altında yeniden denemek için: `yes > /dev/null &` ×4, ardından ilgili testi `dotnet test app/FoxiDesk.Tests --filter ...` ile döngüde çalıştırın.
- Kural: testlerde sabit `Task.Delay` yerine `Wait.UntilAsync` + gözlenebilir durum (sayaç, olay); zaman aşımı yalnızca takılma yakalar.

## Sıradaki adımlar
1. **Kullanıcı (S2-1):** `docs/KURULUM.md` ile kurulum, ardından `app/FoxiDesk.App/TESTING.md` adımları iki VM'de.
2. Bulunan hatalar → Windows geliştirici (S2-2).
3. `main`'e birleştirme + `v0.1.0` etiketi (S2-3).

## Bilinen sınırlamalar
- Yönetici pencerelerine girdi ve Ctrl+Alt+Del → Faz 5 (servis modu).
- Win / Alt+Tab viewer makinesinde kalır.
- B-1: ilk bağlantıda ele geçirilmiş relay'e karşı 6 haneli kod yetersiz → müşteriye çıkmadan önce Faz 6.
- Exe imzasız (SmartScreen uyarısı) → Faz 8.
