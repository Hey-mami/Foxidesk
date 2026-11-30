# Değişiklik günlüğü

## [Yayınlanmadı]
### Eklendi
- Faz 0: repo iskeleti, protokol sözleşmesi, ADR 001–006, CI.
- Faz 1: Go relay sunucusu (host kaydı + imza kanıtı, kalıcı ID, eşleştirme, bayt aktarımı, hız sınırları, systemd birimi, testler ve fuzz).
- Go relay ↔ C# entegrasyon testi.
- FoxiDesk.Core: cihaz kimliği, güvenlik kodu, relay istemcisi (SPKI pin), iç TLS (TOFU), çerçeveleme/mesajlar, karo farkı + geri basınç, HostAgent/ViewerSession, bilinen cihazlar ve denetim logu; birim + uçtan uca testler (sahte relay).
- Faz 2–4 (Windows/arayüz): CNG cihaz kimliği, DXGI + GDI ekran yakalama, JPEG kodlayıcı, SendInput girdisi, pano senkronu; WinForms ana pencere, onay penceresi, her zaman görünen oturum bandı, viewer penceresi (fiziksel/metin klavye, AltGr, çoklu monitör), ayarlar, elle test listesi (`app/FoxiDesk.App/TESTING.md`).
- S1-1 (CI): `main` ve `faz/**` dallarında + PR'larda Go (vet, race testleri, govulncheck, fuzz duman testi), .NET Linux (kilitli restore, test, NuGet zafiyet taraması) ve Windows (çözümdeki tüm testler) işleri; push'ta indirilebilir `FoxiDesk-win-x64` (tek dosya exe) ve `foxidesk-relay` (linux/windows amd64) artifact'leri, `SHA256SUMS.txt` ile (14 gün). Eylemler commit SHA'sına sabit; Dependabot (actions, nuget, gomod) haftalık.
### Güvenlik (S1-4)
- Tehdit modeli (STRIDE) ve güvenlik kontrol listesi: `docs/threat-model.md`, `docs/security-checklist.md`.
- Düzeltildi: iç ve dış TLS'te karşı tarafın sertifikasındaki AIA adresi indiriliyordu (ID'yi bilen herkes onaysız olarak host'a ağ isteği yaptırabiliyordu) → çevrimdışı zincir politikası; yalnızca tam ECDSA P-256 eğrisi kabul; el sıkışması sonrası sertifika yeniden doğrulaması; TLS renegotiation/resumption kapalı; viewer'da JPEG boyut bombası denetimi; ad temizleme sertleştirmesi; relay'de yeni ID oluşturma hız sınırları ve toplam bağlantı tavanı. Açık: güvenlik kodunun ilk bağlantıda kötü niyetli relay'e karşı zayıflığı (B-1), viewer panosunun otomatik paylaşımı (W-1).
