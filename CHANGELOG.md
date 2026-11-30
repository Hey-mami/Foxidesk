# Değişiklik günlüğü

## [Yayınlanmadı]
### Eklendi
- Faz 0: repo iskeleti, protokol sözleşmesi, ADR 001–006, CI.
- Faz 1: Go relay sunucusu (host kaydı + imza kanıtı, kalıcı ID, eşleştirme, bayt aktarımı, hız sınırları, systemd birimi, testler ve fuzz).
- Go relay ↔ C# entegrasyon testi.
- FoxiDesk.Core: cihaz kimliği, güvenlik kodu, relay istemcisi (SPKI pin), iç TLS (TOFU), çerçeveleme/mesajlar, karo farkı + geri basınç, HostAgent/ViewerSession, bilinen cihazlar ve denetim logu; birim + uçtan uca testler (sahte relay).
- Faz 2–4 (Windows/arayüz): CNG cihaz kimliği, DXGI + GDI ekran yakalama, JPEG kodlayıcı, SendInput girdisi, pano senkronu; WinForms ana pencere, onay penceresi, her zaman görünen oturum bandı, viewer penceresi (fiziksel/metin klavye, AltGr, çoklu monitör), ayarlar, elle test listesi (`app/FoxiDesk.App/TESTING.md`).
- S1-1 (CI): `main` ve `faz/**` dallarında + PR'larda Go (vet, race testleri, govulncheck, fuzz duman testi), .NET Linux (kilitli restore, test, NuGet zafiyet taraması) ve Windows (çözümdeki tüm testler) işleri; push'ta indirilebilir `FoxiDesk-win-x64` (tek dosya exe) ve `foxidesk-relay` (linux/windows amd64) artifact'leri, `SHA256SUMS.txt` ile (14 gün). Eylemler commit SHA'sına sabit; Dependabot (actions, nuget, gomod) haftalık.
