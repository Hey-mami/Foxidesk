# Backlog

Durumlar: `bekliyor` · `atandı` · `incelemede` · `geri gönderildi` · `bitti` · `kullanıcıda` (Windows'ta elle test bekliyor)

Çalışma dalı: `faz/2-uygulama` (v0.1 hedefi). Kabul edilen işler bu dala birleştirilir.

## Sprint 1 — "v0.1'e güvenle hazır"
Amaç: Kullanıcı Windows VM'lerinde test etmeden önce, otomatik olarak yakalanabilecek her hatayı yakalamak. Kullanıcının hiçbir şey derlemesine gerek kalmadan exe'yi indirebilmesini sağlamak.

| ID | Rol | Görev | Kabul kriteri | Bağımlılık | Durum |
|---|---|---|---|---|---|
| S1-1 | DevOps | CI'ı `faz/**` dallarında da çalıştır. Windows runner'da derleme + test. Sürüm derlemeleri: tek dosya `FoxiDesk.App.exe` (win-x64, self-contained) ve relay ikilileri (linux-amd64, windows-amd64) **CI artifact** olarak yayınlansın. govulncheck CI'da çalışsın. | GitHub'da tüm işler yeşil, artifact'ler indirilebilir | — | bitti (CI ilk koşu bekleniyor) |
| S1-2 | QA | `FoxiDesk.Windows.Tests` (net10.0-windows) projesi, yalnızca Windows CI'da çalışır: CNG kimlik + **SChannel üzerinde iç TLS** (gerçek Go relay ile host+viewer), GdiJpegEncoder gidiş-dönüş, `INPUT` struct boyutları, pano gidiş-dönüş, DXGI/GDI yakalama duman testi (runner'da masaüstü yoksa anlamlı mesajla atlansın) | Windows CI'da testler gerçekten çalışıyor ve geçiyor | S1-1 | bitti (Windows CI testleri eklendi; gerçek Windows bulguları S1-6/S1-7) |
| S1-3 | Kod inceleyici → Windows geliştirici | `FoxiDesk.Windows` + `FoxiDesk.App` derin incelemesi (Microsoft dokümanlarıyla karşılaştırma: DXGI, SendInput, AltGr, pano, CNG, WinForms thread kuralları). Bulgular önem sırasıyla yazılır, sonra Windows geliştirici doğrulananları düzeltir. | Bulgu listesi + düzeltmeler, derleme yeşil | — | bitti (14 düzeltme + 1 belgelendi) |
| S1-4 | Güvenlik | `docs/threat-model.md` (STRIDE) ve `docs/security-checklist.md` tamamlanır. Core + relay + App, PLAN §5 kurallarına göre denetlenir. Bulunan açıklar düzeltilir veya kayda geçer. | Her kural için "nasıl doğrulandı" satırı; kritik bulgu kalmadı | — | bitti (6 açık düzeltildi; B-1 kullanıcı kararı, W-* → S1-7) |
| S1-5 | Dokümantasyon/UX | `docs/KURULUM.md`: CI artifact'lerinden indirip çalıştırma (SDK kurmadan), relay'i evde başlatma, port yönlendirme, pin. Arayüz metinlerinin Türkçe/tutarlılık incelemesi. | Yeni başlayan biri yalnızca bu dosyayla test ortamını kurabiliyor | S1-1 | bitti (docs/KURULUM.md; bulduğu 5 hatadan 3'ü App'te düzeltildi, 2'si S1-8) |
| S1-6 | Core geliştirici | Windows CI kırmızı: Windows'ta AIA adresi yine çekiliyor (3 güvenlik testi) ve TLS 1.3'te istemci sertifikası testi. `faz/ci-windows-tls` dalında Windows CI ile yinelemeli çözüm | Windows işi yeşil veya kanıtlı/belgeli platform sınırı | — | bitti (üründe açık yok; testler yanlış süreci ölçüyordu — Go saldırgan + SChannel istemci sertifikası önbelleği; Windows CI yeşil) |
| S1-7 | Windows geliştirici | Güvenlik bulguları W-1 (viewer panosu varsayılan kapalı), W-3 (kontrol izni varsayılan kapalı), W-4 (bant her monitörde), W-5 (`&` adlar), W-6 (host adı varsayılan boş), W-7 (denetim logu kullanıcıya özel) | Derleme/test yeşil, TESTING.md güncel | — | bitti (W-1, W-3…W-7 + hata mesajları, log, port 8443) |
| S1-8 | Core geliştirici | Host relay'e bağlanamazsa (yanlış pin, ulaşılamayan relay) arayüz sonsuza dek "Bağlanıyor…" gösteriyor ve log yok: Core'dan herkese açık bir tanılama olayı / `HostAgent.LastError` + App'te gösterim ve app.log. Relay'e ulaşılamayınca `timeout` yerine `io`/`unreachable` kodu. | Yanlış pin ve kapalı relay senaryolarında ana pencere anlaşılır hata gösteriyor; testler | S1-6 | bitti (host relay hataları görünür; kararsız kapanış testinin 3 nedeni düzeltildi; Windows CI yeşil) |
| ~~S1-x~~ | PM | Relay Windows'ta ID atayamıyordu (klasör fsync "Access is denied") — Windows CI sayesinde bulundu, PM düzeltti (`95c99fa`) | — | — | bitti |

## Kararlar
- **2026-12-02 (PM):** İstemci aşaması tamamlandı (gerçek makine testleri bekliyor). Ürün sahibinin sırasına göre sunucu aşamasına geçildi: S3-6, S3-8 → S3-7.
- **Öncelik (2026-12-01, ürün sahibi):** 1) Yerel ağda sorunsuz, tasarımı güzel istemci 2) sunucu tarafı 3) kapsamlı test.
- **Dosya transferi v1 (2026-12-01, PM):** Kopan aktarımda yarım dosya silinir (yeniden baştan). Protokol devam etmeyi destekler; gerçek devam ileride.
- **ADR-007 (2026-12-01, ürün sahibi):** Arayüz WPF ile yeniden yazılır (modern, ek bağımlılık yok).
- **B-1 (2026-12-01, ürün sahibi):** İlk bağlantıda ele geçirilmiş relay'in 6 haneli güvenlik kodunu taklit edebilmesi (MITM) şimdilik kabul edildi; v0.1 yalnızca kendi test ortamımızda kullanılır. **Müşteriye çıkmadan önce zorunlu çözüm:** Faz 6 teknisyen sertifikaları (veya daha uzun kod). Bkz. `docs/threat-model.md`.
- **W-6 (2026-12-01, PM):** Host'un görünen adı varsayılan olarak boş (onaydan önce Windows kullanıcı adı sızmasın).

**Sprint 1 sonucu (2026-12-01):** 8 görev bitti. Windows CI dahil tüm CI yeşil, indirilebilir exe ve relay üretiliyor. Linux'ta 103, Windows'ta 103 + 18 otomatik test. Bulunan gerçek hatalar: relay Windows'ta ID atayamıyordu; kapanışta CLOSE gönderilemiyordu; UAC'de yakalama kalıcı GDI'ya düşüyordu; host relay hatalarını gösteremiyordu.

## Sprint 2 — v0.1 sürümü (kullanıcı testlerine göre)
| ID | Rol | Görev | Durum |
|---|---|---|---|
| S2-1 | Kullanıcı | `TESTING.md` adımlarını iki VM'de uygular, hataları bildirir | bekliyor |
| S2-4 | QA | Stres altında bir kez görülen test host çökmesini ve `Viewer_dispose_sends_close_and_host_ends_session` zaman aşımını araştır (`--blame`, döküm) | bekliyor |
| S2-2 | Windows geliştirici | Kullanıcı bulgularının düzeltilmesi | bekliyor |
| S2-3 | PM | `main`'e birleştirme, `v0.1.0` etiketi, sürüm notları | bekliyor |

## Sprint 3 — Aşama B başlangıcı (dal: `faz/3-urun`, kullanıcı testinden bağımsız)
v0.1 (`faz/2-uygulama`) kullanıcı testinde kalırken, otomatik testlerle doğrulanabilen ürünleşme işleri.

| ID | Rol | Görev | Kabul kriteri | Durum |
|---|---|---|---|---|
| S3-1 | Backend geliştirici | **Faz 6 kontrol düzlemi v1** (`server/`, Go stdlib): firma/teknisyen hesapları, PBKDF2 + zorunlu TOTP, oturum/CSRF, firma doğrulama (elle), kısa ömürlü teknisyen sertifikası imzalama (B-1 çözümünün temeli), minimal web konsolu. Depolama stdlib JSON (SQLite ADR'si sonra). | `go test -race` yeşil, OWASP ASVS L2 seçili maddeleri, çok kiracılı yetki testleri, `docs/control-plane.md` | bitti (API + konsol + teknisyen sertifikası; firmalar arası yetki matrisi testi) |
| S3-2 | Core + Windows geliştirici | **Faz 5 dosya transferi**: FILE_OFFER/ACCEPT/CHUNK/DONE/CANCEL, devam etme, SHA-256, yol güvenliği, Mark-of-the-Web, izin (onay penceresinde "Dosya aktarımı" kutusu), viewer'da sürükle-bırak + ilerleme | Linux uçtan uca testleri (yol saldırıları dahil), Windows derleme, TESTING.md | bitti (viewer→host; Windows CI yeşil; 240 test) |
| S3-3 | DevOps + Core geliştirici | **Faz 8 imzalı güncelleme altyapısı**: `tools/foxidesk-sign` (Go, ECDSA P-256 manifest imzalama, anahtar dosyası repoda değil), Core'da manifest doğrulama + sürüm geri dönüş koruması + SHA-256, App'te "güncelleme var" bildirimi (otomatik kurulum yok, Authenticode Faz 8 sonunda) | Sahte/eksik imza, eski sürüm, bozuk dosya testleri | bitti (162 test; dev anahtarı repoda değil) |
| S3-7 | Core + Backend | **B-1 kapanışı:** viewer teknisyen sertifikasını iç TLS'te sunar, host `docs/control-plane.md` §5'e göre doğrular, onay penceresinde "✔ Doğrulanmış firma" gösterir; relay `connect` için teknisyen sertifikası doğrulaması (ayar) | B-1 ✅, uçtan uca test | bekliyor (S3-6 sonrası) |
| S3-8 | Backend | Kontrol düzlemi sertleştirme: CA anahtarı şifreli / ayrı imzalama servisi (kural 8), TOTP sırları şifreli, kurtarma kodları, parola sıfırlama | Tehdit modeli satırları ✅ | durduruldu (öncelik istemci; WIP dalda) |
| S3-9 | PM | Küçük işler: host'ta "Dosya alındı" balonu (`MainForm.StartHost` → `platform.Downloads.FileSaved`); test onay zaman aşımı yük altında kısa (`Input_clipboard_and_monitor_selection_before_consent_are_ignored`) | — | bekliyor (S3-0 sonrası) |
| S3-10 | QA | Kararsız testler: `WinClipboardTests.SetText_round_trips…` (10 sn STA zaman aşımı), `FileTransferTests.Screen_tiles_keep_flowing_during_20_MiB_transfer`, `LanTests.Lan_per_ip_rate_limit_closes_before_tls` — yük altında düşüyor | 50× tekrarda kararlı | bitti (50× boşta + 50× CPU yükü altında 0 hata; 2 ürün hatası düzeltildi, bkz. CHANGELOG) |
| S3-11 | WPF geliştirici | WPF kalanlar: kayıtlı cihazı yeniden adlandırma, "ağ yok" durumu, banttaki yuvarlak köşe, görünüm modeli testleri, `SecurityNotice.Text` testi, viewer'ın paylaşılan stillere geçişi, ekran görüntüsü görsel incelemesi | CI yeşil, düzen raporu temiz | bitti (dal `faz/ci-s3-11`): `--layout-report` + CI raporu, ⋯ menüsü/yeniden adlandır, ağ yok, bant köşeleri, viewer Mica + paylaşılan stiller + dar araç çubuğu, VM testleri, HIZLI-TEST yeni exe ile |
| S3-12 | WPF geliştirici | Viewer dar pencere taşması + "Ortak ağ" uyarısı | Düzen raporu 0 sorun | bitti |
| S3-0 | Core + Windows | **Yerel ağ (sunucusuz) modu** — ürün sahibinin Wi-Fi'de exe ile hızlı testi için (en yüksek öncelik) | Windows CI yeşil, exe indirilebilir, `docs/HIZLI-TEST.md` | bitti (Windows CI yeşil, exe indirilebilir, docs/HIZLI-TEST.md) |
| S3-4 | UI/UX tasarımcı | Yeni arayüzün tasarım sistemi + tüm ekranların maketleri (ana pencere, onay, bant, viewer, ayarlar, ilk kurulum sihirbazı, hata durumları). Hedef: teknik olmayan kullanıcı ilk bakışta ne yapacağını anlasın. | `docs/ui/design.md` + HTML maketler, ürün sahibine gösterildi | bitti — v2 ürün sahibince onaylandı (vurgu rengi kararı bekleniyor, varsayılan İndigo) |
| S3-5 | Windows/WPF geliştirici | ADR-007: WPF uygulaması (`FoxiDesk.Desktop`), tasarıma göre; WinForms'taki tüm güvenlik davranışları taşınır; `--screenshots` modu + CI'da otomatik ekran görüntüsü artifact'i | Tüm ekranlar CI ekran görüntülerinde; derleme/test yeşil | bitti (ilk sürüm): WPF ana pencere + viewer + 528 ekran görüntüsü CI'da; kullanıcı denemesi bekleniyor |
| S3-6 | DevOps | "Tek tık test paketi": relay açılınca tek satırlık **bağlantı kodu** yazar (`FOXI1:ip:port:pin`), uygulama ilk açılışta bu kodu yapıştırmayı ister; VM'siz iki bilgisayarla test rehberi | Kurulum 3 adıma iner | durduruldu (öncelik istemci; WIP dalda) |

## Sprint 4 — İstemciyi güçlendirme (dal: `faz/3-urun`)
| ID | Rol | Görev | Protokol kodları | Durum |
|---|---|---|---|---|
| S4-1 | Performans | Faz 7: H.264 (MF donanım/yazılım), hibrit keskinlik, uyarlanabilir kalite, gerçek gecikme ölçümü | 0x16–0x1F | bitti (yazılım kodlayıcı CI'da ölçüldü; donanım kodlayıcı gerçek makinede test edilmeli) |
| S4-2 | Windows sistem | Faz 5: Windows servisi, oturum ajanı (giriş ekranı/UAC), Ctrl+Alt+Del, katılımsız erişim (varsayılan kapalı) | 0x50–0x5F | bitti (servis CI'da kuruldu/çalıştı; giriş ekranı/UAC elle test edilecek: docs/SERVIS-TEST.md) |
| S4-3 | Performans | Takip: mid-session JPEG'e düşüşte viewer çipi güncellensin; GPU NV12 (sıfır kopya); D3D11 swapchain çizim; Ctrl+Shift+D metrik paneli; donanım kodlayıcı ölçümü (gerçek makine) | — | bekliyor |
| S4-4 | Windows sistem | Servis takibi: oturum ajanı UI'sini SYSTEM yerine kullanıcı belirteciyle ayrı süreçte çalıştır (saldırı yüzeyi); servis modunda H.264 (kodlayıcıyı ajana taşı); izin listesinde olmayan cihazın kilitlemeyi tetiklemesi; WPF yerelleştirme dosyalarının kurulumu | — | bitti (dal faz/ci-s4-4; elle: docs/SERVIS-TEST.md §0) |

## Sprint 5 — "AnyDesk'te ne varsa + fazlası" (yalnızca istemci, yerel ağ, tek exe)
Ürün sahibi kararı (2026-12-03): Sunucu yok; tüm ajanlar ürün sahibi "oldu" diyene kadar istemcide.

| ID | İş | Protokol kodları | Durum |
|---|---|---|---|
| S5-1 | **Sohbet** (iki yönlü, okunmadı rozeti, oturum dışında da geçmiş) + **ekranda çizim/işaretçi** (teknisyen ok/daire/serbest çizim/lazer işaretçi; host'ta tıklama geçirgen kaplama; temizle) | 0x60–0x6F | atandı |
| S5-2 | **İki yönlü dosya yöneticisi** (host→viewer indirme, çoklu dosya + klasör, kuyruk; host'ta ayrı "Dosya alabilir" izni, varsayılan kapalı) | 0x47–0x4F | atandı |
| S5-3 | **Oturum araçları**: oturum raporu (CSV, fatura için), uzak sistem bilgisi, kısayol menüsü (Win, Alt+Tab, Ctrl+Esc, Ctrl+Shift+Esc…), uzaktan ekran görüntüsü kaydet, hız/kalite ayarı, Wake-on-LAN, uzaktan yeniden başlat + otomatik yeniden bağlan (servis modunda) | 0x70–0x7C | atandı |
| S5-4 | **Çoklu bağlantı**: viewer'da sekmeli çoklu oturum; host'ta aynı anda birden fazla izleyici (her biri ayrı onay, bantta hepsi listelenir) | — | atandı (öncelik: host'a 2 kişi) |
| S5-5 | **Yer değiştir** (karşı taraf bana bağlansın), **adres defteri** grupları/etiketleri/notları, **davet bağlantısı/QR** (yerel ağ) | — | bekliyor |
| S5-6 | **Ses aktarımı** (isteğe bağlı, izinli), **uzaktan yazdırma** (araştırma) | — | bekliyor |

Bilinçli olarak eklenmeyenler: gizlilik modu / ekran karartma (Kural 1), kullanıcı girdisini gizlice engelleme. Oturum kaydı KVKK nedeniyle sonra.

## Sprint 6 — Domain (kurumsal dağıtım) + istemci hata avı
Ürün sahibi kararı (2026-12-06): İleride domain kullanıcılarına kurulacak. Seçilenler: MSI + GPO, domain grubuyla yetki,
Olay Günlüğü + bilgisayar adıyla bağlanma. WiX (MSI aracı) eklenmesi onaylandı (ADR gerekli). Terminal Server ve kod imzası sonra.

| ID | İş | Durum |
|---|---|---|
| S6-0 | **İstemci hata avı**: bağımsız kod incelemesi (Core + Windows + Desktop) + güvenlik incelemesi, bulguların düzeltilmesi | bitti (+ ikinci hata avı 13 bulgu, docs/devir/hata-avi-2.md) |
| S6-1 | **MSI paketi (WiX)** — sessiz kurulum (GPO/Intune/SCCM), servis + güvenlik duvarı kuralı, temiz kaldırma; ADR | bitti (faz/3-urun'da; CI duman testi yeşil; Olay Günlüğü kaynağını da kaydeder) |
| S6-2 | **Grup İlkesi (ADMX/ADML)** — HKLM\Software\Policies altında kilitli ayarlar (katılımsız, dosya alma, en fazla bağlantı, sohbet/çizim, yeniden başlatma, bilgisayar adı yayını) | bitti (faz/3-urun'da; S6-3/S6-4 ilkeleri de ADMX'te) |
| S6-3 | **Domain grubuyla katılımsız yetki** — teknisyen kendi AD hesabıyla doğrulanır, yalnızca izinli grup (ör. IT-Destek); ortak şifreye alternatif | bitti (faz/3-urun'da; gerçek domain testi bekliyor: SERVIS-TEST §6) |
| S6-4 | **Windows Olay Günlüğü** denetim kaydı + **bilgisayar adıyla bağlanma** (yalnızca GPO ile açılır) | bitti (faz/3-urun'da; gerçek makine testi bekliyor: SERVIS-TEST §7) |
| S6-5 | Terminal Server oturum seçimi, kod imzası (sertifika ürün sahibinden) | bekliyor |

## Sprint 7 — Hız ve akıcılık (docs/arge/hiz-akicilik.md)
| ID | İş | Durum |
|---|---|---|
| S7-P1/P2 | Ölçüm: Ctrl+Shift+D metrik kaplaması (VIDEO_STATS), `--latency-pattern` ölçüm penceresi + AnyDesk ile yan yana test belgesi | atandı |
| S7-P3 | Yerel imleçte uzak imleç şekli (kontrol açıkken bir tur gecikmesi yok) | bitti (faz/3-urun; donanımda elle ölçülecek) |
| S7-P4 | Kodlayıcı: anahtar kare yalnızca istek üzerine, olay tabanlı bekleme, timeBeginPeriod yalnızca oturumda, düşük gecikme ayarları | bitti (faz/3-urun; donanımda elle ölçülecek) |
| S7-P5 | Uçuştaki kare penceresi bitrate×RTT (2–8), viewer varışta ACK | bitti (faz/3-urun; donanımda elle ölçülecek) |
| S7-P6/P7 | Viewer: ayrı çözme iş parçacığı, yalnızca son kare, tampon yeniden kullanımı; donanımda 60 fps, yalnızca değişen karolar NV12 | atandı |
| S7-ileri | DXVA çözme, D3D11 swapchain, GCC benzeri hız denetimi, sıfır kopya GPU, QUIC (Win11+) | bekliyor |

## Karar notu (2026-12-06): önce şirket içi kullanım
Önce kendi şirketimiz kullanacak; sunucu yatırımı için yönetimin ikna edilmesi gerekiyor. Dinleyici **teknik ekip**
(asıl kullanıcılar teknisyenler) → öncelik istemci kalitesi: S6-0 düzeltmeleri → Sprint 7 hız → ikinci hata avı →
görünüm cilası → arkadaş testi → teknik sunum + canlı demo senaryosu (mimari, güvenlik modeli, ölçülmüş hız, AnyDesk
karşılaştırması, toplu kurulum/GPO/domain).

## Sonraki fazlar (PLAN.md)
Faz 5 servis modu · Faz 6 kontrol düzlemi · Faz 7 H.264 · Faz 8 dağıtım/imzalama · Faz 9 şirket/hukuk · Faz 10 beta
