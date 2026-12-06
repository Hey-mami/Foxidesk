# Değişiklik günlüğü

## [Yayınlanmadı]
### Kaldırıldı
- Eski WinForms arayüzü (`app/FoxiDesk.App`) ve CI'daki `FoxiDesk-win-x64` artifact'i. ADR-007'deki geçiş tamamlandı:
  tek arayüz `FoxiDesk.Desktop` (artifact `FoxiDesk-Desktop-win-x64`). Eski exe sohbet, çizim, grup ilkesi, etki alanı
  kimliği ve S7 hız işlerini içermiyordu; en önemlisi yönetici ilkelerini (ör. gelen bağlantı yasağı) okumuyordu.
  Elle test listesi `docs/ELLE-TEST.md`'ye taşındı; güvenlik kontrol listesi ve tehdit modeli yeni dosya adlarıyla güncellendi.

### Eklendi (duman testi)
- CI `duman (iki kopya)` işi: gerçek `FoxiDesk.exe` iki ayrı Windows kullanıcısıyla (iki cihaz) yerel ağ modunda açılır;
  viewer host'un ID'sine bağlanır, host'taki onay penceresinde "Kabul et"e UI Automation ile basılır (ürüne arka kapı yok),
  oturumun başladığı denetim kaydından doğrulanır, her adımın ekran görüntüsü artifact olur. Exe artifact'leri bu iş
  geçmeden yayınlanmaz. Betik: `.github/scripts/duman-iki-ornek.ps1`.
- Duman testi genişletildi (hepsi gerçek arayüzle, UI Automation + gerçek fare girdisi):
  - Ret yolu: host "Reddet" → viewer "Bağlantı reddedildi / Karşı taraf bağlantıyı reddetti." kartını gösterir, oturum
    başlamaz, denetimde `reject` (`start` yok); ardından aynı viewer yeniden bağlanabilir.
  - İzinli kabul: onay penceresinde "Fare ve klavyeyi kullanabilir" ve "Dosya gönderebilir" açılır; `start` kaydında
    `control` ve `file` izinleri doğrulanır.
  - Fare: viewer sağda, Not Defteri (host tarafı) solda; viewer'ın uzak ekranındaki noktaya gerçek fare hareketi →
    host imleci Not Defteri'nin ortasına gider (birkaç piksel tolerans); gerçek tıklama → Not Defteri öne gelir.
  - Dosya gönderme: viewer'ın dosya yöneticisinden host'a rastgele içerikli dosya → host'un İndirilenler klasöründe
    aynı SHA256, denetimde `file_received`.
  - Klavye bilerek test edilmez: iki kopya aynı masaüstünde olduğundan enjekte edilen tuşlar viewer'a geri düşer (döngü).
  - UI Automation için: onay penceresindeki dosya izni kutusu (`FilesBox`), viewer bitti kartı (`EndTitleText`,
    `EndBodyText`, `CardCloseButton`) adlandırıldı; uzak ekran yüzeyi ekran okuyuculara "Uzak ekran" bölmesi olarak görünür.

### Düzeltildi (duman testinin bulduğu)
- Yerel ağda ID ile bağlanırken host henüz duyurulmadıysa (uygulama yeni açıldı) hemen "ID ağda bulunamadı" deniyordu:
  artık ağa sorgu gönderilir ve en çok 3 sn beklenir.
- Onay penceresinde "Kabul et" 1,5 sn sonra etkinleşiyor ama fare/klavye girdisi olmadıkça pasif görünmeye devam ediyordu.
- Profili yarım kurulmuş (hiç etkileşimli oturum açmamış) bir Windows hesabında AppData yolu boş gelince program
  "cihaz kimliği oluşturulamadı" ile açılmıyordu: artık ortam değişkenine düşer, göreli yol hiç kullanılmaz.
- Tek örnek kilidi kullanıcı başına (aynı bilgisayarda farklı Windows kullanıcıları ayrı cihazdır).

### Düzeltildi (kararlılık)
- RTT ölçümü yalnızca son 4 PING'i hatırlıyordu: RTT 4 PING aralığını aşınca (PONG kuyruktaki karelerin arkasında,
  yüklü makine) hiç ölçülemiyordu. Artık son 32 PING hatırlanır.
- H.264 kodlayıcı örnek zaman damgaları tekdüze ve kare süresinden sık değil (art arda hızlı gelen kareler üst üste
  binen süreler üretmez). Kodlayıcı tamponu (VBV) 100 ms kaldı: yazılım kodlayıcıda 1080p anahtar kare kalitesini
  etkilemediği ölçüldü (`Keyframe_stays_sharp_with_product_vbv`, 4 Mbit/sn'de 33 dB, 100 ms–1 sn ve varsayılan aynı).
- Testler: MF gidiş-dönüş testleri çözülen kareyi kaynağıyla eşler (yük altında MFT'nin bir kareyi geç verip ikisini
  birden vermesi "i. çıktı = i. girdi" varsayımını bozuyordu); pencere testi ölçülen gecikmeye göre; zaman aşımı
  iletilerinde süreç takılması/iş parçacığı havuzu tanısı (`StallWatch`).
### Düzeltildi (hata avı 2)
- **Güvenlik — Kerberos bileti yalnızca doğru bilgisayara:** viewer, host'un bildirdiği SPN'i bilet istemeden önce denetler.
  Adla bağlanıldıysa SPN'in bilgisayar kısmı o adla eşleşmeli (kısa ad ↔ FQDN'in ilk etiketi); ID/IP ile bağlanıldıysa SPN
  ilk başarılı karşılıklı doğrulamada o cihaza sabitlenir (`known_hosts.json` `spns`), değişirse bilet üretilmeden
  `domain_spn_mismatch` ("Güvenlik uyarısı") ile kapanır. Bağlanırken "Windows hesabıyla doğrulanıyor: pc03.corp…" görünür.
  Core: `IDomainSpnPins`, `ViewerSession.DomainAuthStarted`.
- Host NTLM ilkesi açıkken NTLM izni olmayan viewer Kerberos'u da kaybediyordu: viewer HELLO'da `caps.domainNtlm` ile
  tercihini bildirir; host yalnızca iki uç da izin verirse `Negotiate`, aksi hâlde `Kerberos` ister.
- Çoklu izleyicide çizim kaplamaları üst üste binip ekranı %50'den fazla karartabiliyordu: monitör başına **tek** paylaşılan
  kaplama, tek grup saydamlığı; "Temizle" ve oturum bitişi yalnızca o oturumun çizimlerini siler.
- Bantta sohbet/çizim düğmeleri oturuma özgü değerleri kullanır (ilke + karşı tarafın yetenekleri; `HostAgent.IsChatAvailable`,
  `IsAnnotationAvailable`).
- Katılımsız erişim yönetici penceresi: ilke yasaklarken yalnızca **açmak** reddedilir; kapatmak, cihaz çıkarmak ve yeni
  "Şifreyi sil" düğmesi serbest.
- Servis modunda (dosya alıcısı yok) "Dosya gönderebilir" sunulmuyor ve etkin izinde kapalı.
- Uzaktan yeniden başlatma: onay penceresi zaten açıksa `busy`, soracak arayüz yoksa `unavailable` bildirilir ve denetime
  yazılır (eskiden `rejected`). `IHostSessionTools/IHostToolsUi.ConfirmRestartAsync` → `RestartConfirmation`.
- Kurum gelen bağlantıları kapattıysa host HELLO'da görünen adını göndermez.
- Ana pencerede "Katılımsız erişim AÇIK" yalnızca ilke de izin veriyorsa; bilgisayar adı yayını ilkesi değişince duyuru
  yeniden başlatmasız güncellenir; host yeniden başlatma hatası sessizce kaybolmaz (hata durumu + log).
- Olay Günlüğü ilkesi her denetim kaydında tüm ilkeyi (grup adı çevirisi dahil) okuyordu: artık tek DWORD okunur
  (arayüz donmaz). Domain/Olay Günlüğü ilkeleri de 64 bit kayıt defteri görünümünden okunur ve DWORD kuralı genel ilkelerle
  aynı: `0` kapalı, sıfırdan farklı sayı açık.
### Düzeltildi (birleştirme sonrası Windows CI)
- Bilgisayar adıyla bağlanma: aynı bilgisayarda birden fazla örnek varsa (ör. servis 45000, uygulama 45001) ilk portta
  ID uyuşmazlığında durmuyor, beklenen ID'yi taşıyan portu aramaya devam ediyor (uyuşmazlık yalnızca hiçbiri değilse bildirilir).
- `Kerberos_only_client_never_falls_back_to_ntlm_off_domain`: domain dışı koşucuda sunucu kimlik bilgisi alınamaması
  (ürün bunu zaten yakalayıp reddediyor) test tarafında da "NTLM'e düşmedi" sayılır.

### Eklendi (S6-1: MSI paketi, S6-2: Grup İlkesi)
- **MSI** (`deploy/msi`, WiX 5.0.2 — ADR-008): makine başına sessiz kurulum (`msiexec /i … /qn`), Program Files'a uygulama +
  servis (LocalSystem, otomatik; **katılımsız erişim kapalı**), Başlat menüsü kısayolu, güvenlik duvarı kuralları (TCP 45000–45009,
  UDP 45100; yalnızca etki alanı/özel profil, yalnızca FoxiDesk programları), MajorUpgrade, temiz kaldırma. İmzasız.
  CI `msi` işi derler, koşucuda kur/yükselt/kaldır duman testi yapar ve `FoxiDesk-msi-x64` artifact'ini yükler.
- **Grup İlkesi** (`deploy/gpo`: ADMX + tr-TR/en-US ADML): `HKLM\Software\Policies\FoxiDesk` altındaki ilkeler kullanıcı
  ayarından üstündür — gelen bağlantıları kapat, katılımsız erişim, Dosya gönderebilir / Dosya alabilir, en fazla bağlantı (1–4),
  sohbet, çizim, oturum araçları, uzaktan yeniden başlatma, bilgisayar adı yayını (varsayılan kapalı, S6-4 kullanacak).
  Yaptırım host tarafında (`HostAgent.Policy`, her bağlantıda yeniden okunur); arayüz kilitli gösterir ("Bu ayar kurumunuz
  tarafından yönetiliyor"), Ayarlar › Güvenlik'te "Kurum ilkeleri" kartı, ana ekranda "Gelen bağlantılar kapalı" durumu.
- Core: `FoxiDesk.Core.Policy` (`IPolicySource`, `PolicyNames`, `HostPolicy`, `MemoryPolicySource`), `HostAgent.Policy`,
  `ConsentRequest.OfferFileTransfer`. Windows: `RegistryPolicySource`, `HostPolicyReader`. Belge: `docs/kurumsal-dagitim.md`.
### Düzeltildi (S6-0: bağımsız inceleme bulguları)
- **Ekranda çizim ekranı karartamaz (PLAN §5 kural 1):** tüm çizgiler tek katmanda tek saydamlıkla (≤ %50) çizilir,
  üst üste binmeler koyulaşmaz (lazer dahil); en kalın çizgi 32 → **12** px (alımda 12'ye kırpılır, eski sürüm uyumlu).
  Çizim artık **kontrol izni** ister: yalnızca izleme oturumunda viewer düğmesi pasif (ipucuyla), host komutları yok sayar.
  GDI yakalama `CAPTUREBLT` ile katmanlı pencereleri (kaplama, bant) de kopyalar: host ne görüyorsa viewer da onu görür.
- Viewer dosya yöneticisi: klasör taranırken izin kalkarsa/bağlantı koparsa öğe "sürüyor"da takılıp kuyruğu
  durdurmuyordu; artık öğe başarısız olur, kuyruk sürer; beklenmeyen hata da yalnızca o öğeyi düşürür.
- Bantta her izleyicinin satırında klasör düğmesi → **"Dosyalarıma erişebilir"** (ikinci ve sonraki izleyicinin izni de
  ayrı açılıp kapatılır; kapalıyken simge soluk).
- Bir izleyici ayrılınca diğerinin basılı tuttuğu tuşlar bırakılmıyor: her oturum yalnızca kendi tuş/düğmelerini bırakır;
  genel "hepsini bırak" yalnızca son kontrol oturumunda.
- İkinci izleyici ilkinin seçtiği monitörde değil, birincil monitörde başlar.
- Host durdurulurken oturumlar önce kesilir, bant en son kapanır (akış sürerken bantsız an yok); durdurma sırasında
  başlayan oturum hemen kesilir.
- Onaydan hemen sonra gelen sohbet/çizim kaybolmuyor: oturum arayüzü hazır olana kadar tamponda bekler (oturum başına
  ≤ 50, oturum bitince atılır).
- Host klasör listelemesinde beklenmeyen hata viewer'ı 30 sn bekletmez: hemen `io` yanıtı.
### Değişti (S7 P6: viewer boru hattı + bellek havuzu)
- Viewer'da ağ okuma, çözme ve çizim ayrıldı: ağ iş parçacığı VIDEO_FRAME'i küçük bir sıraya (3 kare) koyar, UI'ı ve
  çözücüyü beklemez (yalnızca çözücü kalıcı olarak yavaşsa sıra dolunca bekler — bellek/gecikme birikmez). Ayrı çözme
  iş parçacığı tüm kareleri sırayla çözer (H.264 referans zinciri bozulmaz); UI yalnızca en son kareyi, atlanan karelerin
  değişen bölgeleriyle birlikte çizer (`LatestFrameBuffer`). VIDEO_CONFIG ve TILES aynı sıradan geçer (sıra korunur).
- Bellek: çözücü her karede yeni 8 MB BGRA dizisi ve MF çıktı örneği ayırmıyor; tamponlar çözücü/viewer boyunca yeniden
  kullanılır (paylaşılan havuz değil, oturuma özel; boyut değişince sıfırlanmış yeni tampon). WriteableBitmap yalnızca
  boyut değişince yeniden oluşturulur. Yeni ölçüm: `PERF viewer` (1080p kaydırma, 1800 kare, Gen2 GC ≤ 2).
- `DecodedVideo.Bgra` artık yalnızca bir sonraki `Decode` çağrısına kadar geçerli (saklamak için kopyalanmalı).
### Değişti (S7 P4/P5/P7: host video hızı)
- **P4 kodlayıcı:** GOP ≈ sonsuz (600 sn; reddedilirse 60/10 sn); takılma sonrası anahtar kare kaldırıldı — anahtar kare
  yalnızca akış başında, monitör değişince ve KEYFRAME_REQ ile. Asenkron (donanım) MFT'de `Sleep(1)` yoklaması yerine
  ayrı olay iş parçacığında engelleyici `GetEvent` + olay tutamacı (IMFShutdown yoksa yoklama). `timeBeginPeriod(1)`
  yalnızca kodlayıcı (video oturumu) yaşadıkça, Dispose'ta dengeli `timeEndPeriod`. "Varsa" `CODECAPI_AVScenarioInfo =
  DisplayRemoting` ve `CODECAPI_AVEncCommonBufferSize` ≈ 100 ms (reddedilirse sessizce geçilir).
- **P5 akış denetimi:** uçuştaki kare penceresi `clamp(⌈bit hızı × taban RTT / ortalama kare⌉, 2, 8)`; 2'nin üstündeki
  kareler yalnızca en eski onaysız kare taban RTT + 50 ms'den gençse (yavaş viewer'da gecikme birikmez). Viewer
  VIDEO_FRAME için ACK'ı varışta, çözmeden önce gönderir; ACK host'un yakalama döngüsünü hemen uyandırır. Tel biçimi
  değişmedi (eski uçlar çalışır); docs/protocol.md §4.1/§4.3 güncellendi.
- **P7 kare hızı ve NV12:** kare hızı tavanı donanım kodlayıcıda 60, yazılım kodlayıcı ve JPEG'de 30. Kodlayıcı kalıcı bir
  NV12 tamponu tutar ve yalnızca değişen bölgeleri dönüştürür (`Nv12Converter.FromBgraRegion`, `Nv12Frame`; tam dönüşümle
  bayt bayt aynı — Linux testleri). `IVideoEncoder` iki aşamalı: `Stage` ortak ekran kilidi altında, `EncodeStaged`
  kilit dışında (yavaş kodlama yakalamayı ve diğer izleyicileri bekletmez). Kare hızı adımlaması alt-milisaniye saatle.

### Eklendi (oturum açma bilgisi yazma)
- Viewer → Oturum araçları → **Kullanıcı adı ve şifre yaz…**: uzak bilgisayarın oturum açma / etki alanı (domain) ekranına
  kullanıcı adı + Tab + şifre (+ isteğe bağlı Enter) klavyeden yazılmış gibi gönderilir (INPUT_TEXT, iç TLS). Aynı pencerede
  "Ctrl+Alt+Del gönder". Hiçbir yere kaydedilmez/loglanmaz; yalnızca "Kontrol" izni varken çalışır. Yeni protokol kodu yok.

### Eklendi (S5-4: aynı anda birden fazla bağlantı)
- Host aynı anda birden fazla viewer kabul eder: varsayılan **2**, Ayarlar → Güvenlik → "Aynı anda bağlantı" ile 1–4.
  Her bağlanan kişi **ayrı onaydan** ve ayrı izinlerden geçer (katılımsızda ayrı kimlik doğrulama); otomatik kabul yok.
  Sınır doluyken (onay bekleyenler dahil) yeni viewer onay penceresi açılmadan "meşgul" alır.
- Ekran yakalama paylaşılır: monitör başına tek yakalama (`ScreenFeed`), değişen karolar her oturuma dağıtılır; kodlayıcı,
  kalite ve geri basınç oturum başına (yavaş viewer diğerlerini bekletmez).
- Bant tüm izleyicileri listeler (ad + doğrulanmış anahtardan ID + izinler), satır başına **Bağlantıyı kes** ve
  **Hepsini kes**. Onay pencereleri sıraya girer; biri bağlıyken gelen istekte uyarı gösterilir.
- Denetim logu satırlarına `session` alanı eklendi. Core: `HostAgent.MaxSessions`, `ActiveSessions`,
  `DisconnectSession(id)`, `SessionInfo.PeerId`; iç `HostAgent.Sessions` / `FindSession` (S5-1/2/3 için).
- Viewer: birden fazla oturum açıkken araç çubuğunda **Oturumlar** geçiş düğmesi (ayrı pencereler; sekme değil —
  nedeni `ViewerSessions.cs`).
- Sınırlama: servis modu ve eski WinForms uygulaması tek oturumlu kalır.

### Eklendi (S5-1)
- Oturum içi **sohbet** (CHAT 0x60, iki yönlü, düz metin, ≤4000 karakter, hız sınırlı, yalnızca bellekte; diske/loga yazılmaz):
  viewer'da sağda açılır panel (okunmamış rozeti), host'ta bant düğmesi + odak çalmadan açılan sohbet penceresi. Gönderen adı
  ve oturuma özel gönderim (çoklu viewer hazırlığı).
- **Ekranda çizim** (ANNOTATE_STATE 0x61, ANNOTATE 0x62): kalem, ok, dikdörtgen, elips, solan lazer; geri al / temizle.
  Host'ta yakalanan monitörün üstünde saydam, tıklama geçirgen kaplama (yalnızca yarı saydam çizgi, bandın altında);
  host kullanıcısı banttan temizler veya izni (oturum başına) kapatır. Servis modunda kapalı.

### Eklendi (S5-2)
- İki yönlü dosya yöneticisi: viewer'da **Dosyalar** penceresi (bu bilgisayar | uzak bilgisayar + aktarım kuyruğu, iptal),
  host'tan dosya ve tüm klasör indirme, çoklu dosya/klasör gönderme ve sürükle-bırak. Yeni protokol kodları 0x47–0x4F
  (FS_LIST_REQ … FS_PERMS), FILE_OFFER'a isteğe bağlı `dir`. Ayrı **"Dosya alabilir"** izni (varsayılan kapalı, oturum
  sırasında açılıp kapatılabilir); bantta aktarım + "Durdur". Yol aşımı/bağlantı/gizli dosya korumaları, MotW, üzerine yazmama,
  denetim kaydı (yalnızca ad/boyut/yön). Bkz. docs/protocol.md §4.2.1, docs/threat-model.md §4.4c.

### Eklendi (S5-3: oturum araçları)
- Viewer araç çubuğunda **Oturum araçları**: kısayol gönder (Ctrl+Alt+Del, Win, Alt+Tab, Ctrl+Esc, Ctrl+Shift+Esc, Win+L kilitle, Win+R, Win+E, Win+D, PrtSc), "Sistem kısayollarını uzak bilgisayara gönder" (varsayılan kapalı; WH_KEYBOARD_LL yalnızca pencere öndeyken), ekran görüntüsünü PNG kaydet (yalnızca yerel), görüntü kalitesi (En iyi kalite / Dengeli / En hızlı → AIMD sınırları; kalite panelinde veri hızı), uzak sistem bilgisi (kopyala; seri no ve kullanıcı listesi yok), uzaktan yeniden başlatma (host'ta ayrı onay, katılımsızda yalnızca sahip izniyle, denetim kaydı; viewer "Yeniden başlatılıyor, bekleniyor…" gösterip kendiliğinden yeniden bağlanır). Protokol 0x70–0x77 (protocol.md §4.4).
- **Oturum geçmişi** sayfası (iki tarafta yerel JSON Lines, yalnızca meta veri; CSV dışa aktarma formül enjeksiyonuna karşı korumalı).
- Cihazlar › ⋯ › **Uyandır** (Wake-on-LAN; MAC host'un oturumda bildirdiğinden kaydedilir).
### Düzeltildi (S5-3)
- Servis modunda onay paneli iptal edildiğinde `ConsentCancel` bazen ajana gitmiyordu (panel açık kalıyordu): iptal bildirimi artık `catch` içinde gönderilir.
### Güvenlik (S4-4)
- Servis modunda en az yetki: SYSTEM'de çalışan WPF oturum ajanı (`FoxiDesk.exe --session-agent`) kaldırıldı ve ikiye
  ayrıldı — **yakalama ajanı** `FoxiDesk.Service.exe --session-capture` (SYSTEM, arayüzsüz, WPF'e başvurmaz; yalnızca
  giriş masaüstünü izleyen yakalama + SendInput) ve **arayüz ajanı** `FoxiDesk.exe --session-ui` (oturum açmış kullanıcının
  belirteciyle `WTSQueryUserToken` + `CreateProcessAsUser`; onay paneli, bant, bildirim alanı, pano). Arayüz kanalının ACL'i
  SYSTEM + yalnızca o kullanıcının SID'i; servis istemci pid + oturumunu doğrular. Kanal protokolü v2: HELLO'da rol, her rol
  yalnızca kendi mesajlarını gönderebilir (tür yükten önce denetlenir; kullanıcı kanalında büyük kare yok).
- Bant bekçisi: kullanıcı oturum açmışken arayüz süreci 30 sn bağlı değilse etkin oturum kesilir (bant gizlenerek oturum
  sürdürülemez). Oturum açma ekranında arayüz yok: onay reddedilir, katılımsız oturum sürer, bant kullanıcı oturum açınca görünür.
- Katılımsız erişim: izin listesinde olmayan cihaz PBKDF2 çalıştırılmadan hemen `unattended_denied` alır ve ortak kilit
  sayacına dokunmaz (sahibin erişimini kilitleyemez); bu denemeler cihaz SPKI'si başına bellekte sınırlı (1024, LRU) sayılır.
### Eklendi (S4-4)
- Servis modunda H.264: kodlayıcı servis sürecinde (Media Foundation), birleştirilmiş BGRA kare üzerinde; olmazsa JPEG.
- Servis kurulumu `.deps.json`'daki uydu kaynaklarını (`tr\*.resources.dll`) da kopyalar; Desktop/Service
  `SatelliteResourceLanguages=en;tr`.
### Eklendi
- S4-2 (Faz 5 servis modu + katılımsız erişim): `FoxiDesk.Service` (LocalSystem Windows servisi; makine kapsamlı CNG kimliği,
  LAN/relay HostAgent, `%ProgramData%` ayarları SYSTEM+Administrators ACL'li), kullanıcının konsol oturumunda SYSTEM olarak
  çalışan oturum ajanı (`FoxiDesk.exe --session-agent`: giriş masaüstünü izleyerek yakalama/girdi — oturum açma ekranı ve UAC —,
  onay paneli, her zaman bant), yalnızca SYSTEM'e açık named pipe + doğrulamalı kanal protokolü, Ctrl+Alt+Del (`SAS_REQ` 0x50,
  `caps.sas`, `SendSAS` + `SoftwareSASGeneration`), katılımsız erişim (`UNATTENDED_AUTH` 0x51; varsayılan kapalı, yönetici açar,
  izin listesi + PBKDF2 parola, üstel bekleme + 1 saat kilit, kalıcı sayaç, denetim kaydı), `--install-service` /
  `--uninstall-service` / `--unattended-admin`, Ayarlar › Güvenlik › Katılımsız erişim, onay panelinde "Bu cihaza katılımsız
  erişim izni ver" (işaretsiz), viewer'da "Katılımsız bağlan" ve etkin Ctrl+Alt+Del düğmesi; `docs/SERVIS-TEST.md`.
- Faz 0: repo iskeleti, protokol sözleşmesi, ADR 001–006, CI.
- Faz 1: Go relay sunucusu (host kaydı + imza kanıtı, kalıcı ID, eşleştirme, bayt aktarımı, hız sınırları, systemd birimi, testler ve fuzz).
- Go relay ↔ C# entegrasyon testi.
- FoxiDesk.Core: cihaz kimliği, güvenlik kodu, relay istemcisi (SPKI pin), iç TLS (TOFU), çerçeveleme/mesajlar, karo farkı + geri basınç, HostAgent/ViewerSession, bilinen cihazlar ve denetim logu; birim + uçtan uca testler (sahte relay).
- Faz 2–4 (Windows/arayüz): CNG cihaz kimliği, DXGI + GDI ekran yakalama, JPEG kodlayıcı, SendInput girdisi, pano senkronu; WinForms ana pencere, onay penceresi, her zaman görünen oturum bandı, viewer penceresi (fiziksel/metin klavye, AltGr, çoklu monitör), ayarlar, elle test listesi (`app/FoxiDesk.App/TESTING.md`).
- S1-1 (CI): `main` ve `faz/**` dallarında + PR'larda Go (vet, race testleri, govulncheck, fuzz duman testi), .NET Linux (kilitli restore, test, NuGet zafiyet taraması) ve Windows (çözümdeki tüm testler) işleri; push'ta indirilebilir `FoxiDesk-win-x64` (tek dosya exe) ve `foxidesk-relay` (linux/windows amd64) artifact'leri, `SHA256SUMS.txt` ile (14 gün). Eylemler commit SHA'sına sabit; Dependabot (actions, nuget, gomod) haftalık.
- S1-5: `docs/KURULUM.md` — derlemeden (CI artifact'leriyle) iki Windows VM'de test ortamı kurulumu: indirme ve SHA-256 doğrulama, relay'i evde başlatma, güvenlik duvarı, pin, ilk bağlantı, internet üzerinden test, sorun giderme tablosu, temizlik.
- S3-3 (Faz 8 güncelleme altyapısı): `tools/foxidesk-sign` (Go, yalnızca stdlib; ECDSA P-256 keygen/sign/verify/hash, anahtar git ağacına yazılmaz, 0600 zorunlu), Core `FoxiDesk.Core.Update` (imzalı manifest doğrulama, gömülü anahtar listesi + keyId döndürme, https ve boyut sınırları, SemVer, geri dönüş ve tekrar oynatma koruması, `minVersion` zorunlu işareti, boyut sınırlı + SHA-256 doğrulamalı indirme), App'te 24 saatte bir denetim ve "Yeni sürüm mevcut" şeridi (kurulum yok), CI'da araç testleri, `docs/release.md` (çevrimdışı anahtar, yayın, döndürme, sızıntı müdahalesi).
- S3-1 (Faz 6 kontrol düzlemi v1): `server/` (`foxidesk-server`, Go stdlib) — firma/teknisyen hesapları, PBKDF2 + zorunlu TOTP, IP/hesap kilidi, oturum + CSRF, Türkçe web konsolu, cihaz kaydı (kayıt kodu + PoP), 24 saatlik teknisyen sertifikası CA'sı (B-1 temeli), `admin` CLI, çok kiracılı rota matrisi testi, CI işi ve ikilileri; belge `docs/control-plane.md`.
- S3-2: Dosya aktarımı v1 (viewer → host): FILE_OFFER/ACCEPT/CHUNK/DONE/RESULT/CANCEL/ACK, 4 GiB sınırı, SHA-256 doğrulama, akış denetimi (1 MiB) ve düşük öncelikli parçalar (ekran/girdi aç kalmaz), dosya adı saldırılarına karşı ret (yol, `:`, ayrılmış ad, bidi), onayda "Dosya gönderebilir" (varsayılan kapalı), `İndirilenler\<Ürün>` + `.part` → yeniden adlandırma (üzerine yazmaz) + Mark-of-the-Web, viewer'da sürükle-bırak/ilerleme/iptal, denetim kaydı (`file_received`/`file_rejected`).
- Yerel ağ modu (sunucusuz): relay ayarlı değilse varsayılan; cihaz anahtarından türetilen, TLS ile doğrulanan 9 haneli ID; TCP 45000 doğrudan iç TLS (hız/eşzamanlılık sınırları); UDP 45100 keşfi (adsız duyuru + sorgu); "Ağdaki cihazlar" listesi ve ID/IP ile bağlanma; `docs/protocol.md` §5, `docs/HIZLI-TEST.md`.
- S3-11 (WPF `FoxiDesk.Desktop` cilası): `--layout-report` düzen öz denetimi (kırpılan/taşan metin, üst üste binme, WCAG
  karşıtlığı, belirteç dışı boyutlar) ve CI'da rapor; Cihazlar "⋯" menüsü (Yeniden adlandır, ID'yi kopyala, Listeden kaldır);
  "Ağ bağlantısı yok" ve "Otomatik bulma kısıtlı" durumları; oturum bandında yuvarlak alt köşeler (pencere bölgesi, bant opak
  kalır); viewer'da Mica araç çubuğu, paylaşılan düğme stilleri, temalı açılır listeler ve dar pencerede "⋯" taşma menüsü;
  ikinci kopya ilk kurulum sihirbazını da öne getirir; çıkışta/çökmede bildirim alanı simgesi kaldırılır; görünüm modeli testleri.
  `docs/HIZLI-TEST.md` artık `FoxiDesk-Desktop-win-x64` (`FoxiDesk.exe`) ile.
- S3-12: Viewer araç çubuğu 640/760 px'te sığar; Windows ağı "Ortak" ise yerel ağ modunda uyarı ve ağ ayarlarına kısayol.
- S4-1 (Faz 7 performans): H.264 video — HELLO `caps.codecs` pazarlığı (eski uçlar JPEG ile çalışmaya devam eder),
  VIDEO_CONFIG/VIDEO_FRAME/KEYFRAME_REQ (0x16–0x18), Media Foundation kodlayıcı (donanım → yazılım yedeği, asenkron MFT desteği,
  düşük gecikme/CBR/GOP 2 sn) ve WPF viewer'da MF çözücü (ağ iş parçacığında); hibrit netlik (durgun ekranda yüksek kaliteli JPEG
  karolar videonun üstüne); uyarlanabilir kalite (AIMD: bit hızı 1–20 Mbit/sn, fps 5–30, JPEG 40–85); PING/PONG ile RTT ölçümü
  (`ViewerSession.RoundTripTime`); kalite çipinde gecikme ms + kare hızı + kodek ("H.264 (donanım/yazılım)" / "JPEG").
  Kodlayıcı yoksa veya bozulursa oturum JPEG karolara düşer. `FOXIDESK_VIDEO=jpeg|software` sorun giderme anahtarı.

### Güvenlik (S1-4)
- Tehdit modeli (STRIDE) ve güvenlik kontrol listesi: `docs/threat-model.md`, `docs/security-checklist.md`.
- Düzeltildi: iç ve dış TLS'te karşı tarafın sertifikasındaki AIA adresi indiriliyordu (ID'yi bilen herkes onaysız olarak host'a ağ isteği yaptırabiliyordu) → çevrimdışı zincir politikası; yalnızca tam ECDSA P-256 eğrisi kabul; el sıkışması sonrası sertifika yeniden doğrulaması; TLS renegotiation/resumption kapalı; viewer'da JPEG boyut bombası denetimi; ad temizleme sertleştirmesi; relay'de yeni ID oluşturma hız sınırları ve toplam bağlantı tavanı. Açık: güvenlik kodunun ilk bağlantıda kötü niyetli relay'e karşı zayıflığı (B-1), viewer panosunun otomatik paylaşımı (W-1).
- S1-3 (Windows düzeltmeleri): UAC/kilit ekranında DXGI artık kalıcı olarak GDI'ye düşmüyor (geçici hatalar sayılmıyor, sürücü sıfırlamasında aygıt yeniden oluşturuluyor, GDI'deyken ~3 sn'de bir DXGI yeniden deneniyor); çözünürlük/DPI/monitör değişince SCREEN_INFO yeniden gönderiliyor ve fare eşlemesi güncelleniyor; yalnızca imleç güncellemesi boş tam kare göndermiyor; PrintScreen, NumLock/Pause ve birleşmeyen ölü tuş düzeltildi; pano yalnızca izinli oturumda izleniyor ve parola yöneticisi işaretlerine uyuyor; onay penceresi yarışları ve dış iptalin ret sayılması giderildi; Windows kapanışı engellenmiyor; 150–200% DPI ölçekleme, yazı tipi/CTS sızıntıları, Sığdır modu dikişleri ve yerel imleç düzeltildi.
- Güvenlik incelemesi arayüz bulguları (W-1, W-3–W-7): viewer panosu yalnızca "Panoyu paylaş" anahtarıyla (her oturumda kapalı); onayda "Kontrol" varsayılan kapalı; oturum bandı her monitörde; karşı tarafın adındaki `&` olduğu gibi gösteriliyor; varsayılan görünen ad boş (ad yoksa ID gösterilir); denetim logu `%LocalAppData%` altında.
- S1-6: Windows/SChannel TLS testleri doğru ölçüyor (Go saldırgan eşi); üründe açık bulunmadı.
- S1-8: Host relay bağlantı hataları arayüzde ve app.log'da görünür (`HostAgent.LastError`, `ConnectionError`, `unreachable` kodu, `CoreDiagnostics`).
### Düzeltildi
- S3-10 (kararsız testler): host, viewer'ın CONSENT'ten hemen sonra gönderdiği dosya teklifini/girdiyi bazen "izin yok" sayıyordu (izinler CONSENT yazıldıktan sonra etkinleşiyordu); Linux'ta TLS kapatma hatası oturum sonu temizliğini (kısmi dosya silme, `end` denetim kaydı, `SessionEnded`) atlatabiliyordu; `WinClipboard.SetText` pano iş parçacığı geç açılırsa yazımı sessizce düşürüyordu; relay, host'u "registered" yazdıktan sonra yayımladığı için hemen gelen bağlantı "offline" alabiliyordu. Testler duvar saati beklemeleri yerine koşul/sayaç/bayt ölçütü kullanıyor; pano testi paralel koşmuyor.
- Relay Windows'ta `ids.json` klasör fsync'i yüzünden ID atayamıyordu.
- Oturum kapanırken yarıda kesilen yazma yüzünden CLOSE gönderilemiyor, karşı taraf `connection_lost` görüyordu.
