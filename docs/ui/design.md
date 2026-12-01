# FoxiDesk arayüz tasarım sistemi (S3-4 v2)

> **Ürün sahibi onayı (2026-12-01):** v2 tasarımı onaylandı — "olmuş bu". Tasarım ekibine teşekkür iletildi. Vurgu rengi kararı bekleniyor (varsayılan: İndigo).


> **Durum:** İncelemede (v2) · 2026-12-01 · Rol: UI/UX tasarımcı
> **Kapsam:** ADR-007'deki yeni WPF masaüstü uygulamasının (`FoxiDesk.Desktop`, S3-5) görsel dili, bileşenleri ve **tüm ekranları/durumları** (S3-2 dosya gönderme ve S3-0 yerel ağ modu dahil).
> **Maketler:** `docs/ui/mockups.html` (tarayıcıda açın; sağ üstte **vurgu rengi** ve **tema** seçimi).
> **Ürün adı** `brand/brand.json`'dan gelir (`Brand.ProductName`). Bu belgede ve maketlerde örnek olarak "FoxiDesk" yazılır; kodda asla sabit yazılmaz.

**v1 → v2 (ürün sahibi geri bildirimi: "Güzel olmuş, gelişme var"):**
1. **macOS esinli görünüm, farklı renkler.** Yarı saydam malzeme (Windows 11'de Mica), kenar çubuklu ana pencere, segmentli denetimler, pencereye bağlı sayfalar (sheet), 10–12 px köşeler, ince ayırıcılar, yumuşak gölgeler, 1,5 px çizgili simgeler. Vurgu rengi 5 seçenekten biri (§3.3); öneri **İndigo**, karar ürün sahibinin.
2. **Dolandırıcılık uyarısı** büyük harfli kırmızı şerit yerine sakin, saygılı, kehribar renkli bir **güvenlik bilgi kutusu** (§4.10). Koruma aynen sürer: her zaman görünür, kapatılamaz, Narrator okur.
3. **Düzeltme (W-6):** yerel ağ keşfi yalnızca **ID + port** yayınlar (`protocol.md` §5.3). "Ağdaki cihazlar" listesinde ad yok: yalnızca ID, IP ve "şimdi / x sn önce". Adlar yalnızca bağlantıdan sonra **Cihazlar** sayfasında görünür. v1 maket 3a'daki "sizi listede *Ali Yılmaz — X Bilişim* olarak görür" metni yanlıştı, düzeltildi.

İçindekiler: 0 Araştırma · 1 İlkeler · 2 Ses tonu ve Türkçe metin · 3 Tasarım belirteçleri · 4 Bileşenler · 5 Ekranlar ve durumlar · 6 Hata mesajları · 7 Erişilebilirlik · 8 Bozulmaması gereken güvenlik kuralları · 9 WPF uygulama notları · 10 Mevcut arayüzde bulunan sorunlar · 11 Açık sorular

---

## 0. Araştırma (kısa kaynakça)

**Apple Human Interface Guidelines** (macOS görünümünün kaynağı; fikir alındı, varlık/kod alınmadı):
- **Materials:** Malzemeler arkadaki içeriği bulanıklaştırarak katman hissi verir; kenar çubuğu ve araç çubuğu gibi "çerçeve" bölgelerinde kullanılır, içerik bölgesinde değil. Malzeme üstündeki metin okunaklı kalmalı (vibrancy). → Kenar çubuğu/başlık malzeme, içerik opak (§3.2).
- **Color:** Etkileşimli öğeler tek bir vurgu (accent) rengiyle işaretlenir; aynı renk iki farklı anlam taşımaz; metin karşıtlığı en az 4,5:1. → Vurgu yalnızca etkileşim; kırmızı/yeşil/kehribar yalnızca durum (§3.3–3.4).
- **Typography:** Sistem yazı tipi optik boyutlarla (Text/Display) ve boyuta göre izleme (tracking) ile kullanılır; hiyerarşi boyut + kalınlıkla kurulur. → Segoe UI Variable'ın Text/Display aileleri (§3.5).
- **Layout:** Tutarlı kenar boşlukları, ilgili öğeleri gruplama, hizalama ve bol boşluk. → 4 pt ölçek, gruplu kutular (§3.6, §4.3).
- **Sidebars:** Uygulamanın üst düzey bölümleri için kısa, simge + etiketli liste; seçili öğe vurgulanır; kenar çubuğu yarı saydamdır. → 4 öğe: Bu bilgisayar · Bağlan · Cihazlar · Ayarlar (§4.11).
- **Toolbars:** Başlık ve araç çubuğu birleşik olabilir; en önemli eylemler kenarlarda, az sayıda öğe, sığmayanlar taşma menüsüne. → Viewer birleşik araç çubuğu (§4.7).
- **Alerts / Sheets:** Uyarı az kullanılır; varsayılan düğme en güvenli/beklenen eylemdir ve Return ile seçilir, Esc iptal eder; yıkıcı eylem varsayılan olmaz. Sheet bir pencereye bağlı, odaklı kısa iş içindir. → Reddet/İptal varsayılan; kapatma onayı, güncelleme ayrıntıları, kimlik değişti = sheet (§4.6).
- **Segmented controls:** Birbirini dışlayan az sayıda (≈ 5'e kadar) seçenek veya görünüm değiştirme; eşit genişlikte bölümler. → Tema, Sığdır/1:1, Ayarlar bölümleri (§4.12).

**Windows'ta gerçekten çizilebilenler (Microsoft dokümanları):**
- `DwmSetWindowAttribute(DWMWA_SYSTEMBACKDROP_TYPE = 38)` Windows 11 **22H2+ (derleme ≥ 22621)**: `DWMSBT_MAINWINDOW = 2` (Mica, uzun ömürlü pencere), `DWMSBT_TRANSIENTWINDOW = 3` (Acrylic, geçici yüzey), `DWMSBT_TABBEDWINDOW = 4` (Mica Alt). Daha eski sürümde çağrı başarısız olur.
- `DWMWA_WINDOW_CORNER_PREFERENCE = 33` (Windows 11, ≥ 22000): `DWMWCP_ROUND` (sistem yarıçapı ≈ 8 px) / `DWMWCP_ROUNDSMALL` (≈ 4 px). **Yarıçap değeri verilemez**; üst düzey pencere köşeleri sistemin 8 px'idir (§9 ödünleşim).
- `DWMWA_USE_IMMERSIVE_DARK_MODE = 20`: koyu başlık çubuğu.
- **.NET 9+ WPF Fluent teması:** `Application.ThemeMode` / `Window.ThemeMode` (`System`/`Light`/`Dark`), Windows 11'de Mica'yı kendisi uygular. .NET 9'da deneysel (`WPF0001` tanılaması; uyarılar hata sayıldığı için bastırma gerekir). Kendi denetim şablonlarımız olduğu için **kullanmıyoruz**; DWM çağrıları P/Invoke ile, yeni bağımlılık yok (§9).
- **Yazı tipi:** Segoe UI Variable Windows 11 ile gelir (Text / Display / Small optik aileleri); Windows 10'da `Segoe UI`. **Yeni yazı tipi dosyası eklenmez** (lisans, ADR-006).

---

## 1. Tasarım ilkeleri

1. **Tek bakışta "şimdi ne yapmalıyım?"** Her sayfanın tek bir işi ve tek bir renkli düğmesi vardır. Durum her zaman bir cümle + rozetle yazılır: *Bağlantı bekleniyor*, *Biri bağlanmak istiyor*, *Bağlı*.
2. **İki kullanıcı, iki sayfa.** Destek alan kişi (host) için **Bu bilgisayar**: büyük ID, az seçenek, teknik terim yok; uygulama her zaman bu sayfayla açılır. Teknisyen (viewer) için **Bağlan** ve **Cihazlar**: hızlı giriş, listeler, ayrıntılar bir tık uzakta.
3. **Güvenli seçenek kolay seçenektir.** Varsayılan her zaman reddetmek, yalnızca izlemek, panoyu kapalı tutmaktır. **Renkli düğme = varsayılan = Enter** kuralı her yerde geçerlidir; riskli pencerelerde renkli düğme güvenli eylemdir (Reddet, İptal, Vazgeç).
4. **Her zaman görünür, her zaman kesilebilir.** Oturum sürerken her monitörde bant, bildirim alanında simge, ana pencerede **her sayfada** kenar çubuğunun altında "Bağlantıyı kes" kartı. Gizli durum yoktur (PLAN §5 kural 1).
5. **Hata, çözümle birlikte gelir.** Başlık (ne oldu) + gövde (ne yapmalı) + bir düğme. `MessageBox` yerine sayfa içi mesaj veya pencereye bağlı sheet.
6. **Sakin yüzey, tek vurgu rengi.** Nötr griler; vurgu rengi yalnızca etkileşim (birincil düğme, seçim, odak, ilerleme). Kırmızı yalnızca "Bağlantıyı kes" ve hatalar, yeşil yalnızca "hazır/başarılı", kehribar yalnızca dikkat. Renk tek başına anlam taşımaz: her zaman simge + metin. Logo, seçilen vurgudan bağımsız olarak **marka turuncusudur**.
7. **macOS esinli, Windows'a yerli.** Malzeme, kenar çubuğu, sheet ve tipografi macOS'tan esinlenir; ama pencere düğmeleri (simge durumu/büyüt/kapat) **sağda, Windows'taki gibi** kalır, sahte "trafik ışıkları" yoktur. Sistemin açık/koyu teması, metin boyutu, DPI, saydamlık ve yüksek karşıtlık ayarları izlenir.

---

## 2. Ses tonu ve Türkçe metin kuralları

**Ton:** Sakin, kısa, saygılı, yardımsever. Suçlamaz ("Yanlış girdiniz" değil, "9 haneli bir ID girin"). Korkutmaz; güvenlik metinlerinde net ama bağırmaz.

| Kural | Doğru | Yanlış |
|---|---|---|
| **"Siz" dili**. Emir kipi -in/-ın: | "ID'nizi destek veren kişiye söyleyin." | "ID'ni söyle." |
| Düğme = **fiil**, cümle düzeni (yalnızca ilk harf büyük) | "Bağlantıyı kes", "Kabul et", "Tekrar dene" | "TAMAM", "Bağlantıyı Kes" |
| Süren işlem üç nokta karakteriyle (`…`, tek karakter) | "Bağlanılıyor…" | "Bağlanılıyor..." |
| Durum cümlesi özne + yüklem, kısa | "Ali Yılmaz bağlı · 12:04" | "Bağlantı durumu: aktif (kullanıcı: Ali Yılmaz)" |
| Son kullanıcıya teknik terim yok; gerekiyorsa "Ayrıntılar"/"Teknik ayrıntılar" altında | "Sunucuya ulaşılamadı" | "TCP connect failed (relay)" |
| "Relay" kelimesi yalnızca Ayarlar > Gelişmiş ve hata ayrıntılarında. Ana metinlerde **"sunucu"** | "Sunucunun kimliği doğrulanamadı." | "Relay SPKI pini uyuşmuyor." |
| Kesme işareti özel adlarda ve kısaltmalarda | "ID'niz", "Ali Yılmaz'ın", "app.log dosyası" | "IDniz" |
| Sayı ve tarih Türkçe biçim | "12,5 MB", "%45", "Dün 14:20", "30 sn", "4 sn önce" | "12.5MB", "45%" |
| ID her yerde 3-3-3: `482 913 075`; güvenlik kodu 3-3: `482 913` | | `482913075` |
| **Büyük harfle bağırma yok, istisnasız.** Vurgu kalın yazıyla. (v1'deki dolandırıcılık uyarısı istisnası kaldırıldı.) | "bağlantıyı reddedin" | "REDDEDİN" |
| Karşı tarafın adı yoksa: "Adını belirtmeyen biri" (cümle başında), "adını belirtmeyen biri" (cümle içinde) | | "?" , "Bilinmeyen" |
| Olumsuz eylemler açık: | "Reddet", "Bu cihazı engelle" | "Hayır", "Kapat" (ret anlamında) |

**Sabit metinler (ayarlardan/temadan/firma markasından değiştirilemez):**
- **Güvenlik bilgi kutusu** (dolandırıcılık uyarısı, `ConsentForm.ScamWarning` → WPF'te aynı sabit):
  *"Sizi arayıp bu programı açmanızı isteyen birini tanımıyorsanız bağlantıyı reddedin. Bankalar ve devlet kurumları böyle bir şey istemez."*
  **Neden var:** Uzaktan erişim programlarının en sık kötüye kullanımı telefonla "teknik destek / banka / devlet" dolandırıcılığıdır; bu kutu son kullanıcıyı karar anında korur ve ürünün güvenlik yazılımlarınca kara listeye alınmasını önler (PLAN §5 kural 12).
  *Metin değişikliği:* v1'deki "Bu kişiyi tanımıyorsanız REDDEDİN. Bankanız veya devlet kurumları sizi asla bu şekilde aramaz." metninin yerine geçer (ürün sahibi isteği). Kural 12 korunur: metin **kaldırılmıyor**, yalnızca tonu değişiyor. S3-5'te sabit güncellenir; test `ScamWarning` metnini birebir kontrol eder.
- Güvenlik kodu açıklaması: *"Bu kod, bağlanan kişinin ekranındaki kodla birebir aynı olmalı. Farklıysa reddedin."*

---

## 3. Tasarım belirteçleri (design tokens)

Adlar WPF `ResourceDictionary` anahtarlarıyla eşleşir (`Color.Text`, `Brush.AccentFill`, `Radius.Control` …). Maketlerde aynı adlar CSS değişkeni olarak kullanılır (`--text`, `--accent-fill` …). Tüm karşıtlık oranları WCAG 2.x formülüyle hesaplandı (metin AA ≥ 4,5:1; metin olmayan öğe ≥ 3:1). Malzeme üstündeki metin, malzemenin **düz yedek** rengine göre ölçülür (§3.2).

### 3.1 Marka (brand.json)

| brand.json | Değer | Kullanım |
|---|---|---|
| `primary` | `#E8641B` | **Yalnızca logo** (uygulama simgesi, kenar çubuğu başlığı, sihirbaz, bildirim). Vurgu renginden bağımsızdır. "Turuncu" vurgu seçilirse etkileşim renkleri ondan türetilir (§3.3). |
| `dark` | `#1F2328` | Kullanılmıyor (v2 nötrleri §3.4). Firma logolu sürümde değişebilir. |
| `light` | `#FFFFFF` | Açık tema `surface`. |
| `danger` | `#D1242F` | Açık temada "Bağlantıyı kes" zemini (beyaz metin 5,24). |

### 3.2 Malzemeler (yarı saydam yüzeyler) ve düz yedekler

| Malzeme | Nerede | Windows 11 22H2+ | Maket (CSS) açık / koyu | Düz yedek açık / koyu |
|---|---|---|---|---|
| `Material.Window` | Kenar çubuğu, başlık bölgesi, sihirbaz, onay paneli zemini | **Mica** (`DWMSBT_MAINWINDOW`) | `rgba(246,246,249,.74)` / `rgba(36,36,40,.72)` + blur 40 px | `bg` `#F2F2F5` / `#1E1E20` |
| `Material.Sidebar` | Kenar çubuğu (pencere zeminine ek ton) | Mica + ince ton | `rgba(234,234,240,.62)` / `rgba(44,44,48,.58)` | `sidebar` `#E8E8ED` / `#28282B` |
| `Material.Toolbar` | Viewer araç çubuğu, alt düğme çubuğu | Mica üstünde ton | `rgba(250,250,252,.78)` / `rgba(40,40,44,.80)` | `surface` |
| `Material.Sheet` | Sheet, açılır panel (popover), tuval kartı | Uygulama içi düz renk (+ gölge) | `rgba(250,250,252,.90)` / `rgba(42,42,46,.92)` | `surface` |
| *(yok)* | **İçerik bölmesi** (`pane`), gruplu kutular, alanlar | Opak | — | `pane` / `surface` |
| *(yok)* | **Oturum bandı** | **Opak, bilinçli olarak** (her içerik üstünde okunmalı, güvenlik göstergesi) | `#1C1C1E` | aynı |

**Düz yedeğe geçiş koşulları:** Windows 10 (derleme < 22621) · Ayarlar > Kişiselleştirme > Renkler > **Saydamlık efektleri kapalı** (`HKCU\…\Themes\Personalize\EnableTransparency = 0`) · **Yüksek karşıtlık** · uzak masaüstü oturumu (`SystemParameters.IsRemoteSession`; Mica zaten düz görünür). Yedekler, malzemenin ortalama tonuyla aynı seçildi; düzende hiçbir şey değişmez.

### 3.3 Vurgu rengi — 5 seçenek

Ham değerler **temadan bağımsız** tanımlanır, tema sözlüğü bunlardan seçer (maket: `[data-accent]` → `--a-fill-l/-d` …). Birincil düğme metni **her iki temada beyaz**. `accent-text` açık temada `surface`, `pane` ve `sidebar` üzerinde, koyu temada `surface` ve `pane` üzerinde ölçüldü.

| Seçenek | Tema | `accent-fill` (beyaz metin) | `accent-fill-hover` | `accent-text` (yüzey · pane · kenar ç.) | `accent-subtle` / `accent-subtle-text` | `accent-mark` (öğe, ≥ 3) |
|---|---|---|---|---|---|---|
| **Mavi** (macOS sistem mavisine yakın) | açık | `#0062CC` · 5,80 | `#0055B3` · 7,12 | `#0062CC` · 5,80 · 5,33 · 4,75 | `#E5F0FF` / `#00489A` · 7,62 | `#007AFF` · 4,02 |
| | koyu | `#0A6EE0` · 4,86 | `#0B5FC4` · 6,09 | `#5EA8FF` · 5,81 · 6,68 | `#16304F` / `#8CC1FF` · 7,13 | `#0A84FF` · 3,92 |
| **İndigo ★** (önerilen) | açık | `#4F46D8` · 6,56 | `#4038C2` · 8,19 | `#4F46D8` · 6,56 · 6,03 · 5,37 | `#EEEDFD` / `#372FA8` · 8,51 | `#5E5CE6` · 5,06 |
| | koyu | `#5B54E0` · 5,54 | `#4E47CF` · 6,72 | `#A5A1FF` · 6,23 · 7,16 | `#2A2850` / `#BEBBFF` · 7,74 | `#7D7AFF` · 4,16 |
| **Turkuaz** (yeşil-turkuaz) | açık | `#0A7570` · 5,54 | `#08635F` · 7,09 | `#0A7570` · 5,54 · 5,09 · 4,54 | `#E3F4F2` / `#075753` · 7,40 | `#0F9C94` · 3,39 |
| | koyu | `#0B7A74` · 5,18 | `#096B66` · 6,35 | `#4FD1C5` · 7,67 · 8,82 | `#123A37` / `#7FE3D9` · 8,24 | `#40C8BD` · 6,96 |
| **Grafit** | açık | `#3C3F45` · 10,56 | `#2C2E33` · 13,59 | `#3C3F45` · 10,56 · 9,70 · 8,65 | `#ECECEF` / `#2C2E33` · 11,52 | `#8E8E93` · 3,26 |
| | koyu | `#5C6068` · 6,31 | `#4F535A` · 7,73 | `#D2D4D9` · 9,65 · 11,10 | `#38393E` / `#E2E3E7` · 8,98 | `#98989D` · 4,98 |
| **Turuncu** (marka) | açık | `#C2500F` · 4,72 | `#AD460C` · 5,74 | `#AD440B` · 5,82 · 5,34 · 4,77 | `#FFF0E6` / `#8B3A0A` · 6,97 | `#E8641B` · 3,35 |
| | koyu | `#B9500F` · 4,98 | `#A6470D` · 5,95 | `#F59A62` · 6,60 · 7,59 | `#3D2617` / `#FFB88A` · 8,38 | `#F28C4E` · 5,89 |

- **Odak halkası** (`focus`): açık temada `accent-fill`, koyu temada `accent-text` (tüm seçeneklerde yüzeye karşı ≥ 4,5).
- Koyu temada dolu düğme zemini ile `surface` arasındaki oran 2,3–2,9'dur; düğme, içindeki metin (≥ 4,86) ve ince gölgeyle tanınır (WCAG 1.4.11 için metin etiketi yeterli). Simge-yalnız dolu düğme kullanılmaz.
- Hover'da düğme **koyulaşır** (her iki temada beyaz metin ≥ 4,5 kalsın diye).

**Öneri: İndigo.** (1) Anlam renkleriyle çakışmaz: mavi "bilgi / yalnızca izleme" (`info`), turkuaz "hazır" (`success`) yeşiline, turuncu ise **kehribar güvenlik kutusuna** çok yakın; turuncu vurgu, güvenlik kutusunu "sıradan bir vurgu" gibi gösterip etkisini zayıflatır. (2) Renkli seçenekler içinde en yüksek karşıtlık (açık 6,56, koyu 5,54). (3) Turuncu logoyla tamamlayıcıya yakın, ferah bir ikili oluşturur ve sektördeki mavi/kırmızı uygulamalardan ayrışır. (4) macOS'un sistem paletinde de bulunan, "modern" algılanan bir ton. **İkinci tercih Mavi** (en "macOS'a yerli" görünen, herkesin "tıklanır" diye tanıdığı renk; bilgi rengiyle aynı aileden olması tek eksiği). **Grafit** en sakin ve karşıtlığı en yüksek olandır ama teknik olmayan kullanıcıya "hangi düğme?" ipucu en zayıf olandır.

> Seçim **ürün sahibinindir**. Seçilen renk WPF'te tek bir `Accent.*.xaml` sözlüğüdür; uygulamada kullanıcıya vurgu seçimi sunulmaz (karşıtlık testleri tek renk için yapılır — §11).

### 3.4 Nötrler ve durum renkleri

| Token | Açık | Karşıtlık (açık) | Koyu | Karşıtlık (koyu) |
|---|---|---|---|---|
| `bg` (pencere yedeği) | `#F2F2F5` | — | `#1E1E20` | — |
| `sidebar` (yedek) | `#E8E8ED` | — | `#28282B` | — |
| `pane` (içerik bölmesi) | `#F5F5F7` | — | `#1F1F21` | — |
| `surface` (gruplu kutu, alan, sheet yedeği) | `#FFFFFF` | — | `#2A2A2D` | — |
| `surface-2` (iç kuyu, hover, pasif düğme) | `#F0F0F3` | — | `#333337` | — |
| `separator` (dekoratif ince çizgi) | `#E3E3E8` | — | `#3D3D42` | — |
| `border-strong` (metin kutusu, onay kutusu kenarı) | `#8E8E93` | `surface` 3,26 ✔ (öğe) | `#8E8E93` | `surface` 4,39 · `field` 5,22 ✔ |
| `text` | `#1D1D1F` | `surface` 16,83 · `pane` 15,46 · `sidebar` 13,78 | `#F5F5F7` | `surface` 13,14 · `pane` 15,11 · `sidebar` 13,50 |
| `text-2` (ikincil) | `#55555B` | `surface` 7,40 · `pane` 6,80 · `sidebar` 6,06 | `#AEAEB4` | `surface` 6,48 · `pane` 7,45 · `surface-2` 5,70 |
| `text-3` (yardım, zaman) | `#66666B` | `surface` 5,71 · `pane` 5,24 · `surface-2` 5,02 · `sidebar` 4,68 | `#9C9CA3` | `surface` 5,25 · `pane` 6,03 · `sidebar` 5,39 · `surface-2` 4,68 |
| `btn-bg` (ikincil düğme) | `#FFFFFF` + 0,5 px kenar + gölge | `text` 16,83 | `#48484D` | `text` 8,35 |
| `seg-bg` / `seg-on` | `#E4E4EA` / `#FFFFFF` | | `#1C1C1E` / `#5A5A5F` | |
| `field` (alan zemini) | `#FFFFFF` | | `#1C1C1E` | |
| `success` / `success-bg` | `#1E7B34` / `#E7F5EA` | `surface` 5,33 · bg 4,74 | `#5BD27A` / `#1D3324` | `surface` 7,46 · bg 7,06 |
| `warning` / `warning-text` / `warning-bg` | `#8A5300` / `#7A4A00` / `#FFF5E1` | 6,33 · 6,91 | `#FFC155` / aynı / `#3A2F1A` | `surface` 8,87 · bg 8,12 |
| `danger` (yalnızca "Bağlantıyı kes" zemini) | `#D1242F` | beyaz 5,24 | `#C93C37` | beyaz 5,02 |
| `danger-text` / `danger-bg` / `danger-bg-text` | `#C4271F` / `#FDEDEC` / `#B42318` | `surface` 5,74 · bg 5,79 | `#FF7B72` / `#3D2020` / `#FF7B72` | `surface` 5,67 · bg 5,84 |
| `info` / `info-bg` | `#0B5CAD` / `#E8F1FB` | `surface` 6,67 · bg 5,85 | `#79B8FF` / `#172C44` | `surface` 6,89 · bg 6,83 |
| `notice-bg` / `notice-edge` / `notice-icon` / `notice-text` (güvenlik kutusu) | `#FFF5E1` / `#F0DDB4` / `#B7791F` / `#1D1D1F` | metin 15,55 · simge 3,36 ✔ | `#3A2F1A` / `#5A4826` / `#E0A23B` / `#F5F5F7` | metin 12,04 · simge 5,87 |
| `hud-bg` / `hud-text` / `hud-text-2` (oturum bandı, iki temada aynı) | `#1C1C1E` / `#FFFFFF` / `#EBEBF0` | 17,01 · 14,32 | aynı | aynı |
| `focus` | `accent-fill` | ≥ 4,72 | `accent-text` | ≥ 5,81 |

Tema seçimi: Ayarlar > Genel > **Sistem (varsayılan) / Açık / Koyu** (segmentli denetim). "Sistem" Windows'un `AppsUseLightTheme` değerini izler ve değişince canlı geçer.

### 3.5 Tipografi (Segoe UI Variable, yeni dosya yok)

WPF'te `TextBlock` için harf aralığı (tracking) özelliği yoktur; macOS'taki "boyuta göre tracking" etkisi **optik boyut aileleriyle** elde edilir: ≥ 20 px `Segoe UI Variable Display` (daha sıkı aralık, ince ayrıntı), 12–19 px `Segoe UI Variable Text`, < 12 px `Segoe UI Variable Small`. Kalınlıklar adlandırılmış örneklerdir (Regular 400, Semibold 600, Bold 700). Windows 10'da hepsi `Segoe UI`'ye düşer. Maket, Display görünümünü `letter-spacing:-0.01em` ile taklit eder.

| Stil | Boyut / satır (DIP) | Kalınlık · aile | Kullanım |
|---|---|---|---|
| `Type.Caption` | 12 / 16 | 400 · Text | Yardım metni, zaman ("4 sn önce"), rozet (600) |
| `Type.Callout` | 13 / 19 | 400 · Text | Bilgi kutusu, liste alt satırı, sheet gövdesi |
| `Type.Body` | 14 / 20 | 400 · Text | Varsayılan metin; düğme 500 |
| `Type.BodyLarge` | 15 / 22 | 400 · Text | Host açıklamaları (son kullanıcı) |
| `Type.Headline` | 15 / 20 | 600 · Text | Grup başlığı, liste öğesi adı |
| `Type.Panel` | 17 / 22–23 | 400 + ad 600 · Text | Onay paneli ve sheet başlığı |
| `Type.Title` | 20 / 26 | 700 · Display | Sayfa başlığı ("Bu bilgisayar") |
| `Type.LargeTitle` | 26 / 32 | 700 · Display | Sihirbaz başlığı |
| `Type.Code` | 32 / 40 | 600 · Display, tabular | Güvenlik kodu `482 913` |
| `Type.Display` | 40 / 48 | 600 · Display, tabular | Kendi ID'm `482 913 075` |
| `Type.Mono` | 13 / 20 | Cascadia Mono → Consolas | Parmak izi, bağlantı kodu |

Rakamlar her zaman **tabular**: `Typography.NumeralAlignment="Tabular"`. ID grupları ayrı `Run`'lar, aralarında ~0,3 em boşluk. Grup etiketleri (`glabel`) 12/16, 600, `text-2`, **büyük harf değil**.

### 3.6 Aralık, köşe, gölge, hareket

- **Aralık (4 pt):** `Space.1=4 · 2=8 · 3=12 · 4=16 · 5=20 · 6=24 · 8=32`. Sayfa kenarı 24, gruplu kutu iç boşluğu 16–20, gruplar arası 16, grup etiketi–kutu 6.
- **Köşe yarıçapı:** `Radius.Window = 10` (maket; gerçek üst düzey pencerede sistemin 8'i, §9) · `Radius.Sheet = 12` (sheet, popover, tuval kartı, bant alt köşeleri) · `Radius.Group = 10` (gruplu kutu, bilgi kutusu, seçim kartı) · `Radius.Control = 8` (düğme, alan, segmentli denetim, kenar çubuğu seçimi) · `Radius.Chip = 6` (çip, segment içi) · `Radius.Pill = 999`.
- **Ayırıcı:** 1 px `separator` (macOS'un yarım pikseli Windows'ta %100 ölçekte bulanık durduğu için 1 px). Gruplu kutu kenarı = 1 px `separator` halkası, gölge yok.
- **Yükselti:** `Elevation.Button` 0 0,5 1,5 %14 · `Elevation.Popover` 0 10 28 %16 + 0,5 px kenar · `Elevation.Sheet` 0 20 56 %24 + 0,5 px kenar · `Elevation.Window` 0 18 50 %20 + 0 4 12 %8 (Windows'ta DWM gölgesi kullanılır) · Bant 0 8 24 %28. Koyu temada opaklıklar ×2.
- **Odak halkası:** 2 px `focus`, öğeden 2 px dışarıda, köşe = öğe yarıçapı + 2. Yalnızca klavyeyle odaklanınca (`FocusVisualStyle`). Alanlarda ayrıca 3 px yarı saydam vurgu "parıltısı" (macOS benzeri) + 1 px `accent-fill` kenar.
- **Hareket:** 150 ms (hover/basma), 250 ms (sheet iner/çıkar, popover), `ease-out`; sheet başlığın altından 12 px kayarak gelir. Windows "Animasyon efektleri" kapalıysa animasyon yok (`SystemParameters.ClientAreaAnimation`).

### 3.7 Boyutlar

- En küçük tıklama alanı **44 × 44 DIP**. Görsel olarak küçük öğeler (28 px küçük düğme, 34 px simge düğme, 18 px onay kutusu) 44 px'lik vurgu alanına yerleştirilir.
- Düğme yüksekliği: küçük 28, standart 34, büyük 44 (host tarafı, onay paneli, sihirbaz).
- Metin alanı 36; ID alanı 44. Kenar çubuğu öğesi 40 (+ 4 px aralıkla 44 hedef). Liste öğesi 52. İzin satırı 44.
- Ana pencere 720 × 520 DIP (en küçük 560 × 480); kenar çubuğu 212 (560'ın altında yalnızca simgeler, 64).

---

## 4. Bileşenler

### 4.1 Düğmeler

| Tür | Görünüm | Kullanım |
|---|---|---|
| **Primary (varsayılan)** | `accent-fill` zemin, beyaz 600 metin, üstte çok hafif parlaklık geçişi, `Elevation.Button` | Her pencerenin **varsayılan** düğmesi; Enter onu seçer. Sayfalarda: "Bağlan", "Devam", "Kaydet". **Riskli pencerelerde güvenli eylem:** onay panelinde **Reddet**, kimlik değişti sheet'inde **İptal**, kapatma sheet'inde **Vazgeç**. |
| **Secondary** | `btn-bg` zemin, 0,5 px kenar + gölge, `text` 500 | Yan eylemler: "Kopyala", "Kabul et", "Engeli kaldır". |
| **Danger** | `danger` zemin, beyaz 600 | Yalnızca "Bağlantıyı kes". Başka hiçbir yerde kırmızı dolgu yok. |
| **Plain** | Zemin yok, `accent-text` (veya `text-2`) | "Ayrıntılar", "Atla", "Bu cihazı engelle", "IP adresiyle bağlanın". |
| **Icon** | 34 px, `text-2`, ipucu zorunlu; açık anahtar `accent-subtle` zemin | Araç çubuğu, yenile, kapat (×). |

v1'deki **Strong** (koyu nötr dolu Reddet) kaldırıldı: macOS kuralı "varsayılan düğme = vurgu rengi" ile tutarlılık için Reddet artık Primary'dir. Güvenlik anlamı değişmedi: renkli düğme hâlâ güvenli eylemdir, tehlike kırmızısı değildir (U-16).

Durumlar: normal, hover (zemin koyulaşır), pressed, odak (§3.6), **disabled** (`surface-2` zemin + `text-3` metin, opaklık değil; yanında *neden* metni veya ipucu). Yükleniyor: metin "Bağlanılıyor…" + 14 px beyaz dönen halka, genişlik sabit.

### 4.2 Metin alanı ve **ID alanı**

- Standart: 36 px, `field` zemin, 1 px `border-strong` kenar, `Radius.Control`. Odakta 1 px `accent-fill` kenar + 3 px yarı saydam `accent-mark` parıltı. Etiket üstte (13/600), yardım altta (`Caption`, `text-3`), hata altta (`danger-text` + ⓘ), kenar `danger`.
- **ID alanı (9 hane, 3-3-3):** 44 px, 18 px Display 600 tabular; yer tutucu `123 456 789`. Davranış v1 ile aynı: yalnızca rakam, yazarken gruplar, yapıştırmada boşluk/tire/nokta temizlenir, 9'dan fazla hane hata; satır içi doğrulama: *"9 haneli bir ID girin (şu an 7 hane)."*, *"Bu sizin kendi ID'niz. Bağlanmak istediğiniz bilgisayarın ID'sini girin."* Sağında **Bağlan** (Primary, büyük). Enter = Bağlan. Narrator: "Uzak cihazın ID'si, 9 hane".
- Yerel ağ modunda yer tutucu **"ID veya IP adresi"** (§5.2).
- **Bağlantı kodu alanı:** tek satır `Type.Mono`; yapıştırınca çözümlenir, altında özet (§5.1).
- **Arama alanı:** 30 px, büyüteç simgesi, Cihazlar sayfasının başlık satırında.

### 4.3 Gruplu kutu (v1 "Kart"ın yerine)

macOS "inset grouped" düzeni: `surface` zemin, 1 px `separator` halka, `Radius.Group`; satırlar arası 1 px ayırıcı (satır içinden 14 px girintili değil, tam genişlik). Üstünde isteğe bağlı **grup etiketi** (12/600 `text-2`, cümle düzeni). İçerik bölmesi `pane` rengindedir; kutular onun üstünde hafifçe "kalkık" görünür, gölge yoktur.

### 4.4 Durum rozeti (status pill)

24 px, `Radius.Pill`, 7 px nokta veya 13 px simge + `Caption` 600. Sayfa başlığının yanında durur. Her zaman metin içerir.

| Durum | Zemin / metin | Simge |
|---|---|---|
| Hazır / Bağlantı bekleniyor | `success-bg` / `success` | dolu nokta |
| Bağlanılıyor / Yeniden bağlanılıyor | `surface-2` / `text-2` | dönen halka |
| Biri bağlanmak istiyor | `accent-subtle` / `accent-subtle-text` | çan |
| Bağlı | `danger-bg` / `danger-bg-text` | kayıt noktası (yanıp sönmez) |
| Hata | `danger-bg` / `danger-bg-text` | ünlem |
| Uyarı (bekleme süresi) | `warning-bg` / `warning-text` | saat |
| Yalnızca izleme | `info-bg` / `info` | göz |
| Kimliği doğrulanmadı (onay paneli) | `warning-bg` / `warning-text` | ⓘ |
| Doğrulanmış firma (S3-7) | `success-bg` / `success` | onaylı kalkan |

### 4.5 Bilgi kutusu (callout) ve durum şeridi

- **Bilgi kutusu:** `Radius.Group`, 12/14 iç boşluk, 20 px simge + `Type.Callout`. Türler: `info`, `success`, `warn`, `danger` (zemin = ilgili `-bg`, metin = `text`, simge = ilgili renk) ve **`notice`** (güvenlik, §4.10). Güncelleme bildirimi sayfanın üstünde `info` kutusudur (kapat × ile); zorunlu güncellemede `warn`.
- **Durum şeridi** (viewer alt kenarı, 44 px, `Material.Toolbar`): dosya gönderme ilerlemesi/sonucu.
- **Toast:** "✓ Kopyalandı" — düğme metni 2 sn değişir. Windows bildirimi yalnızca oturum başı/bitişi (host).

### 4.6 Sheet (pencereye bağlı iletişim kutusu)

macOS sheet'i: pencerenin başlık/araç çubuğunun hemen altından iner, pencerenin ortasında, üst köşeleri düz, alt köşeleri `Radius.Sheet`; arkasında pencere içeriği `scrim` ile hafifçe kararır. `Material.Sheet`, `Elevation.Sheet`. Yapı: başlık (17/600) + gövde (`Callout`) → altta sağa hizalı düğmeler, **varsayılan (renkli) düğme en sağda**. Esc = güvenli eylem. Kullanım: oturum açıkken kapatma (3l), güncelleme ayrıntıları (3k), **cihaz kimliği değişti** (7a). Genişlik 420–500.

> **Onay penceresi sheet değildir:** ana pencere gizli/simge durumunda olabilir, bu yüzden ayrı, her zaman üstte bir **panel** penceresidir (§5.3). Biçimi sheet ile aynı dili konuşur.

### 4.7 Birleşik araç çubuğu (viewer)

52 px, `Material.Toolbar`, alt kenar 1 px `separator`; pencere başlığı ayrıca yoktur (başlık çubuğu ile araç çubuğu tek şerit, `WindowChrome`). Soldan sağa: **kimlik** (ad 13/600, ID 12 `text-2`) · güvenlik kodu çipi · kalite çipi · esnek boşluk · **görüntü** (segmentli "Sığdır | 1:1", monitör açılır menüsü, yenile, tam ekran) · ayırıcı · **girdi** (klavye modu menüsü, Pano anahtarı, Dosya gönder, Ctrl+Alt+Del) · ayırıcı · **Bağlantıyı kes** (Danger, küçük) · pencere düğmeleri. Simge düğmeleri 34 px, ipucu zorunlu; açık anahtar `accent-subtle` zemin + `accent-subtle-text`. Daraldıkça önce metinler gizlenir, sonra öğeler "⋯" menüsüne taşınır; "Bağlantıyı kes" asla taşınmaz.

### 4.8 İlerleme

- Belirli: 4 px, iz `surface-2`, dolgu `accent-mark`, yuvarlak uçlu; yanında "%45 · 12,5 / 27,8 MB · ~20 sn".
- Belirsiz: 14/28 px dönen halka (`accent-mark` uç, `separator` iz).
- Geri sayım (onay paneli): 4 px çubuk soldan sağa azalır + "23 sn sonra otomatik reddedilecek". Son 10 sn `warning`.

### 4.9 Liste öğesi

52 px, gruplu kutu içinde; solda 32 px simge/baş harf, başlık (14/600 tabular) + alt satır (12 `text-2`), sağda zaman (12 `text-3`) ve seçili/hover öğede "Bağlan" (küçük). Seçili satır `accent-subtle` zemin. Çift tık/Enter = Bağlan. İki çeşit:
- **Ağdaki cihaz** (yerel ağ): simge = monitör (baş harf yok, çünkü **ad yok**), başlık = ID `482 913 075`, alt satır = IP `192.168.1.23`, sağda **"şimdi" / "4 sn önce"** (son duyurudan beri). 8 sn duyuru gelmezse satır %55 soluklaşır, 30 sn'de listeden düşer.
- **Kayıtlı cihaz** (Cihazlar sayfası): baş harf yuvarlağı (`accent-subtle`), başlık = bağlantı sırasında öğrenilen ad (yoksa ID), alt satır "482 913 075 · Bugün 10:42"; sağda "⋯" (Yeniden adlandır, ID'yi kopyala, Listeden kaldır).

### 4.10 Güvenlik bilgi kutusu (dolandırıcılık uyarısı) — yeniden tasarım

| | v1 | v2 |
|---|---|---|
| Görünüm | Kırmızı dolu şerit, beyaz kalın metin, ⚠ | **Kehribar `notice` kutusu**: açık sıcak zemin, ince kehribar kenar, **kalkan** simgesi, normal kalınlıkta `text` rengi metin |
| Metin | "Bu kişiyi tanımıyorsanız REDDEDİN. Bankanız veya devlet kurumları sizi asla bu şekilde aramaz." | "Sizi arayıp bu programı açmanızı isteyen birini tanımıyorsanız bağlantıyı reddedin. Bankalar ve devlet kurumları böyle bir şey istemez." |
| Ton | Bağıran, suçlayıcı ("bu ne alaka") | Bağlama oturan, saygılı: *ne zaman* tehlikeli olduğunu söyler (sizi biri aradıysa) |

Değişmeyenler: **her zaman görünür** (açılır alana, "Teknik ayrıntılar"a konamaz), **kapatılamaz** (× yok), **firma markası/tema/ayar ile kaldırılamaz**, doğrulanmış firmada da görünür, onay panelinde başlık ve kimlik satırının hemen altında, güvenlik kodundan **önce** durur. Narrator panel açılınca başlıktan sonra okur ("Güvenlik notu: …"); `AutomationProperties.Name` = metnin kendisi, `LiveSetting=Assertive` panel açılışında. Yüksek karşıtlıkta 2 px çerçeve + kalkan simgesi (§7).

### 4.11 Kenar çubuğu (ana pencere)

212 DIP, `Material.Sidebar`, sağda 1 px ayırıcı. Üstte logo (20 px, marka turuncusu) + ürün adı (14/600). Öğeler 40 px, 18 px simge (`accent-mark`) + 14 px etiket; seçili öğe `accent-subtle` zemin + `accent-subtle-text` 600, `Radius.Control`. Sağda 8 px nokta: kırmızı (oturumda/hata), vurgu (istek bekliyor, güncelleme). Alt bölüm (yukarıdan aşağı): **oturum kartı** (yalnızca oturumda: "● Ali Yılmaz bağlı · 12:04" + tam genişlik Danger "Bağlantıyı kes") · **mod rozeti** (Yerel ağ · 192.168.1.23 / Sunucu) · **Ayarlar**. Klavye: yukarı/aşağı ok ile gezinir, Enter/Space seçer; Ctrl+1…4 kısayolları.

### 4.12 Segmentli denetim

`seg-bg` hendek, 2 px iç boşluk, `Radius.Control`; seçili bölüm `seg-on` + `Elevation.Button` + 600. Bölümler 28 px yükseklik (satır 44 px hedefin içinde), eşit genişlik (`full`) veya içeriğe göre. En fazla 5 bölüm. Kullanım: Tema (Sistem/Açık/Koyu), viewer ölçek (Sığdır/1:1), Ayarlar bölümleri (Genel · Bağlantı · Güvenlik · Güncellemeler · Hakkında), güncelleme kanalı (Kararlı/Beta). UIA'da `RadioButton` grubu olarak sunulur (Narrator "1 / 3 seçili").

### 4.13 Onay kutusu, radyo, anahtar

- Onay kutusu 18 px, `Radius` 5, işaretliyken `accent-fill` + beyaz ✓; kilitli (Ekranı görebilir) `surface-2` + kilit simgesi.
- Radyo 18 px; seçili = 5 px `accent-fill` halka. Büyük seçim kartları (sihirbaz) seçiliyken 2 px `accent-fill` çerçeve.
- Anahtar (switch) 38 × 22 yalnızca anında uygulanan ayarlarda; **onay panelinde anahtar değil onay kutusu** (karar "Kabul et"e basınca uygulanır).

---

## 5. Ekranlar ve durumlar

Her ekranın maketi `mockups.html`'de aynı numarayla bulunur. v2'de ana pencere numaraları değişti (3a–3l).

### 5.1 İlk kurulum sihirbazı

İlk açılışta (mod seçilmemişse) 480 DIP genişliğinde, ortalanmış, `Material.Window` zeminli küçük pencere. Her adımda büyük başlık (`LargeTitle`/22), tek soru, sağ altta tek Primary düğme, solda "Geri" (plain) ve adım sayacı ("1 / 3"). İçerik v1 ile aynı:

| Adım/durum | Maket | İçerik |
|---|---|---|
| **Hoş geldiniz — mod seçimi** | 2a | 64 px logo, "FoxiDesk'e hoş geldiniz", "Bu bilgisayarı nasıl kullanacaksınız?" İki seçim kartı: **"Bu ağda (sunucusuz)"** (*varsayılan, "Önerilen" rozeti*) · **"Firma sunucusu ile"**. Panoda geçerli `FOXI1:` kodu varsa ikinci kart önceden seçili. [Devam] |
| **Yerel ağ — güvenlik duvarı ön bilgisi** | 2b | "Windows bir izin isteyecek": gruplu kutuda "Özel ağlar" ✓, "Ortak ağlar" ☐. `info` kutusu: "Ağdaki diğer bilgisayarlar yalnızca ID'nizi görür. **Onayınız olmadan kimse bağlanamaz**; her istekte size sorulur." [Anladım, devam] |
| **Sunucu — kodu yapıştırın** | 2c | Mono alan `FOXI1:…`; panoda kod varsa `info` kutusu "Panoda bir bağlantı kodu var. [Kullan]". Plain: "Kodunuz yok mu? Sunucu bilgilerini elle girin". Devam pasif + neden metni. |
| **Kod geçerli** | 2d | `success` kutusu: Sunucu / Port / Kimlik özeti. Altında: "Bu kodu yalnızca BT yöneticinizden alın. Başkasının verdiği kod, bilgisayarınızı onun sunucusuna bağlar." |
| **Kod hatalı** | 2e | Kenar `danger`: "Bu bir bağlantı kodu değil. Kod `FOXI1:` ile başlar ve tek satırdır." (port, pin, `FOXI2:` ayrıntılı nedenleri v1 ile aynı) |
| **Elle giriş** | — | Sunucu adresi, Port (8443), Sunucu kimliği (64 karakter, mono). |
| **Görünen ad (isteğe bağlı)** | 2f | "Sizi hangi adla görsünler?" + "Ad, yalnızca bağlantı isteğinde karşı tarafa gösterilir. Ağdaki listede görünmez." Alan boş başlar (W-6). [Atla] [Devam] |
| **Bağlanılıyor → Hazır** | 2g | Dönen halka → yeşil onay dairesi, "Hazırsınız", büyük ID, "Destek almak için bu numarayı destek veren kişiye söyleyin." [Başla]. Hata → §6 + [Geri] [Tekrar dene]. |

Kod biçimi: `FOXI1:<host>:<port>:<64 hex pin>` (S3-6 ile netleşecek, §11).

### 5.2 Ana pencere (kenar çubuklu)

720 × 520 DIP (en küçük 560 × 480), yeniden boyutlanabilir. Solda kenar çubuğu (§4.11), sağda `pane` zeminli içerik; içeriğin üstünde 52 px sayfa başlığı satırı (Title 20/700 + durum rozeti) ve sağda Windows pencere düğmeleri. Uygulama her açılışta **Bu bilgisayar** sayfasıyla açılır; son seçilen sayfa hatırlanmaz (son kullanıcı her zaman kendi ID'sini görür).

**Mod rozeti** (kenar çubuğu altı, her zaman görünür, tıklanınca Ayarlar > Bağlantı): "📶 Yerel ağ · 192.168.1.23" (ipucu: "Sunucusuz: yalnızca bu ağdaki bilgisayarlar") veya "🗄 Sunucu" (ipucu: "Sunucu: 192.168.1.10:8443").

**Sayfa A — "Bu bilgisayar" (host):** üstte gruplu kutuda "ID'niz", `Display` ID + [Kopyala], `BodyLarge` açıklama; altında "Nasıl çalışır?" grubu (3 satır: Numaranızı söyleyin · Siz onaylarsınız · İstediğiniz an kesin) — ilk kez kullanan kişiye ürünün güvenlik modelini sakin bir dille anlatır.

| Durum | Rozet | İçerik | Eylem | Maket |
|---|---|---|---|---|
| Başlatılıyor / Sunucuya bağlanılıyor | Gri "Bağlanılıyor…" | ID yerine soluk iskelet | — | 3e |
| **Hazır (sunucu)** | Yeşil "Bağlantı bekleniyor" | ID + "Destek almak için bu numarayı destek veren kişiye söyleyin." | Kopyala → "✓ Kopyalandı" | — |
| **Hazır (yerel ağ)** | Yeşil "Bağlantı bekleniyor" | Aynı + `Caption`: "Bu ağdaki diğer bilgisayarlar sizi listede **yalnızca bu numarayla** görür; adınız listede yayınlanmaz." Adres mod rozetinde. | Kopyala | **3a** |
| Yeniden bağlanılıyor | Gri "Yeniden bağlanılıyor…" | ID soluk, "Bağlantı koptu; birkaç saniye içinde yeniden denenecek." | — | — |
| **Hata** (`hostSide: true`) | Kırmızı "Bağlanamıyor" + kenar çubuğunda kırmızı nokta | ID soluk; `danger` bilgi kutusu: §6 başlık + gövde + "Arka planda yeniden deneniyor…"; sağda küçük "Hata kodu: unreachable" | [Tekrar dene] (Primary) [Ayarları aç] | 3f |
| **Biri bağlanmak istiyor** | Vurgu "Biri bağlanmak istiyor" | "Ekranınızda bir onay penceresi açıldı. Karar verene kadar kimse bağlanamaz." | [Onay penceresini göster] | 3g |
| **Oturumda** | Kırmızı "Bağlı" | Baş harf + "**Ali Yılmaz — X Bilişim** bu bilgisayarı **kontrol ediyor** · 12:04"; izin çipleri (Ekran, Fare ve klavye, Dosya; verilmeyen "Pano kapalı" soluk) | [Bağlantıyı kes] (Danger, büyük) + kenar çubuğunda oturum kartı **her sayfada** | 3h |
| Bekleme süresi (3 ret) | Kehribar "Yeni istekler durduruldu" | `warn` kutusu: "Art arda 3 isteği reddettiniz. Yeni bağlantı istekleri **10 dakika** boyunca otomatik reddedilecek (kalan 8 dk)." | **Yok** (dolandırıcı "şu düğmeye basın" diyemesin) | 3i |
| Sunucu ayarlı değil | Kehribar "Kurulum gerekli" | "Bağlantı kodu girilmemiş." | [Kurulumu başlat] | — |
| Yerel ağ — ağ yok / ağ değişti | Kehribar "Ağ bağlantısı yok" | "Bir Wi-Fi veya kablolu ağa bağlanın. Bağlanınca otomatik devam eder." Ortak ağda: "Bu ağ 'Ortak' olarak işaretli; diğer bilgisayarlar sizi bulamayabilir." | [Windows ağ ayarlarını aç] | — |

**Sayfa B — "Bağlan" (teknisyen):** ID alanı + Bağlan (§4.2); satır içi doğrulama (3j).

*Yerel ağ modunda (3b, 3c):*
- Alan yer tutucusu **"ID veya IP adresi"**; 9 rakam → ID (3-3-3), nokta içeren giriş → IPv4 (`192.168.1.23` veya `192.168.1.23:45000`). Hata: "9 haneli bir ID veya geçerli bir IP adresi girin."
- Altında **"Bu ağdaki cihazlar · 3"** grubu, sağda küçük dönen halka "Ağ taranıyor…" ve ↻ Yenile. Öğeler §4.9 "Ağdaki cihaz": **yalnızca ID + IP + "şimdi / x sn önce"**. Duyuru ad taşımaz (W-6, `protocol.md` §5.3); bu yüzden listede ad, baş harf veya güven simgesi yoktur. Kendi bilgisayarı listede yoktur. Tıklama/Enter = bağlantı **isteği** (karşıda yine onay penceresi).
- Listenin altında sabit `Caption`: "Listede yalnızca ID ve adres görünür; adlar paylaşılmaz. Doğru cihaz olduğundan emin olmak için ID'yi karşı taraftan teyit edin."
- *Boş durum (3c):* ağ simgesi, "Bu ağda başka FoxiDesk bulunamadı" + kontrol listesi (diğer bilgisayarda açık mı · aynı Wi-Fi mı, misafir ağı cihazları ayırır · güvenlik duvarında "Özel ağlar" seçildi mi) + [Yeniden tara] [IP adresiyle bağlanın].
- *Sunucu modunda:* listenin yerinde "Son cihazlar" (ilk 3 kayıtlı cihaz) + "Tümü ›" (Cihazlar sayfasına).
- *Bağlanılıyor:* düğme "Bağlanılıyor…" olmaz; viewer penceresi hemen açılır ve durumu orada gösterir.

**Sayfa C — "Cihazlar" (3d):** daha önce bağlanılan cihazlar, §4.9 "Kayıtlı cihaz". **Adlar yalnızca burada** görünür: bağlantı sırasında karşı tarafın HELLO'da bildirdiği ad (yoksa ID + "Ad paylaşılmadı"); kullanıcı "Yeniden adlandır" ile kendi etiketini verebilir. Altında `Caption`: "Adlar bağlantı sırasında karşı tarafın bildirdiği addır." Başlık satırında arama (8+ öğe). Boş: "Henüz bir cihaza bağlanmadınız. Bağlandığınız cihazlar burada adlarıyla listelenir." Her iki modda aynı sayfa (yerel ağ kayıtları `lan:<id>` anahtarıyla ayrı tutulur, satırda "Yerel ağ" çipi).

**Güncelleme kutusu** (sayfanın üstünde, 3j): `info` "Yeni sürüm **0.4.0** hazır. [Ayrıntılar] ×"; zorunlu güncellemede `warn` "Önemli güncelleme: FoxiDesk 0.4.0" (× var, bir sonraki açılışta geri gelir); Ayarlar öğesinde vurgu nokta. **Ayrıntılar** = sheet (3k): logo, sürüm, tarih, kaydırılabilir notlar, "Güncelleme otomatik kurulmaz. Yeni sürümü BT yöneticinizden veya resmi indirme sayfasından alın." [Tamam].

**Kapatma (3l):** Oturum yokken × uygulamayı kapatır. Oturum varken × → sheet: "Bağlantı açık" / "Kapatırsanız Ali Yılmaz'ın bağlantısı kesilir ve FoxiDesk kapanır." [Bağlantıyı kes ve kapat] (Secondary) [Vazgeç] (Primary, varsayılan).

### 5.3 Onay penceresi (host) — panel

520 DIP, her zaman üstte, ekran ortasında, görev çubuğunda görünür, başlık satırında logo + "FoxiDesk — Bağlantı isteği" + yalnızca ×. Zemin `Material.Window` (Mica; yedek `bg`), içerik bölümleri opak.

Yukarıdan aşağı:
1. **Kim:** 48 px baş harf yuvarlağı (`accent-fill` + beyaz; ad yoksa kişi simgesi) + `Type.Panel`: "**Ali Yılmaz — X Bilişim** bu bilgisayara bağlanmak istiyor" / "**Adını belirtmeyen biri** bu bilgisayara bağlanmak istiyor".
2. **Kimlik satırı:** doğrulanmamış → kehribar rozet "ⓘ Kimliği doğrulanmadı" + "Kim olduğunu telefonla veya yüz yüze teyit edin." · doğrulanmış (S3-7) → yeşil rozet "Doğrulanmış firma: X Bilişim Ltd. Şti.".
3. **Güvenlik bilgi kutusu** (§4.10), sabit, kaldırılamaz.
4. **Güvenlik kodu kuyusu:** `surface-2`, "Güvenlik kodu", `Type.Code` `482 913`, yanında sabit açıklama.
5. **İzinler** ("Neye izin veriyorsunuz?" grup etiketi + gruplu kutu, 44 px satırlar, sağda simge): Ekranı görebilir (kilitli ✓, "Her bağlantıda gerekli.") · Fare ve klavyeyi kullanabilir ☐ · Panoyu paylaşabilir ☐ · Dosya gönderebilir ☐ ("İndirilenler klasörünüze dosya bırakabilir."). Hiçbiri işaretli değilse altında göz simgeli satır: "Yalnızca izleyebilir; bilgisayarınızda hiçbir şeye dokunamaz."
6. **Geri sayım:** çubuk + "29 sn sonra otomatik reddedilecek"; son 10 sn kehribar.
7. **Teknik ayrıntılar** (plain, açılır, kapalı başlar): cihaz parmak izi, bağlantı yolu (yerel ağda "Doğrudan · 192.168.1.30").
8. **Düğmeler:** solda plain "🚫 Bu cihazı engelle"; sağda **[Kabul et (yalnızca izleme)]** (Secondary; metin seçili izni söyler: "… (kontrol dahil)") ve en sağda **[Reddet]** (Primary = varsayılan, odakta). Kabul et ilk 1,5 sn pasif; altında 1,5 sn'de dolan 3 px `accent-mark` çizgi.

Durumlar: (a) açılış (4a), (b) karar anı / son 10 sn (4b), (c) ad paylaşılmamış + teknik ayrıntılar açık (4c), (d) dışarıdan iptal → panel kapanır, Bu bilgisayar sayfasında kısa bilgi: "Bağlantı isteği geri çekildi."

### 5.4 Oturum bandı (host, her monitörde)

Üst orta, ekranın üst kenarına yapışık, alt köşeler 12, **opak** `hud-bg` (malzeme değil: her içerik üstünde okunmalı), 44 px, `Elevation` bant gölgesi. İçerik: kırmızı kayıt noktası (hafif hale) · "**Ali Yılmaz** bu bilgisayarı **kontrol ediyor**" / "**görüntülüyor**" · `12:04` tabular · ince ayırıcı + izin simgeleri (verilmeyenler yok) · [Bağlantıyı kes] (Danger). Dosya alınırken metin yanında "⬇ rapor.xlsx ▬▬ %45"; bitince 10 sn "Dosya alındı: rapor.xlsx · [Klasörü aç]". Odak çalmaz, taşınamaz, kapatılamaz, saniyede bir öne gelir, ekran düzeni değişince yeniden kurulur (v1 ile aynı).

Bildirim alanı: oturumda kırmızı noktalı simge; sağ tık menüsü (popover stili) "Bağlantıyı kes", "FoxiDesk penceresini göster". Oturum başında Windows bildirimi: "Ali Yılmaz bu bilgisayara bağlandı. Bağlantıyı istediğiniz an üstteki banttan kesebilirsiniz."

### 5.5 Viewer penceresi (teknisyen)

Pencere başlığı (görev çubuğu için): "Ayşe Demir — Muhasebe (482 913 075) – FoxiDesk" (ad yoksa yalnızca ID). Görünen üst şerit birleşik araç çubuğudur (§4.7). Açılış boyutu çalışma alanının %80'i. Tuval üstündeki durum kartları `Material.Sheet` + `Radius.Sheet`, ortalanmış.

| Durum | Tuval | Araç çubuğu | Maket |
|---|---|---|---|
| **Bağlanılıyor** | Kart: dönen halka, "482 913 075 cihazına bağlanılıyor…", "Genellikle birkaç saniye sürer.", [İptal] | Yalnızca kimlik; "Bağlantıyı kes" pasif | 6b |
| **Onay bekleniyor** | Kart: "Güvenlik kodu" `482 913`, "Karşı tarafın onayı bekleniyor", "Telefonda karşı tarafa ekranındaki kodu okutun. Aynı değilse bağlantıyı kesin.", belirsiz ilerleme, [İptal] | Güvenlik kodu çipi | 6c |
| **Bağlı (kontrol)** | Uzak ekran | Tümü etkin; kalite çipi tıklanınca popover | 6a |
| **Bağlı (yalnızca izleme)** | Uzak ekran | `info` rozet "Yalnızca izleme"; klavye, pano, dosya, Ctrl+Alt+Del pasif; ipucu "Karşı taraf kontrol izni vermedi." | 6d |
| **Görüntü bekleniyor** | İnce dönen halka + "Görüntü bekleniyor…" | Etkin | — |
| **Dosya sürükleniyor** | Kesikli 2 px `accent-mark` çerçeve (`Radius` 14) + yarı saydam vurgu dolgusu + ortada kart: "Bırakın — rapor.xlsx gönderilecek" / "Ayşe Demir'in İndirilenler\FoxiDesk klasörüne · 27,7 MB". İzin yoksa `danger` çerçeve "Dosya gönderilemez — Karşı taraf dosya gönderme izni vermedi."; birden çok dosya/klasör/gönderim sürüyor için §6.2 metni | — | 6e, 6f |
| **Dosya gönderiliyor** | Alt kenarda durum şeridi: simge · "Gönderiliyor: rapor.xlsx" · ilerleme · "12,5 / 27,7 MB · ~20 sn" · [İptal] → başarı (yeşil ✓, 10 sn) / hata (`danger-bg` + §6.2 + [Yeniden gönder]) | "Dosya gönder" vurgulu ama yeni dosya almaz | 6g |
| **Bitti / hata** | Kart: renkli daire içinde simge + başlık + gövde (§6) + [Kapat] [Yeniden bağlan] (Primary) + "Hata kodu: offline". Ret sonrası Yeniden bağlan ikincil + "Tekrar istek göndermeden önce karşı tarafla konuşun." | Pasif; "Bağlantıyı kes" → "Kapat" | 6h |
| **Tam ekran** | Uzak ekran; fare üst kenara gelince araç çubuğu `Material.Toolbar` + alt köşeleri 12 olarak kayarak iner, 2 sn sonra çekilir; iğnelenebilir. Kimlik, güvenlik kodu, "Çık (F11)", "Bağlantıyı kes". | Kompakt | 6i |

**Dosya aktarımı v1 kuralları (S3-2):** yalnızca teknisyenden karşıya; tek seferde **bir** dosya; en fazla 4 GB; klasör yok; kopan aktarım baştan. Görüntü ve fare aktarım sırasında akmaya devam eder.

**Araç çubuğu öğeleri ve metinleri:**

| Öğe | Tür | İpucu / pasif nedeni |
|---|---|---|
| Ad + ID | Metin (iki satır) | — |
| Güvenlik kodu çipi `🔒 482 913` | Çip | "Güvenlik kodu. Karşı tarafın onay penceresindeki kodla aynı olmalı." |
| Kalite `▂▄▆ 28 ms` | Çip → popover | Popover: Gecikme, Kare hızı, Bağlantı yolu "Sunucu üzerinden" / yerel ağda "Doğrudan (yerel ağ)", Şifreleme "Uçtan uca (TLS 1.3)", İzinler. Eşikler: iyi < 80 ms ve ≥ 15 fps (3 çubuk, `success`); orta < 200 ms (2, `warning`); zayıf (1, `danger-text`). Kare hızı yer kazanmak için yalnızca popover'da. |
| Ölçek | Segmentli "Sığdır \| 1:1" | — |
| Monitör | Menü düğmesi "🖥 1 ⌃⌄"; ipucu "Monitör 1 (1920×1080) · birincil"; tek monitörde gizli | — |
| Yenile | Simge | "Ekranı yeniden iste" |
| Tam ekran | Simge | "Tam ekran (F11)" |
| Klavye modu | Menü düğmesi: "Fiziksel (tuş konumu)" / "Metin (farklı klavye düzenleri)" | Pasif: "Karşı taraf kontrol izni vermedi." |
| Pano | Anahtar, **her oturumda kapalı** | Açık: "Kopyaladığınız metin karşı tarafa gider. Parola kopyalamadan önce kapatın." Pasif: "Karşı taraf pano izni vermedi." |
| Dosya gönder… | Simge (paylaş oku) | Etkin: "Karşı tarafın İndirilenler klasörüne bir dosya gönderir (en fazla 4 GB). Pencereye sürükleyip bırakabilirsiniz." Pasif: "Karşı taraf dosya gönderme izni vermedi." |
| Ctrl+Alt+Del | Simge | **Her zaman pasif** (Faz 5): "Ctrl+Alt+Del yalnızca servis modunda gönderilebilir." |
| Bağlantıyı kes | Danger, metinli | — |

### 5.6 Cihaz kimliği değişti (viewer) — sheet

Viewer araç çubuğunun altından inen 500 DIP sheet (7a). Solda `danger-bg` daire içinde ⚠; başlık "Cihazın kimliği değişti"; gövde: "**482 913 075** ID'li cihazın kimlik anahtarı, daha önce bağlandığınız zamankinden farklı. Cihaz yeniden kurulduysa bu normaldir; ama biri araya girmeye çalışıyor da olabilir." Gruplu kutu **"Ne yapmalı?"**: 1) Karşı tarafı telefonla arayın, 2) Bilgisayarı yeniden kurup kurmadığını sorun, 3) Emin değilseniz İptal edin. Parmak izleri yan yana iki mono kuyu ("Kayıtlı" / "Şimdiki"), farklı gruplar `danger-text` kalın. Onay kutusu "Riski anlıyorum, karşı tarafla teyit ettim". Düğmeler: solda Secondary **"Yeni anahtara güven ve bağlan"** (kutu işaretlenene dek pasif), sağda **[İptal]** Primary, varsayılan, odakta. Enter/Esc = İptal.

### 5.7 Ayarlar (ana pencerede sayfa)

Ayrı pencere değil, kenar çubuğundaki **Ayarlar** sayfası (8a–8c). Üstte tam genişlik segmentli denetim: **Genel · Bağlantı · Güvenlik · Güncellemeler · Hakkında**; altında gruplu kutular. Değişiklik olunca sayfanın altında `Material.Toolbar` çubuğu belirir: [Vazgeç] [Kaydet] (Primary). Kaydedilmemiş değişiklikle başka sayfaya geçilirse sheet: "Değişiklikler kaydedilmedi." [Kaydetme] [Kaydet]. Doğrulama satır içi; hatalı alanın bölümü segmentte kırmızı nokta alır (8c).

- **Genel:** Görünüm (Tema: Sistem/Açık/Koyu segmentli) · Görünen ad (alan, "Bağlantı isteğinde karşı tarafa gösterilir; ağdaki listede görünmez. Boş bırakılırsa yalnızca ID'niz görünür." — W-6) · Uzak kontrol: Klavye modu menüsü.
- **Bağlantı:** Mod (iki radyo satırı: "Bu ağda (sunucusuz)" / "Firma sunucusu ile" + seçili satırda sunucu özeti ve "● Bağlı" rozeti). Mod değişince: "Kaydet'e basınca mod değişir; açık bağlantı kesilir ve ID'niz değişebilir." Yerel ağda: "Bu bilgisayarın adresi: 192.168.1.23". Sunucu modunda "Yeni bağlantı kodu" grubu (§5.1 çözümleme + `success` özet + "Kaydet'e basınca bu sunucuya geçilir; açık oturum kesilir. Bu kodu yalnızca BT yöneticinizden alın.") ve açılır "Gelişmiş: elle düzenle" (Sunucu adresi, Port, Sunucu kimliği).
- **Güvenlik:** Engellenen cihazlar (parmak izi kısaltılmış mono + "Engellendi: 27 Kas 2026") — her satırda [Engeli kaldır]. Boş: "Engellenmiş cihaz yok."
- **Güncellemeler:** Güncelleme sunucusu (https; hata "Adres https:// ile başlamalı."), Kanal (Kararlı/Beta segmentli), "Son denetim: bugün 09:12".
- **Hakkında:** Logo, sürüm, [Log klasörünü aç], lisans notları.

### 5.8 Diğer küçük durumlar

- İkinci kopya açılınca: mevcut pencere öne gelir ("zaten çalışıyor" iletisi yalnızca öne getirme başarısızsa).
- Kendi cihazına bağlanma, geçersiz ID: §4.2 satır içi.
- Bilinen cihazlar dosyası açılamadı: Bağlan sayfasının üstünde `danger` bilgi kutusu + [Log klasörünü aç].

---

## 6. Hata mesajları kataloğu

### 6.1 Bağlantı hataları (`Ui.RelayMessage` kodları)

Her kod için **başlık** (rozet/kart başlığı), **gövde** (bugünkü metinden sadeleştirilmiş, son kullanıcı dili) ve **eylem**. Teknik ayrıntı (kod adı) "Ayrıntılar" altında: "Hata kodu: unreachable". v2'de görünüm: viewer tuvalinde kart (6h), Bu bilgisayar sayfasında `danger` bilgi kutusu (3f). Gövde metinleri `RelayMessage`'ın yerini alacak yeni yardımcıya taşınır (`ErrorText(code, hostSide) → (Title, Body, Action)`).

| Kod | Başlık | Gövde (viewer) | Host tarafı farkı | Eylem |
|---|---|---|---|---|
| `offline` | Cihaz çevrimiçi değil | Karşı bilgisayarda FoxiDesk açık olmalı. ID'yi doğru yazdığınızı da kontrol edin. | — | Tekrar dene |
| `rate_limited` | Çok fazla deneme | Lütfen biraz bekleyip tekrar deneyin. | aynı | Tamam |
| `timeout` | Yanıt gelmedi | Sunucu veya karşı cihaz zamanında yanıt vermedi. | "Sunucu zamanında yanıt vermedi." | Tekrar dene |
| `pin` | Sunucunun kimliği doğrulanamadı | Kayıtlı sunucu bilgisi bu sunucuyla eşleşmiyor. BT yöneticinizden yeni bir bağlantı kodu isteyin. | aynı | Ayarları aç (asla "yine de bağlan" yok) |
| `busy` | Cihaz meşgul | Karşı bilgisayarda şu anda başka bir bağlantı var. Daha sonra tekrar deneyin. | — | Tekrar dene |
| `version` | Sürüm uyumsuz | Sunucu bu uygulama sürümüyle çalışmıyor. Uygulamayı güncelleyin. | aynı | Güncelleme ayrıntıları |
| `bad_request` | İstek reddedildi | Sunucu isteği kabul etmedi. Sorun sürerse app.log dosyasını BT ekibinize gönderin. | aynı | Log klasörünü aç |
| `unreachable` | Sunucuya ulaşılamadı | Sunucunun açık olduğundan, adresin doğru olduğundan ve güvenlik duvarının izin verdiğinden emin olun. | + "Arka planda yeniden deneniyor…" | Tekrar dene · Ayarları aç |
| `io` | Bağlantı koptu | Sunucuyla bağlantı kurulamadı veya koptu. | + "Arka planda yeniden deneniyor…" | Tekrar dene |
| `tls` | Güvenli bağlantı kurulamadı | Karşı cihazla şifreli kanal kurulamadı; güvenliğiniz için bağlantı yapılmadı. | — | Tekrar dene |
| `protocol` | Beklenmeyen veri | Karşı cihaz beklenmeyen veri gönderdi; güvenliğiniz için bağlantı kesildi. | — | Kapat |
| `error` | Beklenmeyen hata | Bağlanırken beklenmeyen bir hata oluştu. Ayrıntı app.log dosyasında. | aynı | Log klasörünü aç |
| *(bilinmeyen)* | Bağlantı hatası | Bağlantı kurulamadı (kod: `xyz`). | aynı | Tekrar dene |

Yerel ağ modunda "sunucu" kelimesi geçen mesajlar kullanılmaz; bunların yerine: **"Cihaza ulaşılamadı"** — "192.168.1.23 adresindeki bilgisayara ulaşılamadı. Aynı ağda olduğunuzdan ve orada FoxiDesk'in açık olduğundan emin olun." [Tekrar dene] · Ağ yok: **"Ağ bağlantısı yok"** — "Bir Wi-Fi veya kablolu ağa bağlanın." · **"Bu adresteki cihaz beklenen cihaz değil"** (`LanIdMismatchException`) — "Listedeki ID ile o adresteki cihaz eşleşmedi; güvenliğiniz için bağlanılmadı. Listeyi yenileyip tekrar deneyin." [Listeyi yenile] (asla "yine de bağlan" yok).

**Oturum bitiş nedenleri (viewer):** `user` "Bağlantı sonlandırıldı." · `rejected` "Karşı taraf bağlantıyı reddetti." · `timeout` "Bağlantı zaman aşımına uğradı." · `error` "Bağlantı bir hata nedeniyle kapandı." · `closed` "Bağlantı kapandı." · kimlik değişti + iptal: "Bağlantı iptal edildi: cihaz kimliği değişti." `rejected` için "Yeniden bağlan" düğmesi ikincildir (tekrar tekrar istek göndermek host'ta 3-ret beklemesini tetikler — metin: "Tekrar istek göndermeden önce karşı tarafla konuşun.").

### 6.2 Dosya gönderme mesajları (`FileTransferReasons`, S3-2)

Viewer'daki durum şeridinde (§5.5) ve sürükle-bırak çerçevesinde gösterilir. Metinler bugünkü `ViewerForm` metinleriyle aynıdır (yalnızca başlık eklenir).

| Neden | Başlık (şerit/çerçeve) | Metin | Eylem |
|---|---|---|---|
| başarılı | Dosya gönderildi | "Dosya gönderildi: {ad} (karşı tarafın İndirilenler klasörüne)" | × |
| `Rejected` | Kabul edilmedi | "Karşı taraf dosyayı kabul etmedi." | — |
| `HashMismatch` | Dosya bozuk ulaştı | "Dosya bozuk ulaştı (doğrulama başarısız) ve karşı tarafta silindi. Yeniden deneyin." | Yeniden gönder |
| `TooLarge` | Dosya çok büyük | "Dosya çok büyük (en fazla 4 GB)." | — |
| `Io` | Kaydedilemedi | "Dosya okunamadı ya da karşı tarafta kaydedilemedi (disk dolu olabilir)." | Yeniden gönder |
| `Cancelled` | İptal edildi | "Dosya gönderimi iptal edildi." | — |
| `NoPermission` | İzin yok | "Karşı taraf dosya gönderme izni vermedi." | — |
| `BadName` | Dosya adı güvenli değil | "Dosya adı güvenli değil (ör. CON, NUL gibi ayrılmış ad veya özel karakter). Dosyayı yeniden adlandırıp deneyin." | — |
| `Busy` | Başka dosya gönderiliyor | "Başka bir dosya gönderiliyor; bitmesini bekleyin." | — |
| `ConnectionLost` | Bağlantı koptu | "Bağlantı koptu; dosya gönderilemedi." | — |
| (yerel) birden çok dosya | — | "Tek seferde bir dosya gönderilebilir." | — |
| (yerel) klasör | — | "Klasör gönderilemez; yalnızca tek bir dosya seçin." | — |

---

## 7. Erişilebilirlik

- **Klavye sırası:** Ana pencere: kenar çubuğu (ok tuşları, Enter) → sayfa içeriği (Bu bilgisayar: Kopyala → [host eylemi]; Bağlan: ID alanı → Bağlan → cihaz listesi, ok tuşlarıyla gezilir, Enter bağlanır) → oturum kartındaki "Bağlantıyı kes" → mod rozeti → Ayarlar. Ctrl+1…4 sayfalar arası. Menü tuşu/Shift+F10 liste öğesinin "⋯" menüsü. **Onay paneli:** açılışta odak **Reddet**; Tab sırası Reddet → Kabul et → Bu cihazı engelle → izin kutuları → Teknik ayrıntılar (izinlere Shift+Tab ile ulaşılır). Sheet açıkken odak sheet'te tutulur; Esc güvenli eylem. Viewer: odak uzak ekrandayken tuşlar karşıya gider; araç çubuğuna fareyle veya Alt+Tab ile dönüş (§11).
- **Odak görünürlüğü:** §3.6 halkası (2 px `focus`); hiçbir öğede `FocusVisualStyle={x:Null}` yok. Vurgu "Grafit" seçilse de odak halkası yüzeye karşı ≥ 3:1'dir (§3.3).
- **Narrator (UI Automation):** her simge düğmede `AutomationProperties.Name` (ipucuyla aynı); durum rozeti `LiveSetting=Polite`; hata kutusu ve onay paneli açılışı `Assertive`. ID `AutomationProperties.Name="ID'niz: 482 913 075"`. Geri sayım 10 sn'de bir okunur. Onay paneli açılınca sırasıyla: başlık, kimlik satırı, **güvenlik bilgi kutusu ("Güvenlik notu: …")**, güvenlik kodu, "Reddet düğmesi". Kenar çubuğu UIA'da `List` + `ListItem` (`IsSelected`); segmentli denetim `RadioButton` grubu.
- **Hedef boyutu:** en az 44 × 44 DIP (§3.7).
- **DPI:** %100–%200 ve monitörler arası geçiş (Per-Monitor V2). Simgeler vektör (`Path`/`Geometry`, 1,5 DIP çizgi, `StrokeLineJoin=Round`); bitmap yok.
- **Metin boyutu:** Windows "Metin boyutu" (%100–%225) izlenir; kaydırılabilir alanlar, `TextWrapping=Wrap`, sabit yükseklik yok. Dar pencerede kenar çubuğu yalnızca simgelere daralır (ipuçlarıyla).
- **Saydamlık kapalı:** Malzemeler §3.2 düz yedeklerine döner; düzen değişmez.
- **Yüksek karşıtlık:** `SystemParameters.HighContrast` true ise özel renk/vurgu sözlüğü yerine `SystemColors` sözlüğü: zemin `WindowBrush`, metin `WindowTextBrush`, düğme `ButtonFace/ButtonText`, vurgu ve odak `HighlightBrush/HighlightTextBrush`, pasif `GrayTextBrush`. Mica, gölge, yarı saydamlık, parıltı kapanır; tüm kenarlar 1 → 2 px. **Güvenlik bilgi kutusu** 2 px `WindowTextBrush` çerçeve + kalkan simgesiyle; "Bağlantıyı kes" çerçeveli + simgeli kalır. Oturum bandı `WindowBrush` + 2 px kenar (maket 10b).
- **Renk körlüğü:** durumlar renk + simge + metin; kalite çubukları sayıyla.
- **Hareket:** Animasyon efektleri kapalıysa sheet ve araç çubuğu anında görünür.

---

## 8. Bozulmaması gereken güvenlik kuralları (UI)

WinForms'tan **birebir** taşınır (ADR-007); v2 görsel değişiklikleri bunların hiçbirini gevşetmez. S3-5 kabulünde liste tek tek kontrol edilir; `TESTING.md` §2–§3 adımları geçerli kalır.

1. Onay panelinde **varsayılan odak ve varsayılan düğme Reddet**; **Enter ve Esc reddeder**; × ile kapatmak reddeder. `IsDefault`/`IsCancel` yalnızca Reddet'te. Reddet renkli (Primary) düğmedir; Kabul et hiçbir zaman renkli/varsayılan olmaz.
2. **Kabul et ilk 1,5 sn pasif.**
3. **30 sn** yanıt yoksa otomatik ret; dışarıdan iptal ret sayılmaz.
4. **Güvenlik bilgi kutusu (dolandırıcılık uyarısı) metni sabit** (§2) ve ayarlardan/temadan/vurgu renginden/firma markasından kaldırılamaz, gizlenemez, kapatılamaz, açılır alana konamaz; doğrulanmış firmada da görünür. Yalnızca tonu değişti (büyük harf ve kırmızı dolgu kaldırıldı).
5. **İzinler varsayılan kapalı:** yalnızca ekran görüntüleme (kontrol, pano, dosya ☐). Görüntüleme kaldırılamaz.
6. **Art arda 3 ret → 10 dk otomatik ret**; arayüzde bunu kaldıran düğme yok.
7. **Oturum bandı her monitörde**, her zaman üstte, **opak** (malzeme/saydamlık yok), odak çalmaz, taşınamaz, kapatılamaz, saniyede bir öne gelir, ekran düzeni değişince yeniden kurulur; "Bağlantıyı kes" her bantta.
8. Bildirim alanı simgesi + oturum başı bildirimi; ana pencerede oturum kartı **her sayfada**; gizli mod ve ekran karartma yok.
9. Karşı taraftan gelen metin (ad, firma) **erişim tuşu olarak yorumlanmaz** (W-5) ve `TextSanitizer`'dan geçmiş hâliyle gösterilir; uzun ad kırpılır ama ilk 40 karakter her zaman görünür.
10. Görünen ad varsayılanı boş (W-6); ayar metni adın ağdaki listede yayınlanmadığını söyler.
11. Viewer'da **pano paylaşımı her oturumda kapalı başlar** (W-1); host izni tek başına açmaz.
12. Cihaz kimliği değişti: varsayılan **İptal** (renkli), güven düğmesi onay kutusu işaretlenene dek pasif.
13. Sunucu kimliği (pin) hatasında "yine de bağlan" seçeneği **yok**.
13a. **Dosya izni varsayılan kapalı**; dosyalar yalnızca `İndirilenler\FoxiDesk\` klasörüne, Mark-of-the-Web ile. UI gelen dosyayı asla otomatik açmaz/çalıştırmaz; yalnızca "Klasörü aç".
13b. **Yerel ağ modu:** keşif duyurusu yalnızca ID + port taşır (W-6); "Bu ağdaki cihazlar" listesinde **ad, baş harf, firma rozeti veya onay işareti gösterilmez** — yalnızca ID, IP ve son görülme. Listeden tıklamak yalnızca bağlantı *isteği* gönderir: onay paneli, güvenlik kodu, bant ve tüm kurallar aynen geçerlidir. Viewer, TLS'te ID'yi doğrular (`LanIdMismatch` → §6 "Bu adresteki cihaz beklenen cihaz değil"). Yerel ağda bulunan bir cihaz onay panelinde "Doğrulanmış" görünemez.
13c. Mod rozeti her zaman görünür; kullanıcı hangi modda (ve hangi sunucuda) olduğunu her an bilir.
14. Bağlantı kodu yapıştırıldığında sunucu değişikliği açıkça özetlenir ve "yalnızca BT yöneticinizden alın" uyarısı gösterilir.
15. Ctrl+Alt+Del düğmesi servis modu gelene dek pasif ve nedeni yazılı.
16. **Vurgu rengi seçimi güvenlik anlamlarını değiştiremez:** Danger kırmızısı, güvenlik kutusunun kehribarı ve banttaki kırmızı nokta her vurgu seçeneğinde aynıdır; vurgu rengi hiçbir zaman "tehlike/uyarı" anlamında kullanılmaz.

---

## 9. WPF uygulama notları (S3-5 için)

**Kaynak sözlükleri (yeni bağımlılık yok, ADR-006):**
```
FoxiDesk.Desktop/Themes/
  Tokens.xaml              ← Space.*, Radius.*, Type.* (Style), Elevation.* (DropShadowEffect yerine §9 not), boyutlar
  Colors.Light.xaml        ← nötr + durum renkleri (§3.4 açık)
  Colors.Dark.xaml         ← aynı anahtarlar (§3.4 koyu)
  Accent.Indigo.xaml       ← Accent.Fill/FillHover/Text/Subtle/SubtleText/Mark × Light/Dark (§3.3; ürün sahibinin seçtiği TEK dosya)
  Colors.HighContrast.xaml ← aynı anahtarlar → {x:Static SystemColors.*BrushKey}
  Controls.xaml            ← ControlTemplate'ler
```
- `App.xaml` `MergedDictionaries`: Tokens + Colors.{tema} + Accent + Controls. Renkler **her zaman `DynamicResource`**; tema değişince `Colors.*` ve vurgunun Light/Dark alt kümesi yer değiştirir. Tema algılama: `AppsUseLightTheme` + `SystemEvents.UserPreferenceChanged`; yüksek karşıtlık `SystemParameters.StaticPropertyChanged`; saydamlık `EnableTransparency` (aynı olayda yeniden okunur).
- **Logo rengi** `brand.json` `primary`'den (`Brand.Color`); vurgu sözlüğünden **bağımsız**. Firma logolu sürümde vurgu değişirse §3.3 tablosu yeniden ölçülmeli (CI'da küçük karşıtlık testi önerilir: her `Accent.*.xaml` için fill/beyaz ≥ 4,5, text/surface ≥ 4,5, mark/surface ≥ 3).
- **Malzeme (Mica) — pencere başına:**
  1. `WindowChrome` (`CaptionHeight=52`, `GlassFrameThickness=-1`, `ResizeBorderThickness` sistemden, `UseAeroCaptionButtons=False`; pencere düğmeleri kendi şablonumuz, sağda).
  2. `SourceInitialized`'da `HwndSource.CompositionTarget.BackgroundColor = Colors.Transparent`, pencere `Background="Transparent"`; kök `Grid`'in kenar çubuğu sütunu `Material.Sidebar` tonu (yarı saydam fırça), içerik sütunu opak `pane`.
  3. Derleme ≥ 22621 ise `DwmSetWindowAttribute(hwnd, 38 /*SYSTEMBACKDROP_TYPE*/, 2 /*MAINWINDOW*/)`; koyu temada ayrıca `20 /*USE_IMMERSIVE_DARK_MODE*/ = 1`. 22000 ≤ derleme < 22621 ise yalnızca `33 /*WINDOW_CORNER_PREFERENCE*/ = 2 (ROUND)`.
  4. **Yedek:** HRESULT başarısızsa, Windows 10'da, saydamlık kapalıyken, yüksek karşıtlıkta → pencere `Background` = düz `bg`, kenar çubuğu = düz `sidebar`. Bu karar tek bir `BackdropService.Apply(Window)` içinde; tema/ayar değişince yeniden çağrılır.
  - Onay paneli ve sihirbaz da `MAINWINDOW` (Mica) kullanır; popover/menü (`Popup`) **düz** `surface` + gölge (WPF `Popup` ayrı HWND'dir, Acrylic güvenilir değil). Oturum bandı **asla** malzeme kullanmaz (kural 7).
  - .NET 9+ `ThemeMode` (Fluent) değerlendirildi: Mica'yı kendisi uygular ama deneysel (`WPF0001`, uyarılar hata sayıldığından bastırma gerekir) ve kendi şablonlarımızla çakışır. **Kullanılmaz**; ileride kararlı olursa yeniden bakılır.
- **Köşeler (ödünleşim):** Üst düzey pencerelerde DWM yarıçapı **sabit ~8 px**'tir (`DWMWCP_ROUND`); maketteki 10 px pencere köşesi Windows 11'de 8 px görünür, Windows 10'da köşesiz. 10–12 px yalnızca pencere *içindeki* yüzeylerde (sheet, gruplu kutu, popover, tuval kartı, bant). `AllowsTransparency=True` ile özel köşe **kullanılmaz** (katmanlı pencere: Mica'yı kapatır, performans ve DPI sorunları).
- **Sheet:** ayrı pencere değil; pencerenin kök `Grid`'inde üst katman (`Panel.ZIndex`), arkasında `scrim` `Border`, sheet `CaptionHeight`'ın hemen altına hizalı, `TranslateTransform` ile 12 px kayarak gelir (animasyon ayarına bağlı). Açıkken alttaki içerik `IsEnabled=False` + `KeyboardNavigation.TabNavigation=Cycle` sheet içinde. Esc = güvenli eylem.
- **Gölgeler:** `DropShadowEffect` yazılım/GPU maliyeti nedeniyle yalnızca sheet ve popover'da (her biri tek efekt); düğme "gölgesi" 1 px alt kenar `Border` ile taklit edilir.
- **Yazı tipi:** `FontFamily="Segoe UI Variable Text, Segoe UI"` (gövde), `"Segoe UI Variable Display, Segoe UI"` (≥ 20 px), `"Segoe UI Variable Small, Segoe UI"` (< 12 px). WPF'te tracking yok; optik aileler bunu karşılar (§3.5). **Yeni yazı tipi dosyası eklenmez.**
- **Simgeler:** `Path` geometrileri, 24 birimlik ızgara, `StrokeThickness=1.5`, `StrokeStartLineCap/EndLineCap=Round`, `StrokeLineJoin=Round`, renk `DynamicResource`. SF Symbols kullanılmaz (Apple lisansı yalnızca Apple platformları için); maketteki simgeler bu proje için çizildi.
- **Şablonlanacak denetimler:** `Button` (Primary/Secondary/Danger/Plain/Icon), `ToggleButton` (araç çubuğu anahtarı), `RadioButton` (segmentli denetim bölümü, seçim kartı), `ListBox`/`ListBoxItem` (kenar çubuğu, cihaz listeleri), `TextBox` (+ `IdTextBox`: `PreviewTextInput`, `DataObject.Pasting`, 3-3-3, imleç koruma), `CheckBox` (44 px açıklamalı satır), `ComboBox`/`ContextMenu` (monitör, klavye modu, ⋯), `ProgressBar`, `ToolTip`, `ScrollViewer` (ince kaydırma çubuğu), `Window` (`WindowChrome`). Yeni `UserControl`'ler: `Sidebar`, `SegmentedControl`, `GroupBox`(inset), `StatusPill`, `Callout` (+ `SecurityNotice`: metni sabitten alır, `Visibility` bağlanamaz), `Sheet`/`SheetHost`, `SecurityCodeView`, `QualityIndicator`, `TransferStrip`, `SessionCard`.
- **W-5 (WPF'e özgü!):** `Label`, `Button`, `CheckBox`, `MenuItem` içeriğindeki `_` erişim tuşu sayılır. Karşı taraftan gelen ad/firma **yalnızca `TextBlock`** ile; `Label`/`Content` ile asla. Kenar çubuğu oturum kartı ve Cihazlar listesi de buna dahildir.
- **Onay paneli:** `Topmost=True`, `ShowActivated=True`, `WindowStartupLocation=CenterScreen`, `ResizeMode=NoResize`, `WindowChrome` (yalnızca × düğmesi); Reddet: `IsDefault=True`, `IsCancel=True`, `Loaded`'da `Keyboard.Focus`. Kabul et `DispatcherTimer` ile (UTC). `Closing` → karar yoksa ret.
- **Oturum bandı:** `WindowStyle=None`, `AllowsTransparency=False`, `ShowInTaskbar=False`, `ShowActivated=False`, `Topmost=True`; `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`; `WM_MOUSEACTIVATE → MA_NOACTIVATE`; `SC_MOVE/SC_CLOSE` engeli; alt köşe yuvarlaklığı içerik `Border`'ında (pencere köşeleri `DWMWCP_DONOTROUND`), zemin opak `hud-bg`.
- **Uzak ekran:** `WriteableBitmap` + `Image` (Faz 7'de `D3DImage`); Sığdır'da `HighQuality`, 1:1'de `NearestNeighbor`. Klavye kancası mevcut `RemoteView` mantığından.
- **DPI:** `app.manifest` `PerMonitorV2`; bant `DpiChanged`'de yeniden konumlanır.
- **Ekran görüntüsü modu (S3-5):** `--screenshots <klasör>` her durumu sahte verilerle (`482 913 075`, "Ali Yılmaz — X Bilişim") açık ve koyu temada, %100 ve %150 DPI'da, **Mica açık ve düz yedek** olarak kaydetmeli; maketle karşılaştırılır. CI runner'da Mica olmayabilir: yedek görüntü esas alınır.

---

## 10. Mevcut arayüzde bulunan sorunlar (WinForms)

| # | Sorun | Yer | Yeni tasarımda |
|---|---|---|---|
| U-1 | Durum yalnızca renkli küçük bir metin; oturumdayken ana penceredeki durum kırmızı metin ama orada **"Bağlantıyı kes" düğmesi yok** (yalnızca bant ve tepsi menüsü). | `MainForm.cs:298` `SetStatus` | "Bu bilgisayar" sayfasında rozet + büyük "Bağlantıyı kes" + kenar çubuğu oturum kartı (her sayfada) |
| U-2 | ID doğrulama, kendi ID'ye bağlanma ve "relay ayarlı değil" uyarıları **modal `MessageBox`**. | `MainForm.cs:399–425` `ConnectTo` | Satır içi hata (§4.2) |
| U-3 | İlk açılışta Ayarlar penceresi kendiliğinden açılıyor; son kullanıcıdan IP, port ve **64 karakterlik pin** isteniyor. | `MainForm.cs:157` `OnShown`, `SettingsForm.cs` | Bağlantı kodu sihirbazı (§5.1) |
| U-4 | Art arda 3 ret sonrası 10 dk boyunca istekler **sessizce** reddediliyor; host kullanıcısı neden kimsenin bağlanamadığını bilmiyor, teknisyen yalnızca "reddetti" görüyor. | `ConsentPromptAdapter.cs` `AskAsync`/`Record` | "Bu bilgisayar" sayfasında kehribar "Yeni istekler durduruldu (kalan 8 dk)" — kaldırma düğmesi yok |
| U-5 | Tam ekranda araç çubuğu ve durum çubuğu tamamen gizleniyor; **çıkış yalnızca F11** ile ve bu hiçbir yerde yazmıyor. "Bağlantıyı kes" tam ekranda erişilemez. | `ViewerForm.cs:497` `ToggleFullscreen` | Üstten inen otomatik gizlenen araç çubuğu + "F11 ile çıkın" ipucu |
| U-6 | Bağlantı başarısız olunca viewer'da **"Yeniden bağlan" yok**; pencereyi kapatıp ana pencereden tekrar başlamak gerekiyor. Bağlanırken "İptal" yok (yalnızca pencereyi kapatmak). | `ViewerForm.cs:394` `Fail`, `ConnectAsync` | Tuval kartında [Yeniden bağlan] [Kapat], bağlanırken [İptal] |
| U-7 | Onay penceresinde son kullanıcıya **cihaz parmak izi** (onaltılık) gösteriliyor — gereksiz teknik gürültü. | `ConsentForm.cs:100` | "Teknik ayrıntılar" altında |
| U-8 | "Kontrol edebilir" işaretlenmediğinde bunun ne demek olduğu yazmıyor; Kabul et düğmesi hangi izinle kabul edildiğini söylemiyor. | `ConsentForm.cs` | "Yalnızca izleyebilir…" bilgisi + "Kabul et (yalnızca izleme)" |
| U-9 | Oturum bandı "FoxiDesk ile bağlı: X" diyor; karşı tarafın **izlediği mi kontrol ettiği mi** bantta görünmüyor. | `SessionBanner.cs:178` `UpdateText` | "… görüntülüyor" / "… kontrol ediyor" + izin simgeleri |
| U-10 | Viewer durum çubuğu tek uzun satır ("Bağlı: … · Güvenlik kodu: … · İzinler: …"); dar pencerede kesiliyor. Bağlantı kalitesi (gecikme/fps) hiç yok. | `ViewerForm.OnConsent` | Araç çubuğunda ayrı çipler + kalite göstergesi |
| U-11 | Pasif araç düğmelerinin bir kısmında **neden pasif olduğu yazmıyor** (Klavye modu kontrol izni yokken). Ctrl+Alt+Del ipucu "Faz 5" gibi iç terim kullanıyor. | `ViewerForm.cs` `SetControlsEnabled`, `:102` `_cadButton` | Her pasif öğede kullanıcı diliyle neden |
| U-12 | Güncelleme şeridi sabit `LightYellow`/`MistyRose` (koyu temada/yüksek karşıtlıkta uyumsuz); ayrıntılar `MessageBox`. | `UpdateNotifier.cs:38, 140, 148` | `Callout` + ayrıntı sheet'i |
| U-13 | Son bağlantılar listesi düz metin (`"482 913 075   —   Ad"`), yalnızca çift tık/Enter; **yeniden adlandırma ve listeden kaldırma yok**, boş durum metni yok. | `MainForm.cs:151, 439` | "Cihazlar" sayfası (§4.9): yeniden adlandır, kaldır, boş durum |
| U-14 | "Kopyala"ya basınca geri bildirim yok (panoya gitti mi?). | `MainForm.cs:447` `CopyId` | "✓ Kopyalandı" 2 sn |
| U-15 | Oturum sürerken ana pencere kapatılınca **uyarısız** uygulama kapanıyor ve oturum kesiliyor. | `MainForm.cs:475` `OnFormClosing` | Kapatma sheet'i (§5.2) |
| U-16 | Onay penceresinde Reddet kırmızı dolu (tehlike rengi) — güvenli eylemi "tehlikeli" gibi gösteriyor; Kabul et ise sade. Görsel anlam tersine. | `ConsentForm.cs:136–141` | Reddet renkli varsayılan (Primary) düğme; kırmızı yalnızca "Bağlantıyı kes"te |
| U-17 | Ana metinlerde "relay", "pin", "app.log" gibi teknik terimler son kullanıcıya gösteriliyor. | `Ui.RelayMessage`, `MainForm.SetStatus` | "Sunucu"; teknik kod "Ayrıntılar"da |
| U-18 | Renkler (`Color.SeaGreen`, `DarkGoldenrod`, `DimGray`) tema/karşıtlık düşünülmeden sabit; `DarkGoldenrod` beyaz üzerinde ~3,3:1 (AA altı). | `MainForm.SetStatus` | §3 belirteçleri |
| U-19 | Onay penceresindeki dolandırıcılık uyarısı büyük harfli ve kırmızı dolu; ürün sahibi "bağırıyor, yersiz" buldu. Kullanıcı uyarıyı "reklam gibi" görüp okumadan geçebilir. | `ConsentForm.cs:12` `ScamWarning` | Sakin kehribar güvenlik kutusu, bağlama oturan metin (§4.10) |

---

## 11. Açık sorular (ürün sahibi / proje yöneticisi)

1. **Vurgu rengi (v2, ürün sahibi kararı):** Mavi · İndigo · Turkuaz · Grafit · Turuncu? Öneri **İndigo** (§3.3). Seçilen renk tek `Accent.*.xaml` olur; uygulama içinde kullanıcıya renk seçimi sunulması önerilmez (her renk için ayrı karşıtlık/ekran görüntüsü testi gerekir).
2. **Güvenlik kutusu metni (v2):** Yeni metin (§2) onaylanırsa S3-5'te `ScamWarning` sabiti ve onu doğrulayan test güncellenir. PLAN §5 kural 12 açısından metin kaldırılmıyor, yalnızca yeniden yazılıyor — PM onayı yeterli mi, yoksa `threat-model.md`/`security-checklist.md`'ye not mu düşülmeli? (Öneri: checklist satırına "metin v2" notu.)
3. **Bağlantı kodu biçimi:** IPv6 ve alan adı yazımı (`FOXI1:[::1]:8443:…`, `FOXI1:relay.firma.com.tr:443:…`)? S3-6 ile kesinleşmeli. Kod güncelleme sunucusu adresini de taşımalı mı?
4. ~~Dosya aktarımı hedef klasörü~~ — **çözüldü (S3-2):** `İndirilenler\FoxiDesk\`.
5. **Viewer'da klavyeyle araç çubuğuna geçiş:** yerelde kalan bir kısayol (ör. Ctrl+Alt+Home) gerekiyor mu? Şu an yalnızca F11 yerelde.
6. **Oturum sırasında izin daraltma** ("Kontrolü geri al") protokol değişikliği ister; v0.5'e mi?
7. **Doğrulanmış firma rozeti** S3-7 ile gelir; o zamana dek onay panelinde her zaman "Kimliği doğrulanmadı" yazar (evet varsayıldı).
8. **Yerel ağ modu:** (a) Host ağda görünürlüğü kapatabilmeli mi ("Ağda görünme; yalnızca ID/IP ile bağlanılabilsin")? Maket her zaman görünür varsayar. (b) ~~ID ataması~~ — **çözüldü (S3-0):** SPKI'den türetilen kendini doğrulayan ID (`protocol.md` §5.1). (c) ~~Keşifte ad~~ — **çözüldü (W-6):** duyuruda yalnızca ID + port; liste ad göstermez. (d) Ortak (public) ağ profilinde keşif kapatılmalı mı? (e) **Yeni:** "Bu ağdaki cihazlar" listesinde, ID'si **Cihazlar**'da kayıtlı bir cihaz için *yerelde saklanan* adı göstermek ("Daha önce bağlandınız: Ayşe Demir") ister misiniz? Ad ağdan gelmediği için W-6'yı bozmaz ve TLS'te ID doğrulanır; ama maket şimdilik istenen kurala uyar (listede hiç ad yok).
9. **Kenar çubuğu:** "Bağlan" ve "Cihazlar" ayrı mı kalsın, yoksa tek "Bağlan" sayfasında segmentli "Bu ağdaki cihazlar | Son cihazlar" mı olsun? Maket ayrı sayfa önerir (ürün sahibinin önerdiği 4 öğe); tek sayfa daha az tık, ayrı sayfa daha az kalabalık.
