# Değişiklik günlüğü

## [Yayınlanmadı]
### Eklendi
- Faz 0: repo iskeleti, protokol sözleşmesi, ADR 001–006, CI.
- Faz 1: Go relay sunucusu (host kaydı + imza kanıtı, kalıcı ID, eşleştirme, bayt aktarımı, hız sınırları, systemd birimi, testler ve fuzz).
- Go relay ↔ C# entegrasyon testi.
- FoxiDesk.Core: cihaz kimliği, güvenlik kodu, relay istemcisi (SPKI pin), iç TLS (TOFU), çerçeveleme/mesajlar, karo farkı + geri basınç, HostAgent/ViewerSession, bilinen cihazlar ve denetim logu; birim + uçtan uca testler (sahte relay).
- Faz 2–4 (Windows/arayüz): CNG cihaz kimliği, DXGI + GDI ekran yakalama, JPEG kodlayıcı, SendInput girdisi, pano senkronu; WinForms ana pencere, onay penceresi, her zaman görünen oturum bandı, viewer penceresi (fiziksel/metin klavye, AltGr, çoklu monitör), ayarlar, elle test listesi (`app/FoxiDesk.App/TESTING.md`).
- S1-1 (CI): `main` ve `faz/**` dallarında + PR'larda Go (vet, race testleri, govulncheck, fuzz duman testi), .NET Linux (kilitli restore, test, NuGet zafiyet taraması) ve Windows (çözümdeki tüm testler) işleri; push'ta indirilebilir `FoxiDesk-win-x64` (tek dosya exe) ve `foxidesk-relay` (linux/windows amd64) artifact'leri, `SHA256SUMS.txt` ile (14 gün). Eylemler commit SHA'sına sabit; Dependabot (actions, nuget, gomod) haftalık.
- S1-5: `docs/KURULUM.md` — derlemeden (CI artifact'leriyle) iki Windows VM'de test ortamı kurulumu: indirme ve SHA-256 doğrulama, relay'i evde başlatma, güvenlik duvarı, pin, ilk bağlantı, internet üzerinden test, sorun giderme tablosu, temizlik.
- S3-3 (Faz 8 güncelleme altyapısı): `tools/foxidesk-sign` (Go, yalnızca stdlib; ECDSA P-256 keygen/sign/verify/hash, anahtar git ağacına yazılmaz, 0600 zorunlu), Core `FoxiDesk.Core.Update` (imzalı manifest doğrulama, gömülü anahtar listesi + keyId döndürme, https ve boyut sınırları, SemVer, geri dönüş ve tekrar oynatma koruması, `minVersion` zorunlu işareti, boyut sınırlı + SHA-256 doğrulamalı indirme), App'te 24 saatte bir denetim ve "Yeni sürüm mevcut" şeridi (kurulum yok), CI'da araç testleri, `docs/release.md` (çevrimdışı anahtar, yayın, döndürme, sızıntı müdahalesi).
### Güvenlik (S1-4)
- Tehdit modeli (STRIDE) ve güvenlik kontrol listesi: `docs/threat-model.md`, `docs/security-checklist.md`.
- Düzeltildi: iç ve dış TLS'te karşı tarafın sertifikasındaki AIA adresi indiriliyordu (ID'yi bilen herkes onaysız olarak host'a ağ isteği yaptırabiliyordu) → çevrimdışı zincir politikası; yalnızca tam ECDSA P-256 eğrisi kabul; el sıkışması sonrası sertifika yeniden doğrulaması; TLS renegotiation/resumption kapalı; viewer'da JPEG boyut bombası denetimi; ad temizleme sertleştirmesi; relay'de yeni ID oluşturma hız sınırları ve toplam bağlantı tavanı. Açık: güvenlik kodunun ilk bağlantıda kötü niyetli relay'e karşı zayıflığı (B-1), viewer panosunun otomatik paylaşımı (W-1).
- S1-3 (Windows düzeltmeleri): UAC/kilit ekranında DXGI artık kalıcı olarak GDI'ye düşmüyor (geçici hatalar sayılmıyor, sürücü sıfırlamasında aygıt yeniden oluşturuluyor, GDI'deyken ~3 sn'de bir DXGI yeniden deneniyor); çözünürlük/DPI/monitör değişince SCREEN_INFO yeniden gönderiliyor ve fare eşlemesi güncelleniyor; yalnızca imleç güncellemesi boş tam kare göndermiyor; PrintScreen, NumLock/Pause ve birleşmeyen ölü tuş düzeltildi; pano yalnızca izinli oturumda izleniyor ve parola yöneticisi işaretlerine uyuyor; onay penceresi yarışları ve dış iptalin ret sayılması giderildi; Windows kapanışı engellenmiyor; 150–200% DPI ölçekleme, yazı tipi/CTS sızıntıları, Sığdır modu dikişleri ve yerel imleç düzeltildi.
- Güvenlik incelemesi arayüz bulguları (W-1, W-3–W-7): viewer panosu yalnızca "Panoyu paylaş" anahtarıyla (her oturumda kapalı); onayda "Kontrol" varsayılan kapalı; oturum bandı her monitörde; karşı tarafın adındaki `&` olduğu gibi gösteriliyor; varsayılan görünen ad boş (ad yoksa ID gösterilir); denetim logu `%LocalAppData%` altında.
- S1-6: Windows/SChannel TLS testleri doğru ölçüyor (Go saldırgan eşi); üründe açık bulunmadı.
- S1-8: Host relay bağlantı hataları arayüzde ve app.log'da görünür (`HostAgent.LastError`, `ConnectionError`, `unreachable` kodu, `CoreDiagnostics`).
### Düzeltildi
- Relay Windows'ta `ids.json` klasör fsync'i yüzünden ID atayamıyordu.
- Oturum kapanırken yarıda kesilen yazma yüzünden CLOSE gönderilemiyor, karşı taraf `connection_lost` görüyordu.
