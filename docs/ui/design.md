# FoxiDesk arayüz tasarım sistemi (S3-4)

> **Durum:** İncelemede · 2026-12-01 · Rol: UI/UX tasarımcı
> **Kapsam:** (S3-2 dosya gönderme ve S3-0 yerel ağ modu dahil) ADR-007'deki yeni WPF masaüstü uygulamasının (`FoxiDesk.Desktop`, S3-5) görsel dili, bileşenleri ve **tüm ekranları/durumları**.
> **Maketler:** `docs/ui/mockups.html` (tarayıcıda açın; sağ üstten açık/koyu tema).
> **Ürün adı** `brand/brand.json`'dan gelir (`Brand.ProductName`). Bu belgede ve maketlerde örnek olarak "FoxiDesk" yazılır; kodda asla sabit yazılmaz.

İçindekiler: 1 İlkeler · 2 Ses tonu ve Türkçe metin kuralları · 3 Tasarım belirteçleri (token) · 4 Bileşenler · 5 Ekranlar ve durumlar · 6 Hata mesajları kataloğu · 7 Erişilebilirlik · 8 Bozulmaması gereken güvenlik kuralları · 9 WPF uygulama notları · 10 Mevcut arayüzde bulunan sorunlar · 11 Açık sorular

---

## 1. Tasarım ilkeleri

1. **Tek bakışta "şimdi ne yapmalıyım?"** Her ekranda tek bir birincil eylem vardır. Durum her zaman bir cümleyle ve bir renkli rozetle (pill) yazılır: *Bağlantı bekleniyor*, *Biri bağlanmak istiyor*, *Ali Yılmaz bağlı*.
2. **İki kullanıcı, iki yoğunluk.** Destek alan kişi (host) için büyük yazı, az seçenek, teknik terim yok. Teknisyen (viewer) için sıkı araç çubuğu, kısayollar, ayrıntılar bir tık uzakta. Aynı pencerede üstte host bölümü, altta teknisyen bölümü durur.
3. **Güvenli seçenek kolay seçenektir.** Varsayılan her zaman reddetmek, yalnızca izlemek, panoyu kapalı tutmaktır. Riskli eylem (kabul et, yeni anahtara güven) bilinçli bir tık ister; Enter/Esc asla riskli eylemi seçmez.
4. **Her zaman görünür, her zaman kesilebilir.** Oturum sürerken her monitörde bant, bildirim alanında simge ve ana pencerede kırmızı "Bağlantıyı kes" vardır. Gizli durum yoktur (PLAN §5 kural 1).
5. **Hata, çözümle birlikte gelir.** Her hata mesajı: ne oldu (başlık) + neden/ne yapmalı (gövde) + bir düğme (Tekrar dene, Ayarları aç…). Kalıcı modal `MessageBox` yerine pencere içi, satır içi mesaj kullanılır.
6. **Sakin yüzey, tek vurgu rengi.** Nötr gri yüzeyler; vurgu yalnızca marka turuncusu. Kırmızı yalnızca tehlike ve "Bağlantıyı kes" için, yeşil yalnızca "hazır/başarılı" için. Renk tek başına anlam taşımaz; her zaman simge + metin eşlik eder.
7. **Sistemle uyumlu.** Windows 11 görünümü (Fluent): Segoe UI Variable, yuvarlak köşeler, Mica; sistemin açık/koyu teması, metin boyutu, DPI ve yüksek karşıtlık ayarları izlenir.

---

## 2. Ses tonu ve Türkçe metin kuralları

**Ton:** Sakin, kısa, yardımsever. Suçlamaz ("Yanlış girdiniz" değil, "9 haneli bir ID girin"). Korkutmaz ama güvenlik uyarılarında net ve kararlıdır.

| Kural | Doğru | Yanlış |
|---|---|---|
| **"Siz" dili** (mevcut uygulamayla tutarlı). Emir kipi -in/-ın: | "ID'nizi destek veren kişiye söyleyin." | "ID'ni söyle." |
| Düğme = **fiil**, cümle düzeni (yalnızca ilk harf büyük) | "Bağlantıyı kes", "Kabul et", "Tekrar dene" | "TAMAM", "Bağlantıyı Kes" |
| Süren işlem üç nokta karakteriyle (`…`, tek karakter) | "Bağlanılıyor…" | "Bağlanılıyor..." |
| Durum cümlesi özne + yüklem, kısa | "Ali Yılmaz bağlı · 12:04" | "Bağlantı durumu: aktif (kullanıcı: Ali Yılmaz)" |
| Son kullanıcıya teknik terim yok; gerekiyorsa "Ayrıntılar" altında | "Sunucuya ulaşılamadı" | "TCP connect failed (relay)" |
| "Relay" kelimesi yalnızca Ayarlar > Gelişmiş ve hata ayrıntılarında. Ana metinlerde **"sunucu"** | "Sunucunun kimliği doğrulanamadı." | "Relay SPKI pini uyuşmuyor." |
| Kesme işareti özel adlarda ve kısaltmalarda | "ID'niz", "Ali Yılmaz'ın", "app.log dosyası" | "IDniz" |
| Sayı ve tarih Türkçe biçim | "12,5 MB", "%45", "Dün 14:20", "30 sn" | "12.5MB", "45%" |
| ID her yerde 3-3-3: `482 913 075`; güvenlik kodu 3-3: `482 913` | | `482913075` |
| Büyük harfle bağırma yok; vurgu kalın yazıyla. **İstisna:** sabit dolandırıcılık uyarısı (`ConsentForm.ScamWarning`) birebir korunur | | |
| Karşı tarafın adı yoksa: "Adını belirtmeyen biri" (cümle başında), "adını belirtmeyen biri" (cümle içinde) | | "?" , "Bilinmeyen" |
| Olumsuz eylemler açık: | "Reddet", "Bu cihazı engelle" | "Hayır", "Kapat" (ret anlamında) |

**Sabit metinler (değiştirilemez):**
- Dolandırıcılık uyarısı: *"Bu kişiyi tanımıyorsanız REDDEDİN. Bankanız veya devlet kurumları sizi asla bu şekilde aramaz."*
- Güvenlik kodu açıklaması: *"Bu kod, bağlanan kişinin ekranındaki kodla birebir aynı olmalı. Farklıysa reddedin."*

---

## 3. Tasarım belirteçleri (design tokens)

Adlar WPF `ResourceDictionary` anahtarlarıyla aynıdır (`Color.*`, `Brush.*`, `Space.*` …). Maketlerde aynı adlar CSS değişkeni olarak (`--bg`, `--accent-fill` …) kullanılır.

### 3.1 Marka (brand.json)

| brand.json | Değer | Kullanım |
|---|---|---|
| `primary` | `#E8641B` | Logo, ilerleme çubuğu, seçili gösterge, odak dışı vurgu çizgileri (beyaz üstünde 3,35:1 → yalnızca **metin olmayan** öğeler, WCAG 1.4.11 ≥ 3:1). |
| `dark` | `#1F2328` | Açık temada ana metin; oturum bandı zemini. |
| `light` | `#FFFFFF` | Açık temada kart yüzeyi. |
| `danger` | `#D1242F` | Açık temada tehlike düğmesi zemini (beyaz metin 5,24:1). |

> **Karar:** `#E8641B` üzerine beyaz metin 3,35:1 ile AA'yı geçmez. Bu yüzden düğme zemini ve vurgu metni için türetilmiş, biraz koyu tonlar kullanılır (`accent-fill`, `accent-text`). Marka rengi yine her ekranda görünür (logo, ilerleme, seçim).

### 3.2 Renkler — açık tema

| Token | Değer | Kullanım | Karşıtlık (AA ≥ 4,5 metin, ≥ 3 öğe) |
|---|---|---|---|
| `bg` | `#F3F3F3` | Pencere zemini (Mica yoksa) | — |
| `surface` | `#FFFFFF` | Kart, iletişim kutusu | — |
| `surface-2` | `#F6F8FA` | İç içe alan, liste hover, araç çubuğu | — |
| `border` | `#D8DEE4` | Kart kenarı, ayırıcı (dekoratif) | — |
| `border-strong` | `#8C959F` | Metin kutusu kenarı | beyaz üzerinde 3,04 ✔ (öğe) |
| `text` | `#1F2328` | Ana metin | `surface` 15,80 ✔ · `bg` 14,24 ✔ |
| `text-2` | `#57606A` | İkincil metin, etiket | `surface` 6,39 ✔ · `bg` 5,76 ✔ · `surface-2` 6,00 ✔ |
| `text-3` | `#6E7781` | Açıklama/yardım metni | `surface` 4,55 ✔ |
| `accent` | `#E8641B` | Marka vurgusu (metin olmayan) | `surface` 3,35 ✔ (öğe) |
| `accent-fill` | `#C4500F` | Birincil düğme zemini | beyaz metin 4,67 ✔ |
| `accent-fill-hover` / `-pressed` | `#B8470B` / `#A33F0A` | Durumlar | beyaz 5,32 / 6,42 ✔ |
| `accent-text` | `#B8470B` | Bağlantı, vurgu metni | `surface` 5,32 ✔ · `bg` 4,80 ✔ |
| `accent-subtle` | `#FFF1E8` | Seçili liste öğesi, vurgu rozeti zemini | `#8B3A0A` metin 7,02 ✔ |
| `success` | `#17702F` | "Hazır" metni/simgesi | `surface` 6,19 ✔ · `success-bg` 5,45 ✔ |
| `success-bg` | `#E6F4EA` | Başarı rozeti zemini | |
| `warning` | `#7D4E00` | Uyarı metni | `surface` 7,09 ✔ · `warning-bg` 6,47 ✔ |
| `warning-bg` | `#FFF4D6` | Uyarı şeridi | `text` 14,42 ✔ |
| `danger` | `#D1242F` | Tehlike düğmesi zemini | beyaz 5,24 ✔ |
| `danger-text` | `#B42318` | Hata metni | `surface` 6,57 ✔ · `danger-bg` 5,76 ✔ |
| `danger-bg` | `#FDECEC` | Hata şeridi/kartı | |
| `info` | `#0B5CAD` | Bilgi metni/simgesi | `surface` 6,67 ✔ · `info-bg` 5,85 ✔ |
| `info-bg` | `#E8F1FB` | Bilgi şeridi | |
| `banner-bg` / `banner-text` | `#1F2328` / `#FFFFFF` | Oturum bandı (her iki temada aynı) | 15,80 ✔ |
| `focus-outer` / `focus-inner` | `#1F2328` / `#FFFFFF` | Odak halkası | |

### 3.3 Renkler — koyu tema

| Token | Değer | Karşıtlık |
|---|---|---|
| `bg` | `#1B1E23` | — |
| `surface` | `#24282E` | — |
| `surface-2` | `#2D3239` | — |
| `border` | `#3D444D` | — |
| `border-strong` | `#8C959F` | `surface` 4,88 ✔ |
| `text` | `#E6EDF3` | `surface` 12,53 ✔ · `bg` 14,14 ✔ |
| `text-2` | `#A5AFBA` | `surface` 6,66 ✔ |
| `text-3` | `#8B949E` | `surface` 4,81 ✔ |
| `accent` | `#F28C4E` | `bg` 6,87 ✔ |
| `accent-fill` | `#F28C4E` | **koyu** metin `#1B1E23` 6,87 ✔ (koyu temada birincil düğme metni koyudur) |
| `accent-fill-hover` | `#F5A06C` | koyu metin 8,06 ✔ |
| `accent-text` | `#F28C4E` | `surface` 6,09 ✔ |
| `accent-subtle` | `#3A2517` | `accent-text` 5,93 ✔ |
| `success` / `success-bg` | `#56D364` / `#1C3325` | 7,69 / 7,03 ✔ |
| `warning` / `warning-bg` | `#E3B341` / `#3A2E12` | 7,61 / 6,83 ✔ |
| `danger` (düğme zemini) | `#C93C37` | beyaz 5,02 ✔ |
| `danger-text` / `danger-bg` | `#FF7B72` / `#3D1F1F` | 5,87 / 5,89 ✔ |
| `info` / `info-bg` | `#79C0FF` / `#172C44` | 7,61 / 7,29 ✔ |
| `focus-outer` / `focus-inner` | `#FFFFFF` / `#1B1E23` | |

Tema seçimi: Ayarlar > Görünüm > **Sistem (varsayılan) / Açık / Koyu**. "Sistem" Windows'un `AppsUseLightTheme` değerini izler ve değişince canlı geçer.

### 3.4 Tipografi

Yazı tipi yığını: `Segoe UI Variable` (Windows 11) → `Segoe UI` (Windows 10). WPF'te `Segoe UI Variable Display/Text` ayrı aile adlarıdır; yoksa `Segoe UI`'ye düşülür (§9).

| Stil | Boyut / satır (DIP) | Kalınlık | Kullanım |
|---|---|---|---|
| `Type.Caption` | 12 / 16 | 400 | Yardım metni, zaman, rozet |
| `Type.Body` | 14 / 20 | 400 | Varsayılan metin |
| `Type.BodyStrong` | 14 / 20 | 600 | Etiket, düğme metni |
| `Type.BodyLarge` | 16 / 24 | 400 | Host tarafı açıklamaları (son kullanıcı) |
| `Type.Subtitle` | 20 / 28 | 600 | Kart başlığı, iletişim kutusu başlığı |
| `Type.Title` | 28 / 36 | 600 | İlk kurulum başlığı |
| `Type.Code` | 32 / 40 | 600, tabular rakam | Güvenlik kodu `482 913` |
| `Type.Display` | 40 / 52 | 600, tabular rakam | Kendi ID'm `482 913 075` |
| `Type.Mono` | 13 / 20 | Cascadia Mono → Consolas | Parmak izi, bağlantı kodu |

Rakamlar her zaman **tabular** (eş genişlik): `Typography.NumeralAlignment="Tabular"`. ID grupları arasında normal boşluk değil, ~0,35 em boşluk (Display stilinde `Margin` ile ayrı `Run`'lar).

### 3.5 Aralık, köşe, gölge

- **Aralık (4 pt ölçeği):** `Space.1=4 · 2=8 · 3=12 · 4=16 · 5=20 · 6=24 · 8=32 · 10=40 · 12=48`. Pencere iç boşluğu 24, kart iç boşluğu 20, kartlar arası 16, etiket–alan 8.
- **Köşe yarıçapı:** `Radius.Control=4` (düğme, metin kutusu), `Radius.Card=8` (kart, açılır menü, şerit), `Radius.Dialog=8` (Win11 pencere köşesiyle aynı), `Radius.Pill=999`.
- **Yükselti (elevation):** `Elevation.Card` = 1 px `border` + gölge yok · `Elevation.Flyout` = 0 8 16 %14 siyah · `Elevation.Dialog` = 0 32 64 %24 siyah + 0 2 21 %20 · Oturum bandı = Flyout.
- **Odak halkası:** 2 px `focus-outer` dışta + 1 px `focus-inner` içte, öğeden 2 px dışarıda, köşe = öğe yarıçapı + 2. Yalnızca klavye ile odaklanınca görünür (`FocusVisualStyle`).
- **Hareket:** 150 ms (hover/press), 250 ms (açılır panel), `ease-out`. Windows "Animasyon efektleri" kapalıysa animasyon yok (`SystemParameters.ClientAreaAnimation`).

### 3.6 Boyutlar

- En küçük tıklama alanı **44 × 44 DIP** (tüm düğmeler, liste öğeleri, onay kutuları dahil satır yüksekliği). Görsel olarak 32 px'lik simge düğmesi 44 px'lik vurgu alanına yerleştirilir.
- Düğme yüksekliği: standart 36, büyük (host tarafı, onay penceresi) 44.
- Metin kutusu yüksekliği 36; ID kutusu 48.

---

## 4. Bileşenler

### 4.1 Düğmeler

| Tür | Görünüm | Kullanım |
|---|---|---|
| **Primary** | `accent-fill` zemin, beyaz (koyu temada koyu) metin, 600 | Ekranın tek ana eylemi: "Bağlan", "Devam", "Kaydet". |
| **Secondary** | `surface` zemin, 1 px `border-strong`, `text` | Yan eylemler: "Kopyala", "Vazgeç", "Kabul et". |
| **Strong** (nötr dolu) | `text` zemin (`#1F2328` / koyu temada `#E6EDF3`), ters metin (15,8:1 / 14,1:1) | Yalnızca onay penceresindeki **Reddet**: güvenli ve varsayılan eylem, en belirgin düğme ama "tehlike" rengi değil. |
| **Danger** | `danger` zemin, beyaz metin | "Bağlantıyı kes". Başka hiçbir yerde kırmızı dolgu yok. |
| **Ghost** | Zemin yok, `accent-text` veya `text-2` | "Ayrıntılar", "Elle gir", "Bu cihazı engelle". |
| **Icon** | 32 px simge, 44 px alan, ipucu (tooltip) zorunlu | Araç çubuğu, kapat (×). |

Durumlar: normal, hover (zemin bir ton koyu), pressed (iki ton), odak (§3.5 halkası), **disabled** (opaklık %40 değil, `text-3` metin + `surface-2` zemin; disabled düğmenin yanında *neden* metni veya ipucu bulunur). Yükleniyor: metin "Bağlanılıyor…" + 16 px dönen halka, düğme genişliği sabit kalır.

### 4.2 Metin kutusu ve **ID kutusu**

- Standart: 36 px, `border-strong` kenar, odakta alt kenar 2 px `accent`. Etiket üstte (`BodyStrong`), yardım metni altta (`Caption`, `text-3`), hata altta (`danger-text` + ⓘ simgesi), kenar `danger`.
- **ID kutusu (9 hane, 3-3-3):** 48 px yükseklik, `Type.Subtitle` tabular rakam, yer tutucu `123 456 789`.
  - Yalnızca rakam kabul eder; yazarken otomatik gruplar (`482 9` → `482 913 075`). İmleç gruplama sonrası doğru yerde kalır.
  - Yapıştırmada boşluk, tire, nokta temizlenir (`482-913-075`, `482.913.075` → `482 913 075`); 9 haneden fazlası kesilmez, hata verilir.
  - Satır içi doğrulama (MessageBox yok): Enter/Bağlan'da 9 hane yoksa *"9 haneli bir ID girin (şu an 7 hane)."*; kendi ID'nizse *"Bu sizin kendi ID'niz. Bağlanmak istediğiniz bilgisayarın ID'sini girin."*
  - Sağ uçta **Bağlan** (Primary). Enter = Bağlan.
  - Narrator adı: "Uzak cihazın ID'si, 9 hane"; değer gruplarıyla okunur.
- **Bağlantı kodu kutusu:** çok satırlı değil, tek satır `Type.Mono`; yapıştırınca hemen çözümlenir ve altında özet gösterilir (§5.1).

### 4.3 Kart

`surface` zemin, 1 px `border`, `Radius.Card`, iç boşluk 20. Başlık (`Subtitle`) + isteğe bağlı sağ üst eylem. Ana pencerede iki kart: **"Bu bilgisayar"** (host) ve **"Uzak cihaza bağlan"** (viewer).

### 4.4 Durum rozeti (status pill)

24 px yükseklik, `Radius.Pill`, 8 px nokta/simge + `Caption` 600 metin. Her zaman metin içerir.

| Durum | Zemin / metin | Simge |
|---|---|---|
| Hazır / Bağlantı bekleniyor | `success-bg` / `success` | dolu daire |
| Bağlanılıyor / Yeniden bağlanılıyor | `surface-2` / `text-2` | dönen halka |
| Biri bağlanmak istiyor | `accent-subtle` / `accent-text` | çan |
| Oturumda / Bağlı | `danger-bg` / `danger-text` | kayıt noktası (yanıp sönmez) |
| Hata | `danger-bg` / `danger-text` | ünlem |
| Uyarı (bekleme süresi, güncelleme) | `warning-bg` / `warning` | üçgen |
| Yalnızca izleme | `info-bg` / `info` | göz |

### 4.5 Şerit (strip) ve bildirim (toast)

- **Şerit:** pencere üstünde, başlık çubuğunun altında, tam genişlik, 44 px; simge + metin + bağlantı + kapat (×). Türler: bilgi, uyarı, hata, başarı. Güncelleme bildirimi bu bileşendir.
- **Toast (geçici):** kartın içinde 2 sn görünen onay (ör. "Kopyalandı" — düğme metni geçici olarak "✓ Kopyalandı" olur). Ekranın köşesine Windows bildirimi yalnızca oturum başlayınca/bitince (host).

### 4.6 İletişim kutusu (dialog)

Genişlik 480 (onay penceresi 520), `Radius.Dialog`, `Elevation.Dialog`. Yapı: başlık bölgesi → gövde → altta `surface-2` zeminli düğme alanı (sağa hizalı; **güvenli eylem en sağda** ve varsayılan). Kapat (×) = güvenli eylem.

### 4.7 Araç çubuğu (viewer)

48 px, `surface` zemin, alt kenar `border`. Soldan sağa: **kimlik bölgesi** (ad, ID, güvenlik kodu çipi, bağlantı kalitesi) · esnek boşluk · **görüntü** (monitör, ölçek, yenile, tam ekran) · ayırıcı · **girdi** (klavye modu, pano anahtarı, dosya gönder, Ctrl+Alt+Del) · ayırıcı · **Bağlantıyı kes** (Danger, metinli). Simge düğmeleri 44 px, ipucu zorunlu; anahtar (toggle) düğmeler açıkken `accent-subtle` zemin + `accent` alt çizgi. Pencere daraldıkça sırasıyla metinler gizlenir, sonra "⋯ Diğer" menüsüne taşınır; "Bağlantıyı kes" asla taşınmaz.

### 4.8 İlerleme

- Belirli: 4 px çubuk, iz `surface-2`, dolgu `accent`, `Radius.Pill`; yanında yüzde + kalan süre ("%45 · 12,5 / 27,8 MB · ~20 sn").
- Belirsiz: 16/24 px dönen halka (`accent`).
- Geri sayım (onay penceresi): 4 px çubuk soldan sağa azalır + metin "Yanıt verilmezse 23 sn sonra reddedilecek". Son 10 sn `warning` renginde.

### 4.9 Liste öğesi (son cihazlar)

56 px; solda 32 px baş harf yuvarlağı (`accent-subtle`), ad (`BodyStrong`) + altında ID ve son bağlantı (`Caption`, `text-2`); sağda hover/odakta "Bağlan" (Secondary, küçük) ve "⋯" (Yeniden adlandır, Listeden kaldır). Çift tık veya Enter = Bağlan. Ad yoksa başlık satırı ID'dir. 8'den fazla öğede üstte arama kutusu.

---

## 5. Ekranlar ve durumlar

Her ekranın maketi `mockups.html`'de aynı numarayla bulunur.

### 5.1 İlk kurulum sihirbazı (mod seçimi, yerel ağ, bağlantı kodu)

İlk açılışta (mod seçilmemişse) ana pencere yerine 480 × 560 sihirbaz açılır (bugünkü "Ayarlar penceresi kendiliğinden açılır" davranışının yerine).

| Adım/durum | Maket | İçerik |
|---|---|---|
| **Hoş geldiniz — mod seçimi** | 2a | "FoxiDesk'i nasıl kullanacaksınız?" İki büyük seçim kartı (radyo): **"Bu ağda (sunucusuz)"** — *varsayılan, "Önerilen" rozeti*: "Aynı Wi-Fi veya ağdaki bilgisayarlar birbirini otomatik bulur. Ev ve küçük ofis için; hiçbir ayar gerekmez." · **"Firma sunucusu ile"**: "BT yöneticiniz size bir bağlantı kodu verdiyse. İnternet üzerinden de çalışır." Altta: "Bu seçimi daha sonra Ayarlar > Bağlantı'dan değiştirebilirsiniz." [Devam]. Panoda geçerli `FOXI1:` kodu varsa ikinci kart önceden seçili gelir. |
| **Yerel ağ — güvenlik duvarı ön bilgisi** | 2b | Windows Güvenlik Duvarı penceresi çıkmadan *önce* ne seçileceği gösterilir: "Özel ağlar" ✓, "Ortak ağlar" ☐ (kafe/otel). Bilgi şeridi: "Ağdaki herkes sizi listede görebilir ama **onayınız olmadan kimse bağlanamaz**." [Anladım, devam] → 2f. |
| **Sunucu — hoş geldiniz (boş)** | 2c | "Başlamak için BT yöneticinizin verdiği **bağlantı kodunu** yapıştırın." Mono kutu, yer tutucu `FOXI1:…`. Panoda geçerli kod varsa kutunun üstünde: "Panoda bir bağlantı kodu var — [Kullan]". Ghost: "Kodu yok mu? Sunucu bilgilerini elle girin". Devam (Primary, kod geçerli olana dek pasif + neden metni). |
| **Kod geçerli** | 2d | Kutu altında `success` özet kartı: "✓ Sunucu: 192.168.1.10 · Port: 8443 · Kimlik: 32f7 ff1c … b051". Altında uyarı (`Caption`): "Bu kodu yalnızca BT yöneticinizden alın. Başkasının verdiği kod, bilgisayarınızı onun sunucusuna bağlar." |
| **Kod hatalı** | 2e | Kenar `danger`, mesaj: "Bu bir bağlantı kodu değil. Kod `FOXI1:` ile başlar ve tek satırdır." Ayrıntılı nedenler: port aralık dışı, pin 64 onaltılık karakter değil, bilinmeyen sürüm (`FOXI2:` → "Bu kod daha yeni bir sürüm için. Uygulamayı güncelleyin."). |
| **Elle giriş** | — | Sunucu adresi, Port (8443), Sunucu kimliği (pin, 64 karakter, mono). Bugünkü doğrulama mesajları korunur. |
| **Görünen ad (isteğe bağlı)** | 2f | "Bağlandığınız kişiler sizi hangi adla görsün?" Kutu boş başlar (W-6: Windows kullanıcı adı otomatik yazılmaz). Yardım: "Boş bırakabilirsiniz; o zaman yalnızca ID'niz görünür." Atla / Devam. |
| **Bağlanılıyor → Hazır** | 2g | Dönen halka ("Sunucuya bağlanılıyor…" / yerel ağda "Hazırlanıyor…") → başarı: büyük ID + "Hazırsınız. Destek almak için bu numarayı destek veren kişiye söyleyin." [Başla]. Hata → §6 mesajı + [Geri] [Tekrar dene]. |

Kod biçimi: `FOXI1:<host>:<port>:<64 hex pin>`. IPv6 için host köşeli parantezle (`FOXI1:[fe80::1]:8443:…`) — S3-6 ile netleşecek (§11).

### 5.2 Ana pencere

440 × 680 DIP (en küçük 400 × 600), yeniden boyutlanabilir. Başlık çubuğunda logo + ürün adı + **mod rozeti**, sağda ⚙ Ayarlar (ikon düğme) — ayarlar artık alttaki ayrı düğmede değil.

**Mod rozeti** (her zaman görünür, tıklanınca Ayarlar > Bağlantı açılır): `info` renkli "▭ Yerel ağ" (ipucu: "Sunucusuz: yalnızca bu ağdaki bilgisayarlar") veya nötr "🛡 Sunucu" (ipucu: "Sunucu: 192.168.1.10:8443"). Kullanıcı "neden internetteki müşteriyi göremiyorum?" sorusunun cevabını burada görür.

**Kart A — "Bu bilgisayar" (host):**

| Durum | Rozet | İçerik | Eylem |
|---|---|---|---|
| Başlatılıyor / Sunucuya bağlanılıyor | Gri "Bağlanılıyor…" | ID yerine iskelet (`— — —` soluk) | — |
| **Hazır** | Yeşil "Bağlantı bekleniyor" | Etiket "ID'niz", `Display` ID, yanında [Kopyala]. Altında: "Destek almak için bu numarayı destek veren kişiye söyleyin." | Kopyala → "✓ Kopyalandı" |
| Yeniden bağlanılıyor (kısa kopma) | Gri "Yeniden bağlanılıyor…" | ID soluk ama görünür, "Bağlantı koptu; birkaç saniye içinde yeniden denenecek." | — |
| **Hata** (relay kodu, `hostSide: true`) | Kırmızı "Bağlanamıyor" | ID soluk; §6 başlık + gövde; "Arka planda yeniden deneniyor…" + dönen halka | [Tekrar dene] [Ayarları aç] |
| **Biri bağlanmak istiyor** | Turuncu "Biri bağlanmak istiyor" | "Onay penceresine bakın." (onay penceresi zaten en üstte) | [Onay penceresini göster] |
| **Oturumda** | Kırmızı "Bağlı" | "**Ali Yılmaz — X Bilişim** bu bilgisayarı **kontrol ediyor** · 12:04"; izin çipleri (Ekran ✓, Fare/klavye ✓, Pano ✗, Dosya ✓) | [Bağlantıyı kes] (Danger, büyük) |
| Bekleme süresi (art arda 3 ret) | Sarı "Yeni istekler durduruldu" | "Art arda 3 isteği reddettiniz. Yeni bağlantı istekleri **10 dakika** boyunca otomatik reddedilecek (kalan 8 dk)." | Yok (bilinçli: dolandırıcı "şu düğmeye bas" diyemesin) |
| Sunucu ayarlı değil (sunucu modu) | Sarı "Kurulum gerekli" | "Bağlantı kodu girilmemiş." | [Kurulumu başlat] |
| **Yerel ağ modu — hazır** | Yeşil "Bağlantı bekleniyor" | Hazır ile aynı + `Caption` "Adres: 192.168.1.23"; görünen ad varsa "Bu ağdaki diğer bilgisayarlar sizi listede **Ayşe Demir — Muhasebe** olarak görür." | Kopyala |
| Yerel ağ — ağ yok / ağ değişti | Sarı "Ağ bağlantısı yok" | "Bir Wi-Fi veya kablolu ağa bağlanın. Bağlanınca otomatik devam eder." Ortak (public) ağda: "Bu ağ 'Ortak' olarak işaretli; diğer bilgisayarlar sizi bulamayabilir." | [Windows ağ ayarlarını aç] |

**Kart B — "Uzak cihaza bağlan" (teknisyen):** ID kutusu + Bağlan; satır içi doğrulama (§4.2). Altında "Son cihazlar" listesi (§4.9).

*Yerel ağ modunda (maket 3a/3b):*
- Kutu yer tutucusu **"ID veya IP adresi"**; 9 rakam → ID (3-3-3 biçimlenir), nokta içeren giriş → IPv4 (biçimlenmez, `192.168.1.23` veya `192.168.1.23:port`). Hata: "9 haneli bir ID veya geçerli bir IP adresi girin."
- Liste iki sekmeli: **"Ağdaki cihazlar · 3"** (varsayılan sekme) | "Son cihazlar". Ağdaki cihazlar otomatik bulunur ve canlı güncellenir; üstte küçük dönen halka "Ağ taranıyor…". Öğe: baş harf yuvarlağı, ad (yoksa ID), alt satır "482 913 075 · 192.168.1.23". Tıklama/Enter = Bağlan (karşı tarafta yine onay penceresi). Kendi bilgisayarı listede yoktur. Kaybolan cihaz 30 sn soluk kalır, sonra listeden düşer.
- Listenin altında sabit `Caption`: "Listedeki adları bilgisayarlar kendisi bildirir; doğrulanmış değildir."
- *Boş durum:* "Bu ağda başka FoxiDesk bulunamadı" + kontrol listesi (diğer bilgisayarda açık mı · aynı Wi-Fi mi, misafir ağı cihazları ayırır · güvenlik duvarında "Özel ağlar" seçildi mi) + [Yeniden tara] [IP adresiyle bağlanın].
- *Boş liste:* simge + "Henüz bir cihaza bağlanmadınız. Bağlandığınız cihazlar burada adlarıyla listelenir."
- *Bağlanılıyor:* Bağlan düğmesi "Bağlanılıyor…" olmaz; viewer penceresi hemen açılır ve durumu orada gösterir (birden çok bağlantı mümkün).

**Güncelleme şeridi** (başlığın altında): bilgi türü "Yeni sürüm 0.4.0 hazır. [Ayrıntılar] ×"; zorunlu güncellemede uyarı türü "Önemli güncelleme: FoxiDesk 0.4.0. [Ayrıntılar]" (× yine var, bir sonraki açılışta geri gelir). **Ayrıntılar** artık `MessageBox` değil, iletişim kutusu: sürüm, tarih, sürüm notları (kaydırılabilir), "Bu sürümde güncelleme otomatik kurulmaz. Yeni sürümü BT yöneticinizden veya resmi indirme sayfasından alın." [Tamam].

**Kapatma:** Oturum yokken × uygulamayı kapatır (bugünkü gibi). Oturum varken × → iletişim kutusu: "Bağlantı açık. Kapatırsanız Ali Yılmaz'ın bağlantısı kesilir." [Bağlantıyı kes ve kapat] [Vazgeç (varsayılan)].

### 5.3 Onay penceresi (host)

520 DIP genişlik, her zaman üstte, ekran ortasında, görev çubuğunda görünür, başlık çubuğunda yalnızca ×.

Yukarıdan aşağı:
1. **Başlık:** "Ali Yılmaz bu bilgisayara bağlanmak istiyor" (`Subtitle`, ad kalın). Ad yoksa "Adını belirtmeyen biri bu bilgisayara bağlanmak istiyor".
2. **Kimlik satırı:** doğrulanmış → `success` rozet "✓ Doğrulanmış firma: X Bilişim"; değilse `danger-text` "⚠ Doğrulanmamış kişi — kim olduğunu telefonla veya yüz yüze teyit edin."
3. **Güvenlik kodu kutusu:** `surface-2` zemin, "Güvenlik kodu", `Type.Code` `482 913`, altında sabit açıklama. "Teknik ayrıntılar" (ghost, açılır) altında cihaz parmak izi — son kullanıcıyı yormamak için kapalı.
4. **Dolandırıcılık uyarısı** (sabit, kaldırılamaz): `danger` zemin, beyaz, kalın, ⚠ simgesi; her temada ve yüksek karşıtlıkta görünür.
5. **İzinler** ("Neye izin veriyorsunuz?"), her biri 44 px satır, simge + metin + açıklama:
   - Ekranı görebilir — ✓, değiştirilemez (kilit simgesi, "her bağlantıda gerekli").
   - Fare ve klavyeyi kullanabilir — ☐ varsayılan.
   - Panoyu paylaşabilir (kopyala/yapıştır) — ☐ varsayılan.
   - Dosya gönderebilir — ☐ varsayılan. Açıklama: "İndirilenler klasörünüze dosya bırakabilir." (S3-2: dosyalar `İndirilenler\FoxiDesk\` klasörüne "internetten indirildi" işaretiyle yazılır; bugünkü metin "Dosya gönderebilir (İndirilenler klasörüne)".)
   - Hiçbiri işaretli değilse altında `info`: "Yalnızca izleyebilir; bilgisayarınızda hiçbir şeye dokunamaz."
6. **Geri sayım:** çubuk + "Yanıt verilmezse 23 sn sonra otomatik olarak reddedilecek."
7. **Düğmeler:** solda ghost "Bu cihazı engelle"; sağda **[Kabul et]** (Secondary) ve en sağda **[Reddet]** (Strong: dolu nötr-koyu, *varsayılan* ve odakta). Karar: Reddet görsel olarak en belirgin düğmedir ama tehlike kırmızısı değildir, çünkü güvenli eylemdir; kırmızı yalnızca uyarı metnindedir. Kabul et ilk 1,5 sn pasif; pasifken altında dolan ince çizgi gösterilir.
   - Kabul et düğmesinin metni seçili izni söyler: "Kabul et (yalnızca izleme)" / "Kabul et (kontrol dahil)" — kullanıcı neye onay verdiğini düğmede okur.

Durumlar: (a) açılış (Kabul pasif), (b) beklemede (geri sayım), (c) son 10 sn (`warning`), (d) dışarıdan iptal → pencere kendiliğinden kapanır, ana pencerede kısa bilgi: "Bağlantı isteği geri çekildi."

### 5.4 Oturum bandı (host, her monitörde)

Üst orta, ekranın üst kenarına yapışık, alt köşeleri 8 yuvarlak, `banner-bg`, 44 px. İçerik: kırmızı nokta · "**Ali Yılmaz** bu bilgisayarı **kontrol ediyor**" (yalnızca görüntüde "**görüntülüyor**") · `12:04` · izin simgeleri (göz, fare, pano, dosya; verilmeyenler gösterilmez) · ayırıcı · **[Bağlantıyı kes]** (Danger).

Durumlar: yalnızca izleme · kontrol · **dosya alınıyor** (bantta ikinci satır değil, metin geçici olarak "rapor.xlsx alınıyor %45" olur; bitince "Dosya alındı: rapor.xlsx · [Klasörü aç]" 10 sn — S3-9'daki "Dosya alındı" balonuyla aynı metin) · ekran düzeni değişince yeniden oluşur. Odak çalmaz, taşınamaz, kapatılamaz, saniyede bir öne getirilir (bugünkü davranış).

Bildirim alanı simgesi: oturumda kırmızı noktalı simge, sağ tık menüsü "Bağlantıyı kes", "FoxiDesk penceresini göster". Oturum başında Windows bildirimi: "Ali Yılmaz bu bilgisayara bağlandı."

### 5.5 Viewer penceresi (teknisyen)

Başlık: "Ayşe Demir — Muhasebe (482 913 075) – FoxiDesk" (karşı tarafın adı; yoksa yalnızca ID). Açılış boyutu çalışma alanının %80'i.

| Durum | Tuval (canvas) içeriği | Araç çubuğu |
|---|---|---|
| **Bağlanılıyor** | Ortada kart: dönen halka, "482 913 075 cihazına bağlanılıyor…", [İptal] | Kimlik bölgesi dışında her şey pasif |
| **Onay bekleniyor** | Kart: "Karşı tarafın onayı bekleniyor", büyük güvenlik kodu `482 913`, "Telefonda karşı tarafa ekranındaki kodu okutun. Aynı değilse bağlantıyı kesin." + belirsiz ilerleme, [İptal] | Güvenlik kodu çipi görünür |
| **Bağlı (kontrol)** | Uzak ekran | Tüm araçlar etkin; kalite göstergesi |
| **Bağlı (yalnızca izleme)** | Uzak ekran; araç çubuğunda `info` rozet "Yalnızca izleme" | Klavye modu, Ctrl+Alt+Del, Dosya gönder pasif; ipucu: "Karşı taraf kontrol izni vermedi." |
| **Görüntü bekleniyor** | İnce dönen halka + "Görüntü bekleniyor…" | Etkin |
| **Dosya sürükleniyor** (6e/6f) | Tuvalin tamamında kesikli `accent` çerçeve + "Bırakın — rapor.xlsx gönderilecek" / "Ayşe Demir'in İndirilenler\FoxiDesk klasörüne · 27,7 MB". İzin yoksa `danger` çerçeve "Dosya gönderilemez — Karşı taraf dosya gönderme izni vermedi." Birden çok dosya / klasör / gönderim sürüyor: aynı `danger` çerçeve, ilgili mesaj (§6.2) | — |
| **Dosya gönderiliyor** (6g) | Pencerenin altında 40 px **durum şeridi**: simge · "Gönderiliyor: rapor.xlsx" · 160 px ilerleme · "12,5 / 27,7 MB · ~20 sn" · [İptal]. Bitince `success` simge "Dosya gönderildi: rapor.xlsx (karşı tarafın İndirilenler klasörüne)" + × (10 sn sonra kendiliğinden kapanır). Hata: `danger-bg` şerit + §6.2 metni + [Yeniden gönder] | "Dosya gönder…" düğmesi gönderim sürerken etkin görünür (vurgulu) ama yeni dosya kabul etmez |

**Dosya aktarımı v1 kuralları (S3-2):** yalnızca teknisyenden karşıya; tek seferde **bir** dosya; en fazla 4 GB; klasör yok; kopan aktarım baştan gönderilir. Görüntü ve fare aktarım sırasında akmaya devam eder (UI bunu engellemez).
| **Bitti / hata** | Kart: simge + başlık + gövde (§6) + [Yeniden bağlan] (Primary) [Kapat] | Pasif; "Bağlantıyı kes" → "Kapat" |
| **Tam ekran** | Uzak ekran tam ekran; üst ortada ince tutamak, fare üst kenara gelince araç çubuğu kayarak iner (otomatik gizlenir); tutamağı iğneleme seçeneği. F11 = çıkış (yerelde kalır) | Kompakt |

**Araç çubuğu öğeleri ve metinleri:**

| Öğe | Tür | İpucu / pasif nedeni |
|---|---|---|
| Ad + ID | Metin | — |
| Güvenlik kodu çipi `🔒 482 913` | Çip | "Güvenlik kodu. Karşı tarafın onay penceresindeki kodla aynı olmalı." |
| Kalite `▂▄▆ 28 ms · 24 kare/sn` | Çip, tıklanınca açılır panel | Panel: Gecikme, Kare hızı, Bağlantı yolu "Sunucu üzerinden" / yerel ağ modunda "Doğrudan (yerel ağ)", Şifreleme "Uçtan uca (TLS 1.3)". Eşikler: iyi < 80 ms ve ≥ 15 fps (3 çubuk, `success`); orta < 200 ms (2, `warning`); zayıf (1, `danger-text`) |
| Monitör | Açılır liste "Monitör 1 (1920×1080) · birincil"; tek monitörde gizli | — |
| Ölçek | Anahtar "Sığdır / 1:1" | — |
| Yenile | Simge | "Ekranı yeniden iste" |
| Tam ekran | Simge | "Tam ekran (F11)" |
| Klavye modu | Açılır: "Fiziksel (tuş konumu)" / "Metin (farklı klavye düzenleri)" | Pasif: "Karşı taraf kontrol izni vermedi." |
| Pano | Anahtar, **her oturumda kapalı** | Açık: "Kopyaladığınız metin karşı tarafa gider. Parola kopyalamadan önce kapatın." Pasif: "Karşı taraf pano izni vermedi." |
| Dosya gönder… | Simge + metin; tıklayınca dosya seçici ("Gönderilecek dosyayı seçin") | Etkin: "Karşı tarafın İndirilenler klasörüne bir dosya gönderir (en fazla 4 GB). Pencereye sürükleyip bırakabilirsiniz." Pasif: "Karşı taraf dosya gönderme izni vermedi." |
| Ctrl+Alt+Del | Simge | **Her zaman pasif** (Faz 5): "Ctrl+Alt+Del yalnızca servis modunda gönderilebilir." |
| Bağlantıyı kes | Danger, metinli | — |

### 5.6 Cihaz kimliği değişti (viewer)

480 DIP iletişim kutusu, üstte `danger-bg` başlık bandı: ⚠ "Cihazın kimliği değişti". Gövde: "482 913 075 ID'li cihazın kimlik anahtarı, daha önce bağlandığınız zamankinden farklı." + "Cihaz yeniden kurulduysa bu normaldir. Ama biri araya girmeye çalışıyor da olabilir." + **"Ne yapmalı?"** listesi: 1) Karşı tarafı telefonla arayın, 2) Bilgisayarı yeniden kurup kurmadığını sorun, 3) Emin değilseniz İptal edin. Parmak izleri yan yana iki mono blok ("Kayıtlı" / "Şimdiki"), farklı gruplar `danger-text` ile vurgulu. Onay kutusu "Riski anlıyorum, karşı tarafla teyit ettim". Düğmeler: ghost-danger **"Yeni anahtara güven ve bağlan"** (kutu işaretlenene dek pasif), **[İptal (önerilen)]** Primary, varsayılan, odakta. Enter/Esc = İptal.

### 5.7 Ayarlar

640 × 600 DIP, solda gezinme (Bağlantı, Görünüm, Uzak kontrol, Güvenlik, Güncellemeler, Hakkında), sağda içerik kartları; altta [Kaydet] (Primary) [Vazgeç]. Doğrulama satır içi; hatalı alanın bölümü gezinmede kırmızı nokta alır.

- **Bağlantı:** Üstte **Mod** seçimi (iki radyo kartı, §5.1 ile aynı: "Bu ağda (sunucusuz)" / "Firma sunucusu ile"). Mod değişince: "Kaydet'e basınca mod değişir; açık bağlantı kesilir ve ID'niz değişebilir." Yerel ağ modunda altında yalnızca "Bu bilgisayarın adresi: 192.168.1.23" ve "Ağda görünür ol" bilgisi (kapatılamaz değil — bkz. §11). Sunucu modunda: mevcut sunucu özeti kartı ("192.168.1.10:8443 · kimlik 32f7 ff1c … b051 · ● Bağlı"). "Yeni bağlantı kodu yapıştır" kutusu (§5.1 ile aynı çözümleme; geçerli kodda özet + "Kaydet'e basınca bu sunucuya geçilir. Açık oturum kesilir."). Açılır "Gelişmiş: elle düzenle" → Sunucu adresi, Port, Sunucu kimliği (pin).
- **Görünüm:** Görünen ad (W-6 açıklamasıyla), Tema (Sistem/Açık/Koyu).
- **Uzak kontrol:** Klavye modu.
- **Güvenlik:** Engellenen cihazlar listesi (parmak izi kısaltılmış + engelleme tarihi varsa) — her satırda [Engeli kaldır]. Boş: "Engellenmiş cihaz yok."
- **Güncellemeler:** Güncelleme sunucusu (https), Kanal (Kararlı/Beta), "Son denetim: bugün 09:12".
- **Hakkında:** Sürüm, [Log klasörünü aç], lisans notları.

### 5.8 Diğer küçük durumlar

- İkinci kopya açılınca: mevcut pencere öne gelir (iletişim kutusu yerine). Bugünkü "zaten çalışıyor" iletisi yalnızca öne getirme başarısızsa.
- Kendi cihazına bağlanma, geçersiz ID: §4.2 satır içi.
- Bilinen cihazlar dosyası açılamadı: viewer yerine ana pencerede hata şeridi + [Log klasörünü aç].

---

## 6. Hata mesajları kataloğu

### 6.1 Bağlantı hataları (`Ui.RelayMessage` kodları)

Her kod için **başlık** (rozet/kart başlığı), **gövde** (bugünkü metinden sadeleştirilmiş, son kullanıcı dili) ve **eylem**. Teknik ayrıntı (kod adı) "Ayrıntılar" altında: "Hata kodu: unreachable". Gövde metinleri `RelayMessage`'ın yerini alacak yeni yardımcıya taşınır (`ErrorText(code, hostSide) → (Title, Body, Action)`).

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

Yerel ağ modunda "sunucu" kelimesi geçen mesajlar kullanılmaz; bunların yerine: **"Cihaza ulaşılamadı"** — "192.168.1.23 adresindeki bilgisayara ulaşılamadı. Aynı ağda olduğunuzdan ve orada FoxiDesk'in açık olduğundan emin olun." [Tekrar dene] · Ağ yok: **"Ağ bağlantısı yok"** — "Bir Wi-Fi veya kablolu ağa bağlanın." (Kesin kodlar S3-0 ile netleşir.)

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

- **Klavye sırası:** Ana pencere: Ayarlar ⚙ → (şerit) → Kopyala → [host eylemi] → ID kutusu → Bağlan → Son cihazlar listesi (ok tuşlarıyla gezilir, Enter bağlanır, Menü tuşu/Shift+F10 "⋯" menüsü). Onay penceresi: açılışta odak **Reddet**; Tab sırası Reddet → Kabul et → Bu cihazı engelle → izin kutuları → Teknik ayrıntılar. (Odak Reddet'te başlar ama izinlere Shift+Tab ile ulaşılır.) Viewer: odak uzak ekrandayken tuşlar karşıya gider; araç çubuğuna fareyle veya Alt+Tab ile dönüş — klavye kısayolu için §11.
- **Odak görünürlüğü:** §3.5 çift halka; hiçbir öğede `FocusVisualStyle={x:Null}` yok.
- **Narrator (UI Automation):** her simge düğmede `AutomationProperties.Name` (ipucuyla aynı); durum rozeti `LiveSetting=Polite` (durum değişince okunur), hata kartı ve onay penceresi açılışı `Assertive`. ID `AutomationProperties.Name="ID'niz: 482 913 075"`. Geri sayım her 10 sn'de bir okunur (her saniye değil). Onay penceresi açılınca Narrator sırasıyla başlık, kimlik satırı, uyarı metni, güvenlik kodunu okur (`AutomationProperties.HelpText` ile birleştirilmiş özet).
- **Hedef boyutu:** en az 44 × 44 DIP.
- **DPI:** %100–%200 ve monitörler arası geçiş (Per-Monitor V2 manifest). Tüm simgeler vektör (`Path`/`Geometry`), bitmap yok. Pencere en küçük boyutları DIP cinsinden.
- **Metin boyutu:** Windows "Metin boyutu" (%100–%225) ayarı izlenir; yerleşim kaydırılabilir alanlarla taşmaz, metinler kesilmez (`TextWrapping=Wrap`, sabit yükseklik yok).
- **Yüksek karşıtlık:** `SystemParameters.HighContrast` true ise özel renk sözlüğü yerine `SystemColors` tabanlı sözlük yüklenir: zemin `WindowBrush`, metin `WindowTextBrush`, düğme `ButtonFace/ButtonText`, vurgu ve odak `HighlightBrush/HighlightTextBrush`, devre dışı `GrayTextBrush`. Gölge, Mica, yarı saydamlık kapanır; tüm kenarlıklar 1 → 2 px. Dolandırıcılık uyarısı ve "Bağlantıyı kes" yüksek karşıtlıkta da çerçeveli + ⚠ simgeli kalır (renk kaybolsa da). Oturum bandı `WindowBrush` zemin + 2 px `WindowTextBrush` kenar.
- **Renk körlüğü:** durumlar renk + simge + metin; kalite çubukları sayıyla birlikte.
- **Hareket:** Animasyon efektleri kapalıysa geçişler anında.

---

## 8. Bozulmaması gereken güvenlik kuralları (UI)

WinForms'tan **birebir** taşınır (ADR-007). S3-5 kabulünde bu liste tek tek kontrol edilir; `TESTING.md` §2–§3 adımları geçerli kalır.

1. Onay penceresinde **varsayılan odak ve varsayılan düğme Reddet**; **Enter ve Esc reddeder**; × ile kapatmak reddeder. `IsDefault`/`IsCancel` yalnızca Reddet'te.
2. **Kabul et ilk 1,5 sn pasif.**
3. **30 sn** yanıt yoksa otomatik ret; dışarıdan iptal ret sayılmaz.
4. **Dolandırıcılık uyarı metni sabit** ve ayarlardan/temadan/firma markasından kaldırılamaz, gizlenemez, açılır alana konamaz.
5. **İzinler varsayılan kapalı:** yalnızca ekran görüntüleme (kontrol, pano, dosya ☐). Görüntüleme kaldırılamaz.
6. **Art arda 3 ret → 10 dk otomatik ret**; arayüzde bunu kaldıran düğme yok (yalnızca bilgilendirme).
7. **Oturum bandı her monitörde**, her zaman üstte, odak çalmaz, taşınamaz, kapatılamaz, saniyede bir öne gelir, ekran düzeni değişince yeniden kurulur; "Bağlantıyı kes" her bantta.
8. Bildirim alanı simgesi + oturum başı bildirimi; gizli mod ve ekran karartma yok.
9. Karşı taraftan gelen metin (ad, firma) **erişim tuşu olarak yorumlanmaz** (W-5) ve `TextSanitizer`'dan geçmiş hâliyle gösterilir; uzun ad kırpılır ama ilk 40 karakter her zaman görünür.
10. Görünen ad varsayılanı boş (W-6).
11. Viewer'da **pano paylaşımı her oturumda kapalı başlar** (W-1); host izni tek başına açmaz.
12. Cihaz kimliği değişti: varsayılan **İptal**, güven düğmesi onay kutusu işaretlenene dek pasif.
13. Sunucu kimliği (pin) hatasında "yine de bağlan" seçeneği **yok**.
13a. **Dosya izni varsayılan kapalı**; dosyalar yalnızca `İndirilenler\FoxiDesk\` klasörüne, Mark-of-the-Web ile yazılır. UI hiçbir zaman gelen dosyayı otomatik açmaz/çalıştırmaz; yalnızca "Klasörü aç" sunar.
13b. **Yerel ağ modu:** ağdaki cihazlar listesindeki adlar karşı bilgisayarın kendi beyanıdır → "doğrulanmış değildir" notu listede sabit; liste öğesinde firma rozeti/onay işareti gibi güven simgesi **gösterilmez**. Listeden tıklamak yalnızca bağlantı *isteği* gönderir: onay penceresi, güvenlik kodu, bant ve tüm kurallar aynen geçerlidir. Yerel ağda bulunan bir cihaz host'un onay penceresinde "Doğrulanmış" görünemez.
13c. Mod rozeti her zaman görünür; kullanıcı hangi modda (ve hangi sunucuda) olduğunu her an bilir.
14. Bağlantı kodu yapıştırıldığında sunucu değişikliği açıkça özetlenir ve "yalnızca BT yöneticinizden alın" uyarısı gösterilir (sahte kodla başka sunucuya yönlendirme riski).
15. Ctrl+Alt+Del düğmesi servis modu gelene dek pasif ve nedeni yazılı.

---

## 9. WPF uygulama notları (S3-5 için)

**Kaynak sözlükleri (yeni bağımlılık yok, ADR-006):**
```
FoxiDesk.Desktop/Themes/
  Tokens.xaml          ← Space.*, Radius.*, Type.* (Style), boyutlar: temadan bağımsız
  Colors.Light.xaml    ← Color.* + Brush.* (bu belgedeki §3.2)
  Colors.Dark.xaml     ← aynı anahtarlar (§3.3)
  Colors.HighContrast.xaml ← aynı anahtarlar → {x:Static SystemColors.*BrushKey} (DynamicResource)
  Controls.xaml        ← ControlTemplate'ler
```
- `App.xaml` `MergedDictionaries`: Tokens + Colors.{tema} + Controls. Renkler **her zaman `DynamicResource`** ile kullanılır; tema değişince `Colors.*` sözlüğü yer değiştirilir (`Application.Current.Resources.MergedDictionaries[1] = …`).
- Tema algılama: `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`; değişiklik için `SystemEvents.UserPreferenceChanged` (Category `General`), yüksek karşıtlık için `SystemParameters.StaticPropertyChanged` (`HighContrast`).
- Marka renkleri `brand.json`'dan okunur: `accent`, `danger`, `banner-bg` başlangıçta `Brand.Color(...)` ile sözlüğe yazılır; türetilmiş tonlar (`accent-fill`, `accent-text`…) bu belgedeki değerlerle sabit — firma logolu sürümde marka değişirse karşıtlık tekrar ölçülmeli (CI'da küçük bir karşıtlık testi önerilir).
- **Şablonlanacak denetimler:** `Button` (stiller: Primary/Secondary/Danger/Ghost/Icon), `ToggleButton` (araç çubuğu anahtarı), `TextBox` (+ `IdTextBox` özel denetimi: `PreviewTextInput`, `DataObject.Pasting`, 3-3-3 biçim, imleç koruma), `CheckBox` (44 px satır, açıklamalı), `ComboBox` (monitör, klavye modu), `ListBox`/`ListBoxItem` (son cihazlar), `ProgressBar` (belirli/belirsiz), `ToolTip`, `ScrollViewer` (ince Fluent kaydırma çubuğu), `Window` (özel başlık çubuğu için `WindowChrome`). Yeni `UserControl`'ler: `StatusPill`, `InfoStrip`, `Card`, `SecurityCodeView`, `QualityIndicator`, `TransferPanel`.
- **W-5 (WPF'e özgü!):** `Label`, `Button`, `CheckBox`, `MenuItem` içeriğindeki `_` erişim tuşu sayılır (`AccessText`). Karşı taraftan gelen ad/firma **yalnızca `TextBlock`** ile gösterilir; `Label`/`Content` ile asla. Pencere başlığı ve bildirim alanı metni sorun değil.
- **Onay penceresi:** `Topmost=True`, `ShowActivated=True`, `WindowStartupLocation=CenterScreen`, `ResizeMode=NoResize`; `Reddet`: `IsDefault=True`, `IsCancel=True`, `Loaded`'da `Keyboard.Focus`. `Kabul et`'in etkinleşmesi `DispatcherTimer` ile (UTC zamanına göre). `Closing` → karar yoksa ret.
- **Oturum bandı:** `WindowStyle=None`, `AllowsTransparency=False` (performans ve DPI için; yuvarlak köşe `DWMWA_WINDOW_CORNER_PREFERENCE`/klip ile), `ShowInTaskbar=False`, `ShowActivated=False`, `Topmost=True`; `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` `HwndSource` kancasıyla; `WM_MOUSEACTIVATE → MA_NOACTIVATE`, `SC_MOVE/SC_CLOSE` engeli — WinForms mantığı aynen.
- **Uzak ekran:** `WriteableBitmap` + `Image` (veya `D3DImage`, Faz 7); `RenderOptions.BitmapScalingMode` Sığdır'da `HighQuality`, 1:1'de `NearestNeighbor`. Klavye kancası mevcut `RemoteView` mantığından `HwndHost` veya `PreviewKeyDown` + `InputMethod.IsInputMethodEnabled=False` ile taşınır.
- **Mica / yuvarlak köşe (isteğe bağlı):** Windows 11 22H2+ (`Build ≥ 22621`) için `DwmSetWindowAttribute(DWMWA_SYSTEMBACKDROP_TYPE = 38, DWMSBT_MAINWINDOW = 2)` + pencere zemini saydam; `DWMWA_USE_IMMERSIVE_DARK_MODE = 20` koyu temada. 22000'de `DWMWA_WINDOW_CORNER_PREFERENCE = 33 (DWMWCP_ROUND)`. **Windows 10'da** çağrılar başarısız olur → sessizce yok sayılır, zemin `bg` düz renk, köşeler sistemin köşeleri. Yüksek karşıtlıkta ve "Saydamlık efektleri" kapalıyken Mica kullanılmaz.
- **DPI:** `app.manifest`'te `PerMonitorV2`; WPF bunu kendisi yönetir. Oturum bandı her monitörde ayrı pencere olduğu için `DpiChanged`'de yeniden konumlanır.
- **Ekran görüntüsü modu (S3-5):** `--screenshots <klasör>` bu belgedeki her durumu sahte verilerle (`482 913 075`, "Ali Yılmaz — X Bilişim") açık ve koyu temada, %100 ve %150 DPI'da PNG olarak kaydetmeli; maketle yan yana karşılaştırılır.

---

## 10. Mevcut arayüzde bulunan sorunlar (WinForms)

| # | Sorun | Yer | Yeni tasarımda |
|---|---|---|---|
| U-1 | Durum yalnızca renkli küçük bir metin; oturumdayken ana penceredeki durum kırmızı metin ama orada **"Bağlantıyı kes" düğmesi yok** (yalnızca bant ve tepsi menüsü). | `MainForm.cs:298` `SetStatus` | Host kartında rozet + büyük "Bağlantıyı kes" |
| U-2 | ID doğrulama, kendi ID'ye bağlanma ve "relay ayarlı değil" uyarıları **modal `MessageBox`**. | `MainForm.cs:399–425` `ConnectTo` | Satır içi hata (§4.2) |
| U-3 | İlk açılışta Ayarlar penceresi kendiliğinden açılıyor; son kullanıcıdan IP, port ve **64 karakterlik pin** isteniyor. | `MainForm.cs:157` `OnShown`, `SettingsForm.cs` | Bağlantı kodu sihirbazı (§5.1) |
| U-4 | Art arda 3 ret sonrası 10 dk boyunca istekler **sessizce** reddediliyor; host kullanıcısı neden kimsenin bağlanamadığını bilmiyor, teknisyen yalnızca "reddetti" görüyor. | `ConsentPromptAdapter.cs` `AskAsync`/`Record` | Host kartında sarı "Yeni istekler durduruldu (kalan 8 dk)" — kaldırma düğmesi yok |
| U-5 | Tam ekranda araç çubuğu ve durum çubuğu tamamen gizleniyor; **çıkış yalnızca F11** ile ve bu hiçbir yerde yazmıyor. "Bağlantıyı kes" tam ekranda erişilemez. | `ViewerForm.cs:497` `ToggleFullscreen` | Üstten inen otomatik gizlenen araç çubuğu + "F11 ile çıkın" ipucu |
| U-6 | Bağlantı başarısız olunca viewer'da **"Yeniden bağlan" yok**; pencereyi kapatıp ana pencereden tekrar başlamak gerekiyor. Bağlanırken "İptal" yok (yalnızca pencereyi kapatmak). | `ViewerForm.cs:394` `Fail`, `ConnectAsync` | Tuval kartında [Yeniden bağlan] [Kapat], bağlanırken [İptal] |
| U-7 | Onay penceresinde son kullanıcıya **cihaz parmak izi** (onaltılık) gösteriliyor — gereksiz teknik gürültü. | `ConsentForm.cs:100` | "Teknik ayrıntılar" altında |
| U-8 | "Kontrol edebilir" işaretlenmediğinde bunun ne demek olduğu yazmıyor; Kabul et düğmesi hangi izinle kabul edildiğini söylemiyor. | `ConsentForm.cs` | "Yalnızca izleyebilir…" bilgisi + "Kabul et (yalnızca izleme)" |
| U-9 | Oturum bandı "FoxiDesk ile bağlı: X" diyor; karşı tarafın **izlediği mi kontrol ettiği mi** bantta görünmüyor. | `SessionBanner.cs:178` `UpdateText` | "… görüntülüyor" / "… kontrol ediyor" + izin simgeleri |
| U-10 | Viewer durum çubuğu tek uzun satır ("Bağlı: … · Güvenlik kodu: … · İzinler: …"); dar pencerede kesiliyor. Bağlantı kalitesi (gecikme/fps) hiç yok. | `ViewerForm.OnConsent` | Araç çubuğunda ayrı çipler + kalite göstergesi |
| U-11 | Pasif araç düğmelerinin bir kısmında **neden pasif olduğu yazmıyor** (Klavye modu kontrol izni yokken). Ctrl+Alt+Del ipucu "Faz 5" gibi iç terim kullanıyor. | `ViewerForm.cs` `SetControlsEnabled`, `:102` `_cadButton` | Her pasif öğede kullanıcı diliyle neden |
| U-12 | Güncelleme şeridi sabit `LightYellow`/`MistyRose` (koyu temada/yüksek karşıtlıkta uyumsuz); ayrıntılar `MessageBox`. | `UpdateNotifier.cs:38, 140, 148` | `InfoStrip` + ayrıntı iletişim kutusu |
| U-13 | Son bağlantılar listesi düz metin (`"482 913 075   —   Ad"`), yalnızca çift tık/Enter; **yeniden adlandırma ve listeden kaldırma yok**, boş durum metni yok. | `MainForm.cs:151, 439` | §4.9 liste öğesi + boş durum |
| U-14 | "Kopyala"ya basınca geri bildirim yok (panoya gitti mi?). | `MainForm.cs:447` `CopyId` | "✓ Kopyalandı" 2 sn |
| U-15 | Oturum sürerken ana pencere kapatılınca **uyarısız** uygulama kapanıyor ve oturum kesiliyor. | `MainForm.cs:475` `OnFormClosing` | Onay iletişim kutusu (§5.2) |
| U-16 | Onay penceresinde Reddet kırmızı dolu (tehlike rengi) — güvenli eylemi "tehlikeli" gibi gösteriyor; Kabul et ise sade. Görsel anlam tersine. | `ConsentForm.cs:136–141` | Reddet nötr-koyu dolu ve varsayılan; kırmızı yalnızca uyarı metninde |
| U-17 | Ana metinlerde "relay", "pin", "app.log" gibi teknik terimler son kullanıcıya gösteriliyor. | `Ui.RelayMessage`, `MainForm.SetStatus` | "Sunucu"; teknik kod "Ayrıntılar"da |
| U-18 | Renkler (`Color.SeaGreen`, `DarkGoldenrod`, `DimGray`) tema/karşıtlık düşünülmeden sabit; `DarkGoldenrod` beyaz üzerinde ~3,3:1 (AA altı). | `MainForm.SetStatus` | §3 belirteçleri |

---

## 11. Açık sorular (ürün sahibi / proje yöneticisi)

1. **Bağlantı kodu biçimi:** IPv6 ve alan adı yazımı (`FOXI1:[::1]:8443:…`, `FOXI1:relay.firma.com.tr:443:…`)? S3-6 ile birlikte kesinleşmeli. Ayrıca kod relay'in güncelleme sunucusu adresini de taşımalı mı?
2. ~~Dosya aktarımı hedef klasörü~~ — **çözüldü (S3-2):** `İndirilenler\FoxiDesk\`, ayrı dosya onayı yok, "Dosya gönderebilir" izni yeterli.
3. **Viewer'da klavyeyle araç çubuğuna geçiş:** Odak uzak ekrandayken tüm tuşlar karşıya gider. Yerelde kalan bir kısayol (ör. Ctrl+Alt+Home veya Pause) gerekiyor mu? Şu an yalnızca F11 yerelde.
4. **Oturum sırasında izin daraltma** (host'un "Kontrolü geri al" demesi) protokol değişikliği ister; v0.5'e mi? Maket yalnızca "Bağlantıyı kes" içerir.
5. **Doğrulanmış firma rozeti** S3-7 (B-1 kapanışı) ile gelir; o zamana dek onay penceresinde her zaman "Doğrulanmamış kişi" yazar. Bu beklenen davranış mı (evet varsayıldı)?
6. **Yerel ağ modu (S3-0):** (a) Host ağda görünürlüğü kapatabilmeli mi ("Ağda görünme; yalnızca ID/IP ile bağlanılabilsin")? Maket her zaman görünür varsayar. (b) Yerel ağda ID nasıl atanıyor (sunucu yokken 9 haneli ID'nin çakışma riski)? (c) Keşif listesinde Windows bilgisayar adı mı yoksa yalnızca görünen ad mı yayınlanıyor? W-6 gereği yalnızca görünen ad (boşsa ID) önerilir. (d) Ortak (public) ağ profilinde keşif kapatılmalı mı?
