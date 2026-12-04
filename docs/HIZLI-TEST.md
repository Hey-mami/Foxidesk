# Hızlı test: aynı Wi-Fi'daki iki bilgisayar (sunucu yok)

Gerekenler: aynı ev ağına (Wi-Fi veya kablo) bağlı **iki Windows bilgisayar** (Windows 10 veya 11). Sunucu, pin veya IP gerekmez.
Aşağıda bilgisayarlara **A** (destek veren, bağlanan) ve **B** (destek alan, ekranı görülen) diyoruz.

## 1. Programı indir
1. GitHub'da repo → **Actions** → en üstteki yeşil ✓ çalıştırma (dal `faz/3-urun`, `faz/ci-s3-11` veya `main`).
2. Sayfanın altında **Artifacts** → **FoxiDesk-Desktop-win-x64** → indir, zip'i aç.
3. İçindeki **`FoxiDesk.exe`** dosyasını iki bilgisayara da kopyala (USB bellek, paylaşılan klasör…).
   - İsterseniz aynı klasördeki `SHA256SUMS.txt` ile dosyayı doğrulayabilirsiniz: PowerShell'de `Get-FileHash .\FoxiDesk.exe` → çıkan değer dosyadakiyle aynı olmalı.

> **Yedek:** Yeni arayüzde bir sorun çıkarsa eski arayüz hâlâ var: Artifacts → **FoxiDesk-win-x64** → `FoxiDesk.App.exe`.
> İkisi aynı anda çalışmaz (aynı ayarları ve portları kullanır); önce birini kapatın.

## 2. İki bilgisayarda da çalıştır
1. `FoxiDesk.exe`'ye çift tıkla.
2. **SmartScreen** ("Windows bilgisayarınızı korudu") çıkarsa: **Ek bilgi** → **Yine de çalıştır**. (Program henüz imzasız.)
3. İlk açılışta kısa bir kurulum gelir:
   - **"Bu ağda (sunucusuz)"** seçili olsun (varsayılan) → **Devam**.
   - **Anladım, devam** → (isteğe bağlı) adınızı yazın veya **Atla** → **Başla**.
4. **Windows Güvenlik Duvarı** sorarsa: **Özel ağlar** kutusu işaretli olsun → **İzin ver**.
5. **Bu bilgisayar** sayfasında büyük bir **ID** (ör. `482 913 075`) ve yeşil **"Bağlantı bekleniyor"** rozeti görünür.
   Sol altta **"Yerel ağ · 192.168.x.x"** yazar.

## 3. Bağlan (A'dan B'ye)
1. A'da soldan **Bağlan** sayfasını aç.
2. **"Bu ağdaki cihazlar"** listesinde birkaç saniye içinde B'nin ID'si belirir (B'nin ekranındaki ID ile aynı olmalı).
3. Satıra **çift tıkla** (veya seç → **Bağlan**). Ayrı bir pencere açılır: "… bağlanılıyor".

## 4. B'de onayla
1. B'de **Bağlantı isteği** penceresi açılır. A'daki pencerede yazan **güvenlik kodu** ile B'dekini karşılaştır — **aynı olmalı**.
2. Fare/klavye kullanımına izin vermek istersen **"Fare ve klavyeyi kullanabilir"** kutusunu işaretle (varsayılan: yalnızca izleme).
3. **Kabul et**'e bas (ilk 1,5 saniye basılamaz; bu bilerek böyle). A'da B'nin ekranı görünür; B'de ekranın üstünde koyu bir bant çıkar.
4. Bitirmek için B'de banttaki veya A'da sağ üstteki **Bağlantıyı kes**.

## 5. Kısaca denenecekler (isteğe bağlı)
- A'da araç çubuğu: **Sığdır / 1:1**, **tam ekran (F11)**, **Pano paylaş** (her bağlantıda kapalı başlar), **Dosya gönder…** (B'de "Dosya gönderebilir" izni verildiyse; dosya B'nin `İndirilenler\FoxiDesk` klasörüne gider).
- A'da **Cihazlar** sayfası: bağlandığınız cihaz burada listelenir. Satırdaki **⋯** → **Yeniden adlandır…** ile kendi adınızı verin.
- B'de art arda 3 kez **Reddet**: 10 dakika boyunca yeni istekler otomatik reddedilir (bilerek; kaldırma düğmesi yok).
- Ayarlar → Genel → Tema: **Açık / Koyu**.
- **Sohbet:** A'da araç çubuğundaki konuşma balonu → sağda panel açılır. Yazıp **Enter** (yeni satır: Shift+Enter). B'de mesaj gelince sağ altta sohbet penceresi açılır (odak çalmaz); banttaki balonda okunmamış sayısı görünür. B'den cevap yazın, A'da panel kapalıysa düğmede kırmızı sayı çıkar.
- **Ekranda çizim:** A'da kalem düğmesi → üstte palet açılır (bu sırada fare B'ye gitmez). Ok, kutu, kalem veya lazerle çizin; B'nin ekranında görünür, B yine tıklayabilir (çizim tıklamayı engellemez). B'de banttaki kalem → **Çizimleri temizle** veya **Çizime izin ver** işaretini kaldırın: çizimler silinir, A'da kalem düğmesi pasifleşir. A'da palette **Kapat** ile normal kontrole dönün.

## Sorun giderme

| Sorun | Çözüm |
|---|---|
| "FoxiDesk zaten çalışıyor" / pencere öne gelmiyor | Program zaten açık; görev çubuğundaki simgesine tıklayın. Eski arayüz (`FoxiDesk.App.exe`) açıksa kapatın. |
| Liste boş kalıyor | Diğer bilgisayarda program açık mı? İkisi aynı Wi-Fi'da mı? **Misafir ağı** cihazları birbirinden ayırır — ana ağa bağlanın. |
| B'de "Bu ağ 'Ortak' olarak işaretli…" uyarısı | Windows bu ağı **Ortak** sayıyor; diğer bilgisayar B'yi listede bulamayabilir. Ev/iş ağıysa uyarıdaki **Ağ ayarlarını aç** → ağın **Özellikler**'i → **Özel ağ**. FoxiDesk'e dönünce uyarı kendiliğinden kalkar. Misafir/kafe ağında Ortak kalsın; IP adresiyle bağlanın. |
| Hâlâ boş | Windows ağı **Ortak (Public)** sayıyor olabilir: Ayarlar → Ağ ve İnternet → Wi-Fi → ağın adı → **Özel ağ**. Güvenlik duvarında izin verilmediyse: Windows Güvenliği → Güvenlik duvarı → "Uygulamaya izin ver" → FoxiDesk için **Özel** ✓. |
| Yine görünmüyor | Bağlan kutusuna B'nin **IP adresini** yazın (B'de sol altta "Yerel ağ · 192.168.1.20" gibi yazar) → **Bağlan**. |
| B'de "Ağ bağlantısı yok" | B Wi-Fi'a bağlı değil. Bağlanınca kendiliğinden "Bağlantı bekleniyor"a döner. |
| B'de "Otomatik bulma kısıtlı" | Başka bir program UDP 45100'ü kullanıyor. Sorun değil: A'da B'nin IP adresini yazarak bağlanın. |
| B'de "Bağlantı portu kullanımda" | 45000–45009 portları dolu (çoğunlukla açık kalmış başka bir FoxiDesk). Diğer FoxiDesk pencerelerini kapatıp **Tekrar dene**. |
| "Cihaza ulaşılamadı" | B'de güvenlik duvarı izni (yukarıda) ve iki bilgisayarın aynı ağda olduğu. |
| "Bu adresteki cihaz beklenen cihaz değil" | Listedeki ID ile o adresteki cihaz eşleşmedi. Bağlanmayın; listeyi yenileyip tekrar deneyin. |
| A'da pencere daraltınca araç çubuğu düğmeleri kayboldu | Normal: dar pencerede ölçek, klavye, yenile, monitör seçimi, pano ve dosya gönderme sağdaki **⋯** menüsüne taşınır. **Bağlantıyı kes** ve güvenlik kodu her zaman görünür. |
| Güvenlik kodları farklı | **Reddet.** Arada başka biri olabilir. |

Sorun sürerse iki bilgisayarda `%AppData%\FoxiDesk\app.log` dosyasını gönderin
(Ayarlar → Hakkında → **Log klasörünü aç**). Bu dosyada ekran içeriği veya yazdıklarınız bulunmaz.
