# FoxiDesk Ar-Ge: Hız ve Akıcılık Araştırması

**Hazırlayan:** Ar-Ge / performans araştırmacısı · **Tarih:** 2026-12-06
**İncelenen kod:** `/home/user/foxidesk`. İstenen dal `faz/3-urun` idi, ama çalışma kopyasında `faz/ci-s5-all` açıktı (son commit `2da0052`). Tüm `dosya:satır` atıfları bu dala göredir. Repoda değişiklik yapılmadı.
**Ölçüm durumu:** Bu raporda **hiçbir sayı ölçülmedi**. CI'da GPU yok, gerçek Windows makinesi de yok. "~" ile verilen her ms/fps değeri koddan ve genel bilgiden yapılmış **tahmindir**. Bu yüzden ilk sprint ölçümle başlıyor.
**Kaynaklar hakkında:** Bu oturumda learn.microsoft.com ve parsec.app sayfaları doğrudan açılamadı (ağ izni yok). Bu kaynaklardan gelen bilgiler web arama özetlerine dayanır. Doğrulanması gerekenler ⚠️ ile işaretli.

---

## 1. Yönetici özeti (sade dil)

1. **Bugün neredeyiz?** Temel doğru kuruldu: ekran DXGI ile yakalanıyor, H.264 (donanım varsa donanımla) kullanılıyor, bağlantı yavaşlayınca kalite otomatik düşüyor ve durgun ekranda yazı JPEG ile netleşiyor. Ama hat **"tek tek, sırayla"** çalışıyor. Her aşama bir öncekini bekliyor ve görüntü sık sık GPU ile işlemci arasında kopyalanıyor.
2. **AnyDesk'e göre (tahmin):** AnyDesk 60 kare/sn ve "16 ms altı" gecikme olduğunu söylüyor. Bunlar şirketin kendi iddiası ve bağımsız olarak doğrulanmadı. FoxiDesk'te kare hızı **30 ile sınırlı**. İnternette relay üzerinden kare hızını asıl sınırlayan şey ağ gecikmesi: yolda en fazla **2 onaysız kare** olabiliyor. Bu yüzden 100 ms gidiş-dönüşte en fazla ~15–20 kare/sn alınır. Kabaca, AnyDesk'ten LAN'da ~2 kat, internette ~2–3 kat geride olduğumuz tahmin ediliyor. Bu tahmin ölçülmeli.
3. **Fare imleci gecikmeli hissettiriyor:** Teknisyenin kendi imleci gizleniyor. Görünen imleç, karşıdan gelen konuma göre çiziliyor. Bu yüzden imleç her zaman bir tam gidiş-dönüş geride kalıyor. AnyDesk ve RDP imleci yerelde çizer. **En ucuz ve en çok hissedilen kazanım bu.**
4. **Her 2 saniyede bir "tam kare" gönderiliyor.** TCP veri kaybetmediği için buna gerek yok. Bu büyük kareler ağı tıkıyor ve kalite denetleyicisi kaliteyi gereksiz yere düşürüyor.
5. **Viewer tarafı ağır:** Video yazılımla çözülüyor (ekran kartı kullanılmıyor). Renk dönüşümü işlemcide yapılıyor. Her karede ~8 MB yeni bellek ayrılıyor, bu da takılmalara yol açar. Ağdan okuma da ekrana çizim bitene kadar bekliyor.
6. **İlk 3 hamle:** (a) Ölçmeye başla: Ctrl+Shift+D metrik paneli ve gecikme test deseni. (b) Hızlı ayarlar: imleci yerelde çiz, periyodik anahtar kareyi kaldır, kodlayıcıdaki 15 ms'lik uyku gecikmesini gider, 2 karelik pencereyi uyarlanabilir yap, 60 kare/sn'yi aç. (c) Viewer'ı boru hattına çevir: çözme ayrı iş parçacığında, ekran kartıyla çözme, bellek havuzu.
7. **Büyük işler sonra (aylar):** Tüm görüntüyü ekran kartında tutan sıfır kopya hat, D3D11 ile çizim, UDP/QUIC taşıma. QUIC, TLS 1.3 kullandığı için kendi kripto kuralımıza uyar. Ancak .NET'te **yalnızca Windows 11 / Server 2022'de** yerleşik çalışır. Windows 10 için TCP her zaman yedek olarak kalmalı.
8. **Yeni paket gerekmiyor.** Önerilerin hepsi Windows ve .NET'in kendi parçalarıyla (Media Foundation, D3D11, Winsock, System.Net.Quic) ve zaten onaylı CsWin32 ile yapılabilir. QUIC'i Windows 10'a taşımak istenirse ayrı bir msquic dağıtımı gerekir. Bu da ADR ve ürün sahibi onayı demektir.

---

## 2. Mevcut boru hattı

```mermaid
flowchart LR
  subgraph HOST
    A[DXGI AcquireNextFrame<br/>vsync bekler] --> B[CopyResource tam doku<br/>+ Map, eşzamanlı]
    B --> C[CPU: kirli satırları _buffer'a]
    C --> D[TileDiffer: karşılaştır + _prev'e kopya<br/>YAZMA kilidi]
    D --> E[Oturum iş parçacığı: OKUMA kilidi<br/>BGRA→NV12 tam kare CPU]
    E --> F[MF H.264 MFT<br/>sistem belleği, Sleep 1 yoklaması]
    F --> G[byte[] birleştir → iç TLS → dış TLS]
  end
  G --> R[Relay Go<br/>TLS sonlandır, 32 KiB kopya] --> H
  subgraph VIEWER
    H[dış TLS → iç TLS → çerçeve] --> I[Ağ iş parçacığında<br/>MF yazılım çözücü]
    I --> J[NV12→BGRA CPU<br/>yeni 8 MB byte[]]
    J --> K[Karo farkı hesapla]
    K --> L[UI'ya InvokeAsync + Wait<br/>WriteableBitmap kopya]
    L --> M[WPF render iş parçacığı → GPU yükleme → DWM]
    L --> N[ACK gönder]
  end
  N -. geri basınç: en fazla 2 kare uçuşta .-> E
```

### 2.1 Aşama aşama gecikme bütçesi (1080p, tahmini)

| Aşama | Şu an (tahmin) | Hedef | Kod / neden |
|---|---|---|---|
| Yakalama bekleme (kompozisyon) | 0–16,7 ms | 0–16,7 ms (değişmez) | DWM 60 Hz |
| GPU→CPU kopya + Map | 2–6 ms (tam doku, eşzamanlı Map) | 0 (sıfır kopya) veya ~1 ms | `DxgiScreenCapturer.cs:279-309`: her karede `CopyResource` ile tüm doku, ardından hemen `Map` (GPU'yu bekler). `ReleaseFrame` kopya bitince çağrılıyor (`:339`) |
| Karo farkı | 1–5 ms | <1 ms | `TileDiffer.cs:105-123`: kirli karolar satır satır karşılaştırılıp kopyalanıyor. Yazma kilidi altında (`ScreenFeed.cs:307-333`) |
| BGRA→NV12 | 3–8 ms, **her karede tam ekran** | 0 (GPU) / ~1 ms (artımlı) | `MfH264Encoder.cs:241-252`. Her karede yeni MF örneği ayrılıyor. Y vektörlü, UV skaler (`Nv12Converter.cs:1-40`) |
| Kodlama (donanım) | 3–8 ms + **0–31 ms uyku hatası** | 3–6 ms | `MfH264Encoder.cs:290-309`: asenkron MFT `Thread.Sleep(1)` ile yoklanıyor. Windows'ta `timeBeginPeriod` yoksa Sleep(1) ≈ 15,6 ms sürer. Repoda `timeBeginPeriod` hiç yok |
| Kodlama (yazılım, MS MFT) | 15–40 ms | aynı (yedek) | `MfVideoEncoderFactory.cs:79` |
| Kilit etkisi | kodlama süresi kadar yakalama bekler | 0 | Kodlama okuma kilidi altında (`HostSession.cs:571`), yakalayıcı yazma kilidini bekliyor |
| Seri hâle getirme (kare boyutu ÷ hat hızı) | P-kare 30–80 KB @10 Mbit ≈ 25–65 ms. **I-kare 200–400 KB ≈ 160–320 ms** | P ≈ 10–30 ms, periyodik I yok | GOP 2 sn (`VideoContracts.cs:21`, `MfH264Encoder.cs:99`) |
| Ağ (relay) | RTT/2 + relay sıçraması | doğrudan bağlantıda yalnızca RTT/2 | relay TLS sonlandırır ve kopyalar (`relay/internal/server/pipe.go:11,94`) |
| Çözme (viewer) | 5–15 ms (yazılım) | 1–3 ms (DXVA) | `MfH264Decoder.cs:31` `IsHardware => false`, `:304` `hardware: false` |
| NV12→BGRA + 8 MB ayırma | 3–8 ms + GC duraklamaları | 0 (GPU) | `MfH264Decoder.cs:233-234` her karede `new byte[w*h*4]` (LOH) |
| Değişen karo hesabı | 2–5 ms | 0 | `VideoPresenter.ChangedRects` tam kare tarar |
| UI kopya + WPF + DWM | 1 kopya + 1–2 vsync (17–33 ms) | flip-model swapchain: ≤1 vsync | `RemoteSurface.cs:303-345`, `Marshal.Copy` satır satır, ardından WPF GPU yüklemesi |
| İmleç | **+1 RTT + yakalama** | 0 (yerel çizim) | `RemoteSurface.cs:451-470`: imleç host'tan gelen konuma çiziliyor, yerel imleç gizli |

**Toplam tahmin (camdan cama):** LAN'da donanım kodlayıcıyla **~60–110 ms**. İnternette relay ile, 60 ms RTT'de **~150–250 ms** ve I-kare anlarında takılmalar. **Hedef:** LAN < 50 ms, internet ≈ RTT + 40 ms.

### 2.2 Tespit edilen darboğazlar (önem sırasıyla)

1. **Sabit 2 karelik pencere (durdur-bekle).** `Timings.cs:33` `MaxUnackedFrames = 2`, `HostSession.cs:641-645`. Viewer ACK'ı ancak çözme **ve** UI çizimi bitince gönderiyor (`ViewerViewModel.cs:635-641`, `ViewerSession.cs:204-210`, `RemoteSurface.cs:309-310` `op.Wait(2 sn)`). Bu yüzden kare hızı ≤ 2 / (RTT + aktarım + viewer işlem süresi) olur. Örnek: RTT 80 ms + 20 + 25 → ~16 kare/sn. PLAN Faz 7'nin "10 Mbit'te ≥ 20 fps" ölçütü bu yüzden sınırda kalıyor.
2. **Kare hızı tavanı 30.** `AdaptiveQuality.cs:16`. Kodlayıcı kare hızı da oluşturulurken sabitleniyor (`MfH264Encoder.cs:57,142`).
3. **Periyodik I-kare (GOP 2 sn) ve takılma sonrası zorunlu I-kare** (`HostSession.Video.cs:147-148`, `Timings.cs:46`). TCP güvenilir olduğu için referans zinciri bozulmaz. Bu I-kareler yalnızca anlık yük patlaması üretir. Patlama AIMD'ye "tıkanıklık" gibi görünür ve bit hızı yarıya iner (`AdaptiveQuality.cs:166-171,226-235`).
4. **Asenkron MFT'de `Thread.Sleep(1)` yoklaması** (`MfH264Encoder.cs:296,308`). Varsayılan zamanlayıcı çözünürlüğünde her uyku ~15,6 ms sürer [timeBeginPeriod]. Donanım kodlayıcı (Intel/NVIDIA/AMD MFT'leri asenkrondur) en çok etkilenen yol. ⚠️ Gerçek makinede ölçülmeli.
5. **İmleç uzak konumdan çiziliyor.** Hissedilen en büyük gecikme bu (yukarıdaki tabloya bakın).
6. **Viewer'da her şey ağ iş parçacığında ve sırayla.** Çözme, renk dönüşümü, fark hesabı ve UI beklemesi bitene kadar soket okunmuyor. PONG ölçümü de bu gecikmeye karışıyor. Ayrıca her karede 8 MB ayrılıyor: 30 kare/sn'de ~240 MB/s LOH ayırması, yani Gen2 GC takılmaları.
7. **Tam kare CPU renk dönüşümü ve kopyalar.** Ekranın %1'i değişse de 1080p'nin tamamı NV12'ye çevriliyor (`MfH264Encoder.cs:252`). 4K'da maliyet 4 kat.
8. **Satır başı engelleme (HOL).** Tek TCP akışında CURSOR, PONG ve video aynı kuyrukta. 300 KB'lık bir I-kare 10 Mbit'te imleç güncellemesini ~240 ms geciktirir. Öncelik yalnızca dosya parçaları için var (`PeerConnection.cs:96-98`).
9. **Kodlayıcı ayarları eksik:** VBV/HRD tampon boyutu verilmiyor, `CODECAPI_AVScenarioInfo` (ekran uzaktan erişimi senaryosu) ⚠️ ayarlanmıyor, profil "main" (`MfH264Encoder.cs:96-108`). "High" profilin 8×8 dönüşümü yazıda daha iyi sonuç verir ⚠️. NVIDIA forumunda bildirilen "fps sınırlanınca NVENC MFT gecikmesi artıyor" sorunu da bizim kare hızı sınırlı kullanımımıza uyuyor [nv-mft] ⚠️.
10. **Doğrudan bağlantı yalnızca LAN modunda var.** İnternette her şey relay'den geçiyor: TLS içinde TLS, relay'de ek sıçrama, işletme maliyeti. Bkz. YOL-HARİTASI §7.3.

**İyi olanlar:** `NoDelay = true` (Nagle kapalı, `RelayConnection.cs:49`, `ViewerConnector.cs:129`, `HostAgent.Lan.cs:181`). Kirli ve taşıma dikdörtgenleri kullanılıyor. Geri basınç "en yeni ekranı gönder" mantığıyla çalışıyor (eski kareler birikmiyor). B-kare yok, düşük gecikme modu açık. Fare hareketi 8 ms'de birleştiriliyor (`SurfaceMath.cs:79`). Hibrit JPEG netleştirme, RDP'nin "karışık mod" fikrine benziyor ve iyi bir fikir.

---

## 3. Rakipler ne yapıyor (kısa, kaynaklı)

| Ürün | Bilinenler | Bizim için ders |
|---|---|---|
| **AnyDesk (DeskRT)** | Kendi kodeği. 60 kare/sn, "<16 ms" ve "~100 kB/s" iddiası [anydesk-perf]. Bu rakamlar bağımsız olarak doğrulanmadı. Ekranın değişen bölgesine odaklandığı söyleniyor. | 60 kare/sn ve düşük bant genişliği beklenti çıtası. Ofis kullanımında durgun ekranda bant ≈ 0 olmalı. |
| **Parsec** | Yakalama → kodlama → gönderme → çözme → çizim. Ham kare **hiç sistem belleğine inmiyor** (GPU'da sıfır kopya). Kendi güvenilir UDP protokolü ("BUD"). LAN'da ~7 ms ek gecikme iddiası [parsec-blog][parsec-ov]. | Sıfır kopya GPU hattı ve UDP. |
| **Moonlight/Sunshine** | RTSP ile pazarlık, UDP üzerinde RTP, FEC paketleri, NVENC/AMF/QSV [sunshine]. | FEC + UDP. Kodlayıcıda "düşük gecikme, yüksek performans" ön ayarı. |
| **Microsoft RDP** | AVC420/AVC444 (4:4:4 iki 4:2:0 akışla taşınıyor) [rdpegfx][avc444]. Karışık mod: yazı farklı, video farklı kodlanıyor. Tam ekran video modu metinde daha kötü [avd-enc]. UDP taşıma: güvenilir ve kayıplı modlar + FEC [rdpeudp]. Shortpath: güvenilir UDP üzerinde TLS, URCP hız denetimi [shortpath]. | Hibrit mod doğru yön. 4:4:4 yazı için önemli. UDP üzerinde TLS mümkün ve uygulanmış. |
| **Chrome Remote Desktop / WebRTC** | GCC: gecikme tabanlı ve kayıp tabanlı denetleyici, taşıma geneli geri bildirim, **pacing** [gcc]. Ekran paylaşımında 4:2:0 alt örnekleme yazıyı bozuyor [multi]. Chromium hedefi: düşük gecikme ve net yazı [chromium-cast]. | ACK'a dayalı AIMD'yi gecikme eğimi (delay-gradient) ve pacing ile güçlendirmek. |
| **RustDesk** (yalnızca fikir, AGPL, kod kopyalanmaz) | Kimlik sunucusu + relay ayrımı, TCP/UDP delik açma, başarısız olursa relay [rustdesk]. | Bizim §7.3 planıyla aynı yön. |

**Donanım gerçeği (2020–2026 ofis bilgisayarı):** H.264 4:2:0 kodlama ve çözme neredeyse her yerde var (Intel iGPU Gen9+, NVIDIA, AMD). **H.264 4:4:4 kodlamayı** NVENC destekliyor, ama NVDEC H.264 4:4:4'ü **çözemiyor** [nv-appnote][nvdec444]. Intel Arc, HEVC (ve AVC) için "Screen Content Coding" listeliyor, AV1 için listelemiyor [intel-arc][onevpl]. AV1'in IBC/palet araçları var [av1-scc], ama donanım kodlayıcılarda bu araçların açık olduğu doğrulanmadı. **Sonuç:** 4:4:4/SCC yalnızca "varsa kullan" seçeneği olmalı. Ana yol H.264 4:2:0 + hibrit JPEG netleştirme olarak kalmalı.

---

## 4. İyileştirme yol haritası

Sütunlar: **Zorluk** S ≤ 2 gün, M ≤ 2 hafta, L > 2 hafta. **Bağımlılık:** "yerleşik" = Windows/.NET parçası veya onaylı CsWin32. **Güvenlik:** PLAN §5 açısından etkisi.

### 4.1 Hızlı kazanımlar (her biri ≤ 1–2 gün)

| ID | İyileştirme | Beklenen kazanım | Zorluk | Risk | Bağımlılık | Güvenlik etkisi |
|---|---|---|---|---|---|---|
| Q1 | **Yerel imleç çizimi:** denetim açıkken uzak imleç şekli yerel fare konumunda çizilir. Host'tan gelen konum yalnızca imleç programla taşındığında kullanılır. | İmleçte **−1 RTT** (en çok hissedilen) | S | Uzak uygulama imleci kendisi taşırsa kısa sapma | yerleşik | yok |
| Q2 | **Periyodik I-kareyi kaldır:** GOP = sonsuz (veya 60 sn). I-kare yalnızca başlangıçta, monitör değişince ve KEYFRAME_REQ geldiğinde. "Takılmadan sonra I-kare" kaldırılır (`HostSession.Video.cs:147`). | Bant patlaması yok. AIMD gereksiz yarılamıyor. Akıcılık artıyor | S | Bazı MFT'ler GOP=0'ı kabul etmeyebilir → 600 sn gibi büyük bir değer kullanılır | yerleşik | yok |
| Q3 | **Kodlayıcıda olaya dayalı bekleme:** `GetEvent(NO_WAIT)` + `Sleep(1)` yerine engelleyici `GetEvent` (kodlayıcıya ayrılmış iş parçacığında) veya `BeginGetEvent` geri çağrısı. Geçici çözüm olarak oturum boyunca `timeBeginPeriod(1)`/`timeEndPeriod` (Win10 2004+ süreç başına) [timeBeginPeriod]. | Kodlamada **0–30 ms** azalma (donanım yolu) | S | timeBeginPeriod güç tüketimini biraz artırır, yalnızca oturum süresince açık kalmalı | yerleşik | yok |
| Q4 | **Uyarlanabilir uçuş penceresi:** sabit 2 kare yerine bayt/zaman tabanlı pencere: "uçuştaki veri ≤ hedef bit hızı × (taban RTT + 50 ms)", en az 2 ve en fazla 8 kare. | İnternette fps **~2 kat** (RTT sınırı kalkar) | S–M | Pencere büyürse kuyruk gecikmesi artar. AIMD'nin 150 ms eşiği bunu sınırlar. Testlerle doğrulanmalı | yerleşik | yok |
| Q5 | **Erken ACK:** viewer ACK'ı kare **alınınca** (çözmeden önce) gönderir. Çizim için ayrı bir "son çizilen kare" sayacı tutulur. Geri basınç viewer'ın çözme kuyruğuna taşınır (aşağıdaki M2). | Döngüden 20–40 ms çıkıyor | S (M2 ile birlikte) | Viewer yavaşsa kuyruk birikir. "Kuyruk > 2 ise ACK'ı geciktir" kuralı gerekir | yerleşik | yok |
| Q6 | **60 kare/sn tavanı:** donanım kodlayıcı + LAN/düşük RTT'de MaxFps 60. Kodlayıcıya da 60 bildirilir (`MF_MT_FRAME_RATE`). | Kaydırma ve sürüklemede akıcılık | S | Yazılım kodlayıcıda CPU yükü → yalnızca donanımda | yerleşik | yok |
| Q7 | **Kodlayıcı ayarları:** `CODECAPI_AVEncCommonBufferSize` ≈ 1–2 karelik bit, `CODECAPI_AVScenarioInfo = DisplayRemoting` ⚠️, High profil denemesi (olmazsa main), slice ayarı. Her biri "desteklenmezse sessizce geç" mantığıyla. | Kare boyutu daha düzgün → kuyruk gecikmesi daha az, yazı biraz daha net | S | Sürücüden sürücüye farklılık → donanım matrisi testi gerekir | yerleşik | yok |
| Q8 | **Bellek havuzu:** viewer'da çözülmüş BGRA (veya NV12) tamponları için 2–3 tamponluk havuz. Host'ta MF girdi örneği yeniden kullanılır. | GC takılmaları kalkar, 1–3 ms kazanç | S | Tampon ömrü (UI hâlâ okurken yeniden yazma) → kilitli ve sayaçlı devir teslim | yerleşik | yok |
| Q9 | **Artımlı NV12:** host kalıcı bir NV12 tamponu tutar. Yalnızca değişen karoları (64 hizalı, çift) dönüştürür. | 1080p'de 3–8 ms → <1 ms (az değişimde). 4K'da çok daha fazla | S | Kenar hizalama hataları → mevcut Linux testleri genişletilmeli | yerleşik | yok |
| Q10 | **Yakalamada kopyayı azalt:** `CopyResource` yerine kirli dikdörtgenlerde `CopySubresourceRegion`. `ReleaseFrame`'i CPU kopyasından önce çağırmak için iki staging dokusuyla dönüşümlü kullanım. Map'i bir sonraki turda yapmak. | 1–4 ms. Yakalama boru hattı akıcılaşır | S–M | Map'te bir kare gecikme ile çift tampon arasında denge kurulmalı | yerleşik | yok |

### 4.2 Orta vadeli (1–3 hafta)

| ID | İyileştirme | Beklenen kazanım | Zorluk | Risk | Bağımlılık | Güvenlik |
|---|---|---|---|---|---|---|
| M1 | **Ölçüm altyapısı + Ctrl+Shift+D paneli** (YOL-HARİTASI §7.4): host aşama süreleri (yakala→kodla→gönder), viewer aşamaları (al→çöz→çiz), fps, bit hızı, düşen kare, uçuştaki kare, RTT, kodlayıcı türü, bağlantı türü. Host süreleri iç TLS içinde yeni bir `VIDEO_STATS` mesajıyla gönderilir. | Karar verebilmek için şart | M | Protokol değişikliği → `docs/protocol.md` güncellenir | yerleşik | Yalnızca sayılar. Relay görmez (iç TLS). Ekran içeriği yok. |
| M2 | **Viewer boru hattı:** okuma iş parçacığı → çözme iş parçacığı (sıra korunur) → "yalnızca en son kare çizilir" kuralı (çözme atlanamaz, çizim atlanabilir). UI'ı beklemeden `CompositionTarget.Rendering` ile çizim. | 10–30 ms + daha düzgün kare temposu | M | Yarış durumları → testler gerekir | yerleşik | yok |
| M3 | **Viewer'da donanımla çözme (DXVA/D3D11VA):** `MF_SA_D3D11_AWARE` + `MFT_MESSAGE_SET_D3D_MANAGER` ile D3D11 çözücü [mf-d3d11-dec]. Ardından NV12→BGRA GPU'da (video işlemcisi veya shader). WPF ile kalınırsa bir okuma (readback) gerekir, tam kazanç M5 ile gelir. | Çözmede 5–15 ms → 1–3 ms. CPU yükü azalır | M | Sürücü hataları → yazılım yedeği kalmalı | yerleşik (CsWin32 + MF/D3D11) | Çözücü saldırı yüzeyi aynı kalır. Boyut denetimleri korunmalı |
| M4 | **HOL azaltma:** büyük video karesini ≤ 64 KB parçalara bölmek. Arada CURSOR/PONG/girdi gidebilsin diye yüksek öncelikli kuyruk. Windows'ta **ISB** (`SIO_IDEAL_SEND_BACKLOG_QUERY/CHANGE`) ile soket gönderme tamponunu RTT×bant genişliği ölçüsünde tutmak ⚠️ (bu oturumda belgesi doğrulanmadı). | İmleç ve PONG gecikmesinde I-kare anında 100+ ms azalma | M | Protokol değişir (parçalı kare) → sürüm pazarlığı | yerleşik | Yeni sınırlar fuzz testine eklenmeli |
| M5 | **D3D11 flip-model swapchain ile çizim** (HwndHost alt penceresi, `FLIP_DISCARD`, waitable, gecikme 1) [flip][waitable]. | WPF+DWM'nin 1–2 vsync'i → ≤1 vsync (8–17 ms) | M–L | **Airspace sorunu:** ek açıklama katmanı, araç çubuğu ve imleç WPF'de kalamaz. Ayrı katman penceresi veya D3D'de çizim gerekir. D3DImage yalnızca D3D9 yüzeyi alır ve ek kopya getirir [wpf-d3d9] | yerleşik | yok |
| M6 | **Gecikme eğimi tabanlı hız denetimi:** AIMD'ye GCC benzeri bir "gecikme artış eğimi" dedektörü ve kare temposu (pacing) eklemek [gcc]. Hem ACK hem VIDEO_STATS verisi kullanılır. | Zayıf ağda daha az titreme, daha hızlı toparlanma | M | Ayar güçlüğü → ağ simülasyonu testleri gerekir | yerleşik | yok |
| M7 | **Hibrit netleştirmenin ayarı:** 1 sn → 300–500 ms denemesi. Önce imlecin etrafındaki karolar ve yazı yoğun karolar. Yenileme bütçesi bit hızının %20'siyle sınırlı. | Yazı daha hızlı netleşir | S–M | Bant patlaması → bütçe gerekir | yerleşik | yok |
| M8 | **İnternette doğrudan TCP** (YOL-HARİTASI §7.3 madde 2, eşzamanlı açma). | Relay sıçraması kalkar (bölgeye göre 10–60 ms), relay maliyeti düşer | M–L | Başarı oranı ~%60–70 (plan tahmini) | yerleşik (Go stdlib + .NET) | Aynı iç TLS ve pinler. Relay yalnızca adres meta verisi görür |

### 4.3 Büyük mimari (1–3 ay)

| ID | İyileştirme | Beklenen kazanım | Zorluk | Risk | Bağımlılık | Güvenlik |
|---|---|---|---|---|---|---|
| L1 | **Sıfır kopya GPU hattı (host):** DXGI dokusu → `ID3D11VideoProcessor` ile BGRA→NV12 (GPU) → `IMFDXGIDeviceManager` + `MFCreateDXGISurfaceBuffer` ile donanım MFT [d3d-mgr][ffmpeg-mfenc]. Hibrit JPEG için CPU'ya yalnızca kirli karolar ve yalnızca durgunlukta, asenkron okunur. | Host CPU yükü %70+ azalır. Yakalama→kodlama 2–5 ms. 4K60 mümkün olur | L | Bazı Intel QSV MFT'leri D3D yöneticisini reddediyor [qsv-fail] → CPU yoluna yedek. **Servis modu:** yakalama ajanı ile servis süreci ayrı (S4-4). GPU dokusunu süreçler arası paylaşmak (paylaşılan NT handle) veya kodlamayı ajana taşımak gerekir. İkincisi en az yetki tasarımını etkiler → güvenlik incelemesi | yerleşik | Servis modundaki süreç ayrımı korunmalı. ADR gerekir |
| L2 | **QUIC taşıma (System.Net.Quic):** video, girdi ve imleç ayrı akışlarda (akışlar arası HOL yok). TLS 1.3 standart, aynı cihaz sertifikaları ve SPKI pinleri. | Kayıplı Wi-Fi/4G'de çok daha az takılma. Bağlantı göçü | L | **.NET'te yerleşik destek yalnızca Windows 11 / Server 2022+** [quic-net][msquic-plat]. Windows 10'da TCP yedeği zorunlu. Güvenilmez datagram API'sinin System.Net.Quic'te olmadığı düşünülüyor ⚠️. Relay'in TLS'i sonlandırmadan **UDP yönlendirici** olması gerekir (Go stdlib ile yapılabilir) | yerleşik (Win11). Win10 için msquic dağıtımı = **ADR + onay** | ADR-001 güncellenir: "iç kanal TLS 1.3 (QUIC)". Kendi kriptomuz yok. Relay içerik görmez. UDP yönlendiricide yansıtma/amplifikasyon sınırları ve token ile tahsis gerekir |
| L3 | **UDP + DTLS** | — | — | .NET'te yerleşik DTLS yok → ya yeni paket ya da kendi protokolümüz. **Önerilmez** (PLAN §5 / ADR-001) | yeni bağımlılık | Kural ihlali riski |
| L4 | **FEC / seçici yeniden gönderim** (L2 üzerinde, QUIC datagram gelirse). | Kayıplı ağda düzgünlük | L | L2'ye bağlı | — | FEC kendi başına kripto değil. Şifreleme QUIC'te kalır |
| L5 | **Ekran içeriğine uygun kodlama:** cihazda varsa HEVC 4:4:4 / SCC veya AVC444 benzeri iki akış. Yoksa hibrit JPEG. | Yazıda keskinlik, aynı bit hızında daha az bant | L | Donanım desteği dağınık (NVDEC H.264 4:4:4 çözemiyor [nvdec444]). HEVC lisans ve kurulum durumu (Windows'ta HEVC uzantısı) ⚠️ | yerleşik (MF), donanıma bağlı | yok |
| L6 | **Viewer tam GPU hattı:** DXVA çıkışı → GPU'da renk dönüşümü → swapchain (M3+M5'in birleşimi). | Viewer CPU'su ≈ 0, 4K60 | L | M5'teki airspace sorunu | yerleşik | yok |

---

## 5. Ölçüm planı

### 5.1 Ne ölçülecek (M1)
- **Host, kare başına:** yakalama zamanı (`DXGI_OUTDUPL_FRAME_INFO.LastPresentTime`, QPC), NV12 süresi, kodlama giriş→çıkış süresi, gönderim kuyruğu bekleme süresi, kare boyutu, I/P türü.
- **Viewer, kare başına:** ilk baytın geliş zamanı, son baytın geliş zamanı, çözme süresi, renk dönüşümü süresi, çizim komutunun gönderildiği an (WPF'de `CompositionTarget.Rendering`, swapchain'de `Present`).
- **Saniye başına:** fps (kodlanan / gösterilen / düşen), bit hızı (hedef ve gerçek), uçuştaki kare, RTT (taban ve son), AIMD azaltma sayısı, I-kare sayısı, kodlayıcı türü (donanım/yazılım, adı), bağlantı türü (relay/LAN/doğrudan), host CPU %, viewer CPU %.
- **Saat farkı:** PING/PONG ile NTP benzeri tahmin (offset = ((t1−t0)+(t2−t3))/2). Böylece host ve viewer aşamaları tek zaman çizgisinde gösterilebilir.
- Hepsi **yalnızca sayı** olur ve isteğe bağlı olarak yerel bir CSV'ye yazılır. Ekran içeriği kaydedilmez, relay'e gitmez.

### 5.2 Camdan cama ölçüm (gerçek his)
1. **Gecikme deseni:** host'ta `FoxiDesk.exe --latency-pattern` tam ekran bir pencere açar. Pencerede büyük bir milisaniye sayacı (QPC) ve her 500 ms'de bir siyah/beyaz yanıp sönen bir kare bulunur.
2. Host monitörü ve viewer monitörü yan yana konur. Telefonla ikisinin birden **fotoğrafı** çekilir (veya 240 kare/sn ağır çekim video). Fark = gecikme. 10 fotoğraf çekilir, ortanca alınır.
3. **Tıklama→ışık:** viewer'da desen penceresine tıklanınca kare kırmızı olur. Fare ve ekran aynı ağır çekim videoda çekilir. Tıklamadan kırmızı görünene kadar geçen süre ölçülür.

### 5.3 Senaryolar
| # | Senaryo | Ne bakılır |
|---|---|---|
| S1 | Word/PDF'de hızlı kaydırma (1080p) | fps, kare süre dağılımı, yazı netliği |
| S2 | Pencere sürükleme / taşıma | fps, takılma (>50 ms kare arası) sayısı |
| S3 | YouTube 1080p video | bit hızı, fps, CPU |
| S4 | Durgun masaüstü 60 sn | bant (hedef < 50 kbit/s), netleşme süresi |
| S5 | 4K ve çift monitör | CPU, fps |
| S6 | Wi-Fi ve kablo karşılaştırması | RTT titremesi, fps |
| S7 | Zayıf ağ: Windows'ta **clumsy** (gecikme 50/100/200 ms, %1–5 kayıp, 5 Mbit). Linux relay'de `tc netem` | toparlanma süresi, AIMD davranışı |
| S8 | Yazılım kodlayıcı (`FOXIDESK_VIDEO=software`) ve donanım karşılaştırması | kodlama ms |

clumsy yalnızca test aracı olarak kullanılır, ürüne girmez. Lisansı kullanılmadan önce kontrol edilmeli.

### 5.4 Hedef sayılar (öneri)
| Ölçüt | LAN, donanım kodlayıcı | İnternet (RTT ~50 ms) |
|---|---|---|
| Camdan cama (ortanca) | **< 50 ms** | **< RTT + 50 ms** |
| İmleç gecikmesi (Q1 sonrası) | yerel hissi (< 10 ms) | yerel hissi |
| fps, 1080p kaydırma | **60** | ≥ 30 |
| Durgun ekran bant genişliği | < 50 kbit/s | < 50 kbit/s |
| Ofis kullanımında ortalama bant | 1–3 Mbit/s | 1–3 Mbit/s |
| Yazının netleşmesi | < 500 ms | < 1 sn |
| Host CPU (1080p60, donanım) | < %10 | < %10 |

### 5.5 Arkadaşlar için basit karşılaştırma (AnyDesk ve FoxiDesk yan yana)
1. Aynı iki bilgisayar ve aynı ağ kullanılır. Önce kablo, sonra Wi-Fi denenir.
2. Host'ta gecikme deseni açılır (FoxiDesk ile gelir; AnyDesk testinde de aynı pencere kullanılır).
3. **AnyDesk** ile bağlanılır. İki ekranın birlikte 5 fotoğrafı çekilir. Sonra bir Word belgesi 10 sn kaydırılır ve "akıcılık" 1–5 arası puanlanır.
4. AnyDesk kapatılır, **FoxiDesk** ile aynı adımlar tekrarlanır (FoxiDesk'te Ctrl+Shift+D açık kalır, ekran görüntüsü alınır).
5. Sonuçlar tabloya yazılır: fotoğraflardaki ms farkı, akıcılık puanı ve bağlantı türü. Sıralama değiştirilerek (önce FoxiDesk) bir kez daha yapılır.

---

## 6. Önerilen ilk sprint (S7-perf-1)

Sıra önemli: **önce ölçüm**, sonra değişiklik. Her görevden önce ve sonra S1, S2, S4 ve S7 ölçülür, sonuç PR açıklamasına yazılır.

| # | Görev | Kabul ölçütü |
|---|---|---|
| **P1** | **Metrik altyapısı + Ctrl+Shift+D paneli** (M1). `VIDEO_STATS` mesajı (yalnızca sayılar, `docs/protocol.md` §4.3'e eklenir). Panel 1 sn'de bir güncellenir. İsteğe bağlı CSV dökümü. | Panelde §5.1'deki alanlar görünür. Linux'ta Core birim testleri geçer. Eski uçlarla birlikte çalışılabilirlik testi geçer. Relay'de içerik veya metrik görünmez (inceleme ile doğrulanır). |
| **P2** | **Gecikme deseni** (`--latency-pattern`) ve `docs/OLCUM.md` adımları (§5.2, §5.5). | Ürün sahibi tek sayfadan bakarak ölçüm yapabilir. Desen sayacı QPC kullanır ve 1 ms çözünürlüklüdür. |
| **P3** | **Yerel imleç** (Q1). | Denetim açıkken imleç yerel fare konumunda, uzak şekilde çizilir. Uzak uygulama imleci taşıdığında (ör. `SetCursorPos`) ≤ 1 RTT'de eşitlenir. Yalnızca izleme modunda eski davranış korunur. Desktop testleri geçer. |
| **P4** | **Kodlayıcı hızlı düzeltmeleri** (Q2 + Q3 + Q7). GOP sonsuz/600 sn, takılma sonrası I-kare kaldırılır, olaya dayalı MFT beklemesi, `timeBeginPeriod` yalnızca oturum süresince, VBV/senaryo/profil "varsa" uygulanır. | Durgun ve kaydırma senaryolarında I-kare sayısı ≈ yalnızca başlangıç ve KEYFRAME_REQ. Donanım yolunda kodlama süresinin p95'i ölçümle önce/sonra raporlanır (hedef < 10 ms). Mevcut video uçtan uca testleri geçer. |
| **P5** | **Uyarlanabilir pencere + erken ACK** (Q4 + Q5). | `clumsy` ile 100 ms RTT'de 1080p kaydırmada fps ≥ 25 (şu an tahmini ~15). Kuyruk gecikmesi p95 < 150 ms. `MaxInFlightObserved` testleri yeni sınırlarla güncellenir. Yavaş viewer testinde (`VideoEndToEndTests` yavaş çözücü) bellek ve gecikme birikmez. |
| **P6** | **Viewer boru hattı + bellek havuzu** (M2 + Q8). | Ağ okuma iş parçacığı UI'ı beklemez. 60 sn kaydırmada Gen2 GC sayısı ≤ 2 (önce/sonra raporlanır). Yalnızca en son kare çizilir. Mevcut Desktop testleri geçer. |
| **P7** | **60 fps tavanı + artımlı NV12** (Q6 + Q9). | Donanım kodlayıcı ve LAN'da S1/S2 için fps ≥ 50 (panelde). `Nv12Converter` artımlı yol için Linux testleri tam dönüşümle bayt bayt aynı sonucu verir. |

**Sprint sonunda:** güvenlik özeti (yalnızca sayısal metrik, yeni kripto yok, relay içerik görmüyor), CHANGELOG ve NEXT.md güncellenir. Ölçüm tablosu (§5.4'e göre) eklenir. Bir sonraki sprint için öneri: M3 (DXVA), M4 (HOL), Q10 (yakalama kopyaları). Ardından L1 (GPU hattı) ve L2 (QUIC) için birer ADR taslağı.

---

## 7. Kaynaklar

- [anydesk-perf] AnyDesk Performance: https://anydesk.com/en/performance
- [parsec-blog] Parsec, "Description of Parsec technology": https://parsec.app/blog/description-of-parsec-technology-b2738dcc3842 (arama özeti üzerinden)
- [parsec-ov] Parsec Overview: https://support.parsec.app/hc/en-us/articles/32361354307348-Overview
- [sunshine] LizardByte Sunshine: https://github.com/LizardByte/Sunshine
- [rdpegfx] MS-RDPEGFX: https://learn.microsoft.com/openspecs/windows_protocols/ms-rdpegfx/
- [avc444] RFX_AVC444V2_BITMAP_STREAM: https://msdn.microsoft.com/en-us/library/3b337b87-f478-4786-a63b-97794aa72075
- RDP 10 AVC/H.264 iyileştirmeleri: https://techcommunity.microsoft.com/t5/microsoft-security-and/remote-desktop-protocol-rdp-10-avc-h-264-improvements-in-windows/ba-p/249588
- [avd-enc] AVD graphics encoding: https://learn.microsoft.com/en-us/azure/virtual-desktop/graphics-encoding
- [rdpeudp] MS-RDPEUDP: https://learn.microsoft.com/openspecs/windows_protocols/ms-rdpeudp/
- [shortpath] RDP Shortpath: https://learn.microsoft.com/en-us/azure/virtual-desktop/rdp-shortpath
- [gcc] draft-ietf-rmcat-gcc-02: https://datatracker.ietf.org/doc/html/draft-ietf-rmcat-gcc-02
- [multi] Multi, WebRTC ekran paylaşımı: https://multi.app/blog/making-illegible-slow-webrtc-screenshare-legible-and-fast
- [chromium-cast] Chromium, auto-throttled screen capture: https://chromium.org/developers/design-documents/auto-throttled-screen-capture-and-mirroring
- [rustdesk] RustDesk self-host belgeleri: https://rustdesk.com/docs/en/self-host/
- [quic-net] .NET QUIC overview: https://learn.microsoft.com/en-us/dotnet/fundamentals/networking/quic/quic-overview
- [msquic-plat] MsQuic platforms: https://microsoft.github.io/msquic/msquicdocs/docs/Platforms.html
- .NET 9 ağ iyileştirmeleri: https://devblogs.microsoft.com/dotnet/dotnet-9-networking-improvements/
- MF H.264 Video Encoder: https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-encoder
- CODECAPI_AVLowLatencyMode: https://learn.microsoft.com/windows/win32/medfound/codecapi-avlowlatencymode
- CODECAPI_AVEncSliceControlMode: https://learn.microsoft.com/windows/win32/medfound/codecapi-avencslicecontrolmode
- AVEncCommonBufferSize: https://learn.microsoft.com/en-us/windows/win32/codecapi/avenccommonbuffersize-property
- [nv-mft] NVIDIA forumu, MFT gecikmesi: https://forums.developer.nvidia.com/t/nvenc-h-264-encoder-mft-latency-increases-when-framerate-is-limited/63930
- [d3d-mgr] MFT_MESSAGE_SET_D3D_MANAGER: https://learn.microsoft.com/en-us/windows/win32/medfound/mft-message-set-d3d-manager
- [mf-d3d11-dec] Supporting Direct3D 11 Video Decoding in MF: https://learn.microsoft.com/en-us/windows/win32/medfound/supporting-direct3d-11-video-decoding-in-media-foundation
- [ffmpeg-mfenc] FFmpeg mfenc D3D11 girdi yaması: https://ffmpeg.org/pipermail/ffmpeg-devel/2025-July/346427.html
- [qsv-fail] Intel QSV MFT D3D sorunu: https://community.intel.com/t5/Media-Intel-oneAPI-Video/Feeding-D3D-surfaces-to-Quick-Sync-encoder-MFT-does-not-work/td-p/1094944
- Desktop Duplication API: https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api
- GetFrameMoveRects: https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutputduplication-getframemoverects
- NVENC Programlama Rehberi 13.0: https://docs.nvidia.com/video-technologies/video-codec-sdk/13.0/nvenc-video-encoder-api-prog-guide/
- [nv-appnote] NVENC Application Note 13.1: https://docs.nvidia.com/video-technologies/video-codec-sdk/13.1/nvenc-application-note/index.html
- [nvdec444] NVDEC H.264 4:4:4: https://forums.developer.nvidia.com/t/nvdec-not-supporting-h-264-4-4-4-when-nvenc-does/157198
- [intel-arc] Intel Arc kodek tablosu: https://www.intel.com/content/www/us/en/support/articles/000098345.html
- [onevpl] oneVPL Features and Formats: https://www.intel.com/content/www/us/en/docs/onevpl/developer-reference-media-intel-hardware/1-1/features-and-formats.html
- [av1-scc] Study on coding tools beyond AV1: https://arxiv.org/pdf/2012.13491
- [flip] DXGI flip model: https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/dxgi-flip-model
- [waitable] Reduce latency with DXGI 1.3 swap chains: https://learn.microsoft.com/en-us/previous-versions/windows/apps/dn448914(v=win.10)
- [wpf-d3d9] WPF/D3D9 birlikte çalışma performansı: https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/performance-considerations-for-direct3d9-and-wpf-interoperability
- [timeBeginPeriod] https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod
- Go'da Windows yüksek çözünürlüklü zamanlayıcılar: https://devblogs.microsoft.com/go/high-resolution-timers-windows/
- QUIC: RFC 9000 https://www.rfc-editor.org/rfc/rfc9000 · QUIC-TLS: RFC 9001 https://www.rfc-editor.org/rfc/rfc9001 · QUIC Datagram: RFC 9221 https://www.rfc-editor.org/rfc/rfc9221
