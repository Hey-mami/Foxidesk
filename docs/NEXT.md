# Nerede kaldık?

## Kurumsal dağıtım: MSI + Grup İlkesi (S6-1, S6-2, dal `faz/ci-s6-msi`)
- MSI: Actions → **FoxiDesk-msi-x64** (imzasız). Kurulum/GPO/Intune adımları ve ilke listesi: `docs/kurumsal-dagitim.md`.
- WiX **5.0.2**'de sabit (MS-RL, ücretsiz). WiX 6+ "Open Source Maintenance Fee" ister; v5 güvenlik desteği bitti →
  ürün sahibi kararı bekliyor (ADR-008).
- Güvenlik özeti: ilkeler yalnızca kısıtlar (onay atlatılamaz), yaptırım host'ta her bağlantıda yeniden okunarak; ilke yalnızca
  HKLM'den (kullanıcı yazamaz); MSI katılımsız erişimi açmaz, ayar yazmaz; güvenlik duvarı ortak ağda kapalı ve programa bağlı;
  repoda/CI'da anahtar yok.
- Gerçek makinede bakılacaklar: etki alanı GPO yazılım dağıtımı (açılışta kurulum), ADMX'in GPMC'de Türkçe görünmesi,
  `gpupdate` sonrası Ayarlar'da kilitli ayarlar, imzasız MSI'ın SmartScreen/AppLocker davranışı.
- S6-3/S6-4 için: yeni ilke ekleme adımları `docs/kurumsal-dagitim.md` sonunda (`PolicyNames` + ADMX + test).

**Dal:** `faz/2-uygulama` — Sprint 1 bitti. `main`'e henüz birleştirilmedi (v0.1.0 kullanıcı VM testinden sonra).

## Durum
- Relay (Go), Core, Windows katmanı ve WinForms arayüzü tamam; tüm CI işleri (Linux + Windows) yeşil.
- Her push'ta indirilebilir `FoxiDesk-win-x64` (tek exe) ve `foxidesk-relay` üretiliyor (Actions → çalıştırma → Artifacts).
- Güvenlik: `docs/threat-model.md`, `docs/security-checklist.md` (tek açık ❌: B-1, ürün sahibi kararıyla v0.1'de kabul).

## S6-0 bağımsız inceleme düzeltmeleri (`faz/3-urun`'da)
- 8 bulgu kapatıldı (CHANGELOG "Düzeltildi (S6-0)"). Güvenlik özeti: çizim kaplaması tek grup saydamlığı ≤ %50 + en fazla
  12 px + yalnızca kontrol izinli oturum → gizlilik perdesi olarak kullanılamaz; GDI yakalama `CAPTUREBLT` (viewer kaplamayı
  görür); oturum başına tuş bırakma; sohbet/çizim tamponu sınırlı (50/oturum, 16 oturum) ve oturum bitince atılır.
- Gerçek makinede bakılacaklar: çok sayıda üst üste çizimde ekranın yarı görünür kalması, GDI yedeğinde (DXGI yoksa)
  kaplamanın viewer'da görünmesi ve imleç titremesi (CAPTUREBLT bazı sistemlerde imleci titretebilir), bantta ikinci
  izleyicinin klasör menüsü.

## Domain kimliği + Olay Günlüğü + adla bağlanma (S6-3/S6-4, `faz/3-urun`'da)
- Devir notu: `docs/devir/s6-ad.md`. Kurumsal ayarlar/olay kimlikleri: `docs/kurumsal-dagitim.md`. ADR-009.
- Karar: yalnızca Kerberos (NTLM yalnızca iki tarafta GPO ile); kapsam müşteri domain'i/VPN içi teknisyenler.
- Gerçek domain'de bakılacaklar: `docs/SERVIS-TEST.md` §6–7 (Kerberos bileti, iç içe grup, devre dışı hesap, DC'siz
  ret, Olay Görüntüleyicisi).
- Açık: yönetici penceresinde domain ayarı arayüzü yok (yalnızca GPO); (ADMX ve MSI olay kaynağı birleştirmede hizalandı);
  teknisyen sertifikaları (internet/başka domain).

## Sohbet + ekranda çizim (S5-1, dal `faz/ci-s5-1`)
- Protokol §4.4 (0x60–0x62; 0x63–0x6F ayrılmış), API `docs/core-api.md` sonu. Durum oturum başına (S5-4 çoklu viewer için hazır:
  `SendChatAsync(sessionId, …)`, `SetAnnotationAllowed(sessionId, …)`, `ChatMessage.Sender`).
- Güvenlik özeti: düz metin (bidi/denetim/görünmez karakter temizliği), sınırlar + kova hız sınırı iki uçta, onaydan önce yok
  sayılır, içerik loglanmaz/diske yazılmaz, Windows bildirimine mesaj metni konmaz (bildirim merkezinde kalırdı); kaplama yalnızca
  yarı saydam çizgi (dolgu yok → gizlilik perdesi olamaz), tıklama geçirgen, bandın altında; host izni her an kapatabilir.
- Gerçek makinede bakılacaklar: kaplamanın DPI/çok monitörde doğru yere oturması, bandın kaplama üstünde kalması, sohbet
  penceresinin odak çalmaması, görev çubuğu yanıp sönmesi.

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

## Faz 7 performans (S4-1, dal `faz/ci-s4-1`)
- H.264 (Media Foundation) + hibrit netlik + AIMD + RTT; WPF viewer'da kalite çipi: gecikme ms · kare/sn, açılır panelde kodek.
- Gerçek makinede bakılacaklar: donanım kodlayıcı (Intel/NVIDIA/AMD — CI'da GPU yok, yalnızca yazılım yolu sınandı),
  1080p @ 10 Mbit'te ≥ 20 fps (PLAN Faz 7 bitti ölçütü), yazının durgun ekranda ~1 sn içinde netleşmesi.
- Sorun olursa: `FOXIDESK_VIDEO=software` (donanım kodlayıcıyı atla) veya `FOXIDESK_VIDEO=jpeg` (eski JPEG yolu).
- Açık: GPU'da BGRA→NV12 (`ID3D11VideoProcessor`, sıfır kopya), D3D11 swapchain ile çizim, Ctrl+Shift+D metrik paneli (§7.4),
  doğrudan bağlantı (§7.3), host JPEG'e düştüğünde viewer çipinin "JPEG"e dönmesi (şimdi son VIDEO_CONFIG'i gösterir).

## Servis modu (S4-2, dal `faz/ci-s4-2`)
- Kurulum: yönetici komut isteminde `FoxiDesk.exe --install-service` (ayrıntı `docs/KURULUM.md` §Servis), elle test `docs/SERVIS-TEST.md`.
- CI'da doğrulanan: protokol, katılımsız erişim mantığı, servis↔ajan kanalı (Linux, TCP üzerinden), pipe ACL, makine anahtarı,
  servis kur/başlat/durum/kaldır duman testi. **Elle doğrulanmalı:** oturum açma ekranı, UAC, Ctrl+Alt+Del, kullanıcı değiştirme.
- Bilinen: dosya aktarımı kapalı; oturum açma ekranında bant görünmez (o an kullanıcı yok; oturum açılınca görünür);
  servis LAN modunda güvenlik duvarı kuralı elle eklenir.

## Servis modunda en az yetki (S4-4, dal `faz/ci-s4-4`)
- Süreçler: servis (oturum 0, SYSTEM) + **yakalama ajanı** `FoxiDesk.Service.exe --session-capture` (SYSTEM, arayüzsüz,
  WPF yok: yalnızca yakalama + girdi) + **arayüz ajanı** `FoxiDesk.exe --session-ui` (oturum açmış KULLANICI: onay paneli,
  bant, bildirim alanı, pano). Eski SYSTEM WPF ajanı (`--session-agent`) kaldırıldı.
- Bant bekçisi: kullanıcı oturum açmışken arayüz süreci 30 sn bağlı değilse oturum kesilir.
- Servis modunda H.264: kodlama servis sürecinde (yakalama ajanından gelen kare üzerinde); olmazsa JPEG.
- Katılımsız erişim: izin listesinde olmayan cihaz kilidi tetikleyemez (PBKDF2'siz hemen ret; cihaz başına sınırlı sayaç).
- Kurulum WPF Türkçe uydu kaynaklarını da kopyalar (`SatelliteResourceLanguages=en;tr`).
- **Elle doğrulanmalı:** `docs/SERVIS-TEST.md` §0 (Görev Yöneticisi'nde kim SYSTEM, kim kullanıcı; arayüz süreci
  öldürülünce bant geri gelir veya oturum kesilir), §4.9b, §4.11.
- Açık / ileride: arayüz sürecini yüksek bütünlük etiketiyle başlatmak (aynı kullanıcıdaki zararlıya karşı UIPI; artı/eksi
  `threat-model.md` §4.7); dosya aktarımını kullanıcı belirteçli arayüz ajanına almak; pano yalnızca kullanıcı oturumu
  açıkken çalışır (oturum açma ekranında yok).

## Sıradaki adımlar
1. **Kullanıcı (S2-1):** `docs/KURULUM.md` ile kurulum, ardından `app/FoxiDesk.App/TESTING.md` adımları iki VM'de.
2. Bulunan hatalar → Windows geliştirici (S2-2).
3. `main`'e birleştirme + `v0.1.0` etiketi (S2-3).

## Bilinen sınırlamalar
- Yönetici pencerelerine girdi ve Ctrl+Alt+Del → Faz 5 (servis modu).
- Win / Alt+Tab viewer makinesinde kalır.
- B-1: ilk bağlantıda ele geçirilmiş relay'e karşı 6 haneli kod yetersiz → müşteriye çıkmadan önce Faz 6.
- Exe imzasız (SmartScreen uyarısı) → Faz 8.

## Oturum araçları (S5-3, dal `faz/ci-s5-3`)
- Viewer "Oturum araçları" menüsü, uzaktan yeniden başlatma + otomatik yeniden bağlanma, sistem bilgisi, kalite profili, oturum geçmişi, Wake-on-LAN. Test adımları: `docs/HIZLI-TEST.md` › Oturum araçları.
- Gerçek makinede bakılacaklar: klavye kancasıyla Alt+Tab/Win sırası (özellikle metin klavye modunda), yeniden başlatmadan sonra
  servis modunda katılımsız otomatik bağlanma, Wake-on-LAN (BIOS/ağ kartı ayarına bağlı; CI'da sınanamaz).
- Açık: host tarafı geçmişte yalnızca verilen izinler "kullanılan" sayılıyor (gerçek kullanım viewer kaydında); S5-4 çoklu viewer'da
  yeniden başlatma onayı host başına tek pencere (ikinci istek reddedilir).
