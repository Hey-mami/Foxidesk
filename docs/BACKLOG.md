# Backlog

Durumlar: `bekliyor` · `atandı` · `incelemede` · `geri gönderildi` · `bitti` · `kullanıcıda` (Windows'ta elle test bekliyor)

Çalışma dalı: `faz/2-uygulama` (v0.1 hedefi). Kabul edilen işler bu dala birleştirilir.

## Sprint 1 — "v0.1'e güvenle hazır"
Amaç: Kullanıcı Windows VM'lerinde test etmeden önce, otomatik olarak yakalanabilecek her hatayı yakalamak. Kullanıcının hiçbir şey derlemesine gerek kalmadan exe'yi indirebilmesini sağlamak.

| ID | Rol | Görev | Kabul kriteri | Bağımlılık | Durum |
|---|---|---|---|---|---|
| S1-1 | DevOps | CI'ı `faz/**` dallarında da çalıştır. Windows runner'da derleme + test. Sürüm derlemeleri: tek dosya `FoxiDesk.App.exe` (win-x64, self-contained) ve relay ikilileri (linux-amd64, windows-amd64) **CI artifact** olarak yayınlansın. govulncheck CI'da çalışsın. | GitHub'da tüm işler yeşil, artifact'ler indirilebilir | — | bitti (CI ilk koşu bekleniyor) |
| S1-2 | QA | `FoxiDesk.Windows.Tests` (net10.0-windows) projesi, yalnızca Windows CI'da çalışır: CNG kimlik + **SChannel üzerinde iç TLS** (gerçek Go relay ile host+viewer), GdiJpegEncoder gidiş-dönüş, `INPUT` struct boyutları, pano gidiş-dönüş, DXGI/GDI yakalama duman testi (runner'da masaüstü yoksa anlamlı mesajla atlansın) | Windows CI'da testler gerçekten çalışıyor ve geçiyor | S1-1 | atandı |
| S1-3 | Kod inceleyici → Windows geliştirici | `FoxiDesk.Windows` + `FoxiDesk.App` derin incelemesi (Microsoft dokümanlarıyla karşılaştırma: DXGI, SendInput, AltGr, pano, CNG, WinForms thread kuralları). Bulgular önem sırasıyla yazılır, sonra Windows geliştirici doğrulananları düzeltir. | Bulgu listesi + düzeltmeler, derleme yeşil | — | inceleme bitti: 0 kritik, 3 major, 12 minor → Windows geliştiriciye atandı |
| S1-4 | Güvenlik | `docs/threat-model.md` (STRIDE) ve `docs/security-checklist.md` tamamlanır. Core + relay + App, PLAN §5 kurallarına göre denetlenir. Bulunan açıklar düzeltilir veya kayda geçer. | Her kural için "nasıl doğrulandı" satırı; kritik bulgu kalmadı | — | atandı |
| S1-5 | Dokümantasyon/UX | `docs/KURULUM.md`: CI artifact'lerinden indirip çalıştırma (SDK kurmadan), relay'i evde başlatma, port yönlendirme, pin. Arayüz metinlerinin Türkçe/tutarlılık incelemesi. | Yeni başlayan biri yalnızca bu dosyayla test ortamını kurabiliyor | S1-1 | bekliyor |

## Sprint 2 — v0.1 sürümü (kullanıcı testlerine göre)
| ID | Rol | Görev | Durum |
|---|---|---|---|
| S2-1 | Kullanıcı | `TESTING.md` adımlarını iki VM'de uygular, hataları bildirir | bekliyor |
| S2-2 | Windows geliştirici | Kullanıcı bulgularının düzeltilmesi | bekliyor |
| S2-3 | PM | `main`'e birleştirme, `v0.1.0` etiketi, sürüm notları | bekliyor |

## Sonraki fazlar (PLAN.md)
Faz 5 servis modu · Faz 6 kontrol düzlemi · Faz 7 H.264 · Faz 8 dağıtım/imzalama · Faz 9 şirket/hukuk · Faz 10 beta
