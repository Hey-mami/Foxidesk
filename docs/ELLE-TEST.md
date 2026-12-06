# Elle test adımları (Windows, iki VM)

> Not: Bu liste ilk (WinForms) arayüz için yazıldı; o arayüz kaldırıldı. Davranışlar yeni arayüze birebir taşındı (ADR-007), ancak düğme/menü adları biraz farklı olabilir. Yeni başlayan için önce `docs/HIZLI-TEST.md`.

Bu testler **iki Windows VM** ile yapılır:
- **VM-A** = bağlanan taraf (viewer)
- **VM-B** = bağlanılan taraf (host)

Relay sunucusu senin bilgisayarında veya VM-B'de çalışıyor olmalı (bkz. `relay/` belgesi).
Her adımın yanına ✅ / ❌ yaz. ❌ olursa `%AppData%\FoxiDesk\app.log` dosyasını ekle
(ürün adı farklıysa klasör adı da farklıdır).

---

## Yerel ağ ile hızlı test (relay yok)

Ayrıntılı, yeni başlayan dostu adımlar: `docs/HIZLI-TEST.md`. Kısa liste (iki bilgisayar aynı ağda, ayar yok veya `--lan`):

| # | Adım | Beklenen |
|---|---|---|
| L.1 | İki bilgisayarda exe'yi aç | "YEREL AĞ MODU" etiketi; ID hemen görünür; durum yeşil "● Hazır … (port 45000)". Güvenlik duvarı sorarsa Özel ağlar → İzin ver (bir kez gösterilen sarı ipucu "Anladım" ile kapanır) |
| L.2 | "Ağdaki cihazlar" | ≤ 5 sn içinde karşı tarafın ID'si, adresi ve "şimdi"; listede kendi ID'n yok |
| L.3 | Karşı tarafı kapat | ~8 sn sonra listeden düşer |
| L.4 | Çift tıkla → B'de onay | Normal onay penceresi; iki ekranda aynı güvenlik kodu; Kabul → görüntü, bant |
| L.5 | Bağlan kutusuna B'nin IP'si (`192.168.x.y` veya `192.168.x.y:45000`) | Aynı akış; pencere başlığında B'nin ID'si |
| L.6 | Bağlan kutusuna listede olmayan bir ID | "Bu ID ağda bulunamadı…" mesajı |
| L.7 | Oturum sürerken üçüncü bilgisayar/ikinci viewer bağlanır | "Cihaz şu anda meşgul" |
| L.8 | Ayarlar → "Relay sunucusu" seç, relay bilgilerini gir | Relay moduna geçer (etiket ve cihaz listesi gizlenir), eski davranış aynen |

## 0. Hazırlık

1. Her iki VM'de uygulamayı derle ve çalıştır (PowerShell, repo klasöründe):
   ```powershell
   dotnet build FoxiDesk.sln -c Release
   .\app\FoxiDesk.Desktop\bin\Release\net10.0-windows\FoxiDesk.exe
   ```
2. Hızlı test için ayarları komut satırından da verebilirsin (dosyaya kaydedilmez):
   ```powershell
   .\FoxiDesk.exe --relay 192.168.1.10:8443 --pin <64 karakterlik pin>
   ```
3. VM-A'da ekran düzeni **TR-Q**, VM-B'de önce **TR-Q**, sonra **EN-US** olacak (Ayarlar → Saat ve dil → Dil → Klavye).

## 1. Ayarlar

| # | Adım | Beklenen |
|---|---|---|
| 1.1 | İlk açılış (ayar yok) | **Yerel ağ modu** ile açılır ("YEREL AĞ MODU" etiketi, ID hemen görünür). Relay testleri için Ayarlar → "Relay sunucusu" seç |
| 1.2 | Pin alanına 63 karakter yaz, Kaydet | Kırmızı ünlem: "Pin tam olarak 64 onaltılık karakter…" — kaydetmez |
| 1.3 | Doğru relay sunucusu/port/pin gir, Kaydet | Port alanı varsayılan **8443**. Durum önce "Relay sunucusuna bağlanıyor…", sonra yeşil "● Çevrimiçi" |
| 1.4 | "Benim ID'm" | 9 hane, `482 913 075` biçiminde. "Kopyala" ile panoya gider |
| 1.5 | Uygulamayı ikinci kez aç | "… zaten çalışıyor" mesajı, ikinci kopya açılmaz |
| 1.6 | Uygulamayı kapat-aç | **Aynı ID** gelir (cihaz anahtarı kalıcı) |
| 1.7 | İlk açılışta Ayarlar → "Görünen ad (karşı tarafa gösterilir)" | Alan **boş** (Windows kullanıcı adı otomatik yazılmaz). Boşken Kaydet çalışır (W-6) |

## 2. Bağlantı ve onay

| # | Adım | Beklenen |
|---|---|---|
| 2.1 | VM-A'da VM-B'nin ID'sini yaz, **Bağlan** | VM-A'da "Onay bekleniyor… Güvenlik kodu: 123 456" |
| 2.2 | VM-B | Onay penceresi **en üstte** açılır: ad, büyük güvenlik kodu, kırmızı uyarı metni, 30 sn sayaç |
| 2.2b | VM-B onay penceresindeki kutular | "Ekranı görebilir" ✓ ve değiştirilemez; **"Kontrol edebilir" ☐ ve "Pano" ☐** (varsayılan yalnızca izleme, W-3) |
| 2.3 | İki ekrandaki güvenlik kodunu karşılaştır | **Birebir aynı** |
| 2.4 | VM-B'de hiçbir şeye dokunmadan **Enter**'a bas | İstek **reddedilir** (Enter kabul etmez). VM-A: "Karşı taraf bağlantıyı reddetti." |
| 2.5 | Tekrar bağlan, 30 sn bekle | Otomatik ret |
| 2.6 | Tekrar bağlan, onay penceresini çarpı ile kapat | Ret |
| 2.7 | Arka arkaya 3 ret sonrası 4. deneme | Onay penceresi **açılmaz**, istek sessizce reddedilir (10 dk). Test sonrası uygulamayı yeniden başlat |
| 2.7b | Onay penceresi açıkken VM-A'da viewer penceresini kapat (3 kez üst üste) | VM-B'de onay penceresi kendiliğinden kapanır. Bu iptaller **ret sayılmaz**: 4. denemede onay penceresi yine açılır |
| 2.8 | Tekrar bağlan, "Kontrol edebilir"i **işaretle**, **Kabul et** (Kontrol ✓, Pano ☐) | VM-A'da VM-B'nin ekranı görünür |
| 2.8b | Tekrar bağlan, kutulara dokunmadan **Kabul et** | Yalnızca görüntü: VM-A durum çubuğunda "Yalnızca izleme", fare/klavye gitmez |
| 2.9 | "Kabul et" düğmesi | Pencere açıldıktan sonra ilk ~1,5 sn pasif (yanlışlıkla tıklama önlemi) |
| 2.10 | "Bu cihazı engelle" | Ret; aynı viewer'dan yeni istekte pencere açılmaz. Ayarlar → "Engellenen cihazlar"dan kaldırınca tekrar açılır |
| 2.11 | Relay'i kapat, VM-A'dan bağlan | "Relay sunucusuna ulaşılamadı. Relay'in çalıştığını, adresi/portu ve güvenlik duvarını kontrol edin." (zaman aşımı mesajı **değil**); `app.log`'da "Bağlantı kurulamadı: kod=unreachable, …" satırı |
| 2.11b | Relay kapalıyken VM-B'de uygulamayı aç (veya açıkken relay'i kapatıp bekle) | Ana pencerede birkaç saniye içinde **kırmızı** "Relay sunucusuna ulaşılamadı…" + "Arka planda yeniden deneniyor…" (sonsuza dek "bağlanıyor…" kalmaz). VM-B `app.log`: "Relay bağlantı hatası: kod=unreachable" (aynı kod en fazla dakikada bir satır). Relay'i aç → kendiliğinden yeşil "● Çevrimiçi" |
| 2.12 | VM-B kapalıyken bağlan | "Cihaz çevrimiçi değil." |
| 2.13 | VM-A Ayarlar'da pin'in son hanesini değiştir, bağlan | "Relay sunucusunun kimliği doğrulanamadı. Ayarlardaki relay pinini kontrol edin."; `app.log`'da "Bağlantı kurulamadı: kod=pin" |
| 2.13b | VM-B Ayarlar'da pin'in son hanesini değiştir, Kaydet | Ana pencerede kırmızı "Relay sunucusunun kimliği doğrulanamadı. Ayarlardaki relay pinini kontrol edin." + "Arka planda yeniden deneniyor…"; `app.log`'da "Relay bağlantı hatası: kod=pin". Doğru pin'i geri yaz → "● Çevrimiçi". Pini düzeltmeden önce uygulamayı kapat-aç: hata yine görünür |
| 2.14 | VM-A'da görünen adı `Ali & Veli && Co` yap, bağlan (W-5) | VM-B onay penceresinde ve bantta ad **birebir** `Ali & Veli && Co` görünür (`&` kaybolmaz, altı çizili harf yok) |
| 2.15 | VM-B'de görünen ad **boş** (varsayılan), VM-A'dan bağlan (W-6) | VM-A pencere başlığı ve durum çubuğu ad yerine VM-B'nin **ID'sini** gösterir ("Bağlı: 482 913 075 · …"); "Son bağlantılar"da yalnızca ID; `?` görünmez |
| 2.16 | VM-A'da görünen ad boş, bağlan | VM-B onay penceresi: "Adını belirtmeyen biri bu bilgisayara bağlanmak istiyor."; bant ve bildirim balonu da aynı ifadeyi kullanır |

## 3. Her zaman görünen bant (VM-B)

| # | Adım | Beklenen |
|---|---|---|
| 3.1 | Oturum açıkken VM-B'nin ekranına bak | Üst ortada koyu bant: kırmızı nokta, "FoxiDesk ile bağlı: <ad> · 00:12 · [Bağlantıyı kes]", süre her saniye artar |
| 3.2 | Bandı sürüklemeye çalış / Alt+F4 | Taşınmaz, kapanmaz |
| 3.3 | Başka bir pencereyi "her zaman üstte" yap / tam ekran video aç | Bant en geç 1 sn içinde yine üstte |
| 3.4 | Banda tıkla | Odak çalmaz (yazdığın pencere aktif kalır) |
| 3.5 | Görev çubuğu | Bant görev çubuğunda **görünmez**; bildirim alanında simge var, sağ tık → "Bağlantıyı kes" |
| 3.6 | Banttaki **Bağlantıyı kes** | Oturum biter, bant ve simge kaybolur, VM-A'da "Bağlantı sonlandırıldı" |
| 3.7 | VM-B'de 2 (veya 3) monitör varken bağlan (W-4) | **Her monitörün** üst ortasında birer bant; hepsinde süre ve "Bağlantıyı kes" var. 3.2–3.4 her bantta geçerli |
| 3.8 | 2. monitördeki banttaki **Bağlantıyı kes** | Oturum biter, **tüm** bantlar kaybolur |
| 3.9 | Oturum açıkken monitör ekle/çıkar veya bir monitörün çözünürlüğünü değiştir | Bantlar birkaç saniye içinde yeni düzene göre yeniden oluşur: her monitörde tam bir bant, eski konumda artık bant kalmaz |

## 4. Görüntü

| # | Adım | Beklenen |
|---|---|---|
| 4.1 | VM-B'de pencere sürükle, video oynat | VM-A'da akıcı (≥15 kare/sn hedef) |
| 4.2 | "Ölçek: Sığdır" ↔ "Ölçek: 1:1" | Sığdır: pencereye sığar; 1:1: kaydırma çubukları çıkar |
| 4.3 | F11 | Tam ekran; tekrar F11 ile geri döner (F11 uzak tarafa gitmez) |
| 4.4 | Yenile | Ekran tamamen yeniden gelir |
| 4.5 | VM-B'de imleç şekli değişsin (metin kutusu üstü → I imleci) | VM-A'da uzak imleç doğru şekil/konumda |
| 4.6 | Oturum sırasında VM-B'nin çözünürlüğünü değiştir (ör. 1920×1080 → 1280×720), sonra geri al | Görüntü 1–2 sn içinde yeni boyuta geçer; monitör listesinde yeni boyut görünür; **fare tıklamaları doğru yere** gider (köşelere tıklayarak dene). Çökme yok |
| 4.6b | Oturum sırasında VM-B'de ölçeklemeyi değiştir (100% → 150%) | 4.6 ile aynı: görüntü ve fare eşlemesi doğru kalır |
| 4.7 | VM-B'de UAC penceresi aç (ör. yönetici olarak Not Defteri), **10 sn bekle**, sonra kapat | UAC açıkken görüntü donar (beklenen, Faz 5). UAC kapanınca görüntü 1 sn içinde **akıcı** devam eder (≥15 kare/sn, GDI'deki ~10 kare/sn'ye düşmez). app.log'da "GDI" geçişi yok |
| 4.7b | 4.7'yi Ctrl+Alt+Del ekranıyla ve Win+L (kilit, 10 sn) ile tekrarla | Aynı: dönüşte akıcı görüntü |
| 4.7c | Hızlı hareket ettirmeden yalnızca imleci oynat, sonra Yenile | Boş/siyah kare görünmez |
| 4.8 | Ctrl+Alt+Del düğmesi | Pasif; üzerine gelince "Servis modunda kullanılabilir (Faz 5)" |
| 4.9 | "Sığdır" modunda pencereyi küçült, VM-B'de yazı yaz / pencere sürükle | Görüntüde ince çizgi/dikiş (seam) kalmaz |
| 4.10 | VM-B'de imleci 2. monitöre götür (VM-A'da 1. monitör seçili) veya imleci gizleyen bir video oynat | VM-A'da **yerel imleç görünür** (fare kaybolmaz); uzak imleç geri gelince yerel imleç yine gizlenir |
| 4.11 | VM-A'da ekran ölçeğini 150% ve 200% yap, uygulamayı yeniden başlat; ana pencere, Ayarlar, onay penceresi (VM-B'de de 150%), "Cihaz kimliği değişti" penceresi | Metinler kesilmez/sıkışmaz; kırmızı uyarı kutusu ve düğmeler orantılı büyür |

## 5. Çoklu monitör (VM-B'ye ikinci ekran ekle)

| # | Adım | Beklenen |
|---|---|---|
| 5.1 | Monitör listesi | "1: DISPLAY1 (1920×1080) · birincil", "2: …" |
| 5.2 | 2. monitörü seç | Görüntü 2. monitöre geçer, fare o monitörde doğru yere tıklar |
| 5.3 | VM-B'de 2. monitör birincilin **solunda** olsun (negatif koordinat) | Fare yine doğru yere gider |

## 6. Fare

| # | Adım | Beklenen |
|---|---|---|
| 6.1 | Sol/sağ/orta tık, çift tık, sürükle-bırak | Doğru çalışır |
| 6.2 | Tekerlek, yatay tekerlek (varsa) | Kaydırır |
| 6.3 | Geri/İleri yan düğmeleri (X1/X2), tarayıcıda | Geri/ileri |
| 6.4 | "Sığdır" modunda köşelere tıkla | Uzak köşelere denk gelir |
| 6.5 | Sol tuş basılıyken VM-A penceresinden çık ve Alt+Tab yap | VM-B'de sol tuş basılı **kalmaz** |
| 6.6 | Kontrol izni ☐ ile bağlan | Görüntü var, fare/klavye uzak tarafa **gitmez** ("Yalnızca izleme") |

## 7. Klavye matrisi

Metin: Not Defteri'ne şunu yaz: `ğüşıöçİĞÜŞÖÇ @ € { } [ ] \ |`

| # | VM-A → VM-B | Mod | Beklenen |
|---|---|---|---|
| 7.1 | TR-Q → TR-Q | Fiziksel | Metin **birebir doğru** (AltGr+Q = @, AltGr+E = €, AltGr+7/8/9/0 = { [ ] }, AltGr+- = \, AltGr+< = \|) |
| 7.2 | TR-Q → EN-US | Fiziksel | Tuş **konumları** EN düzenine göre yazılır (ğ yerine [ vb.) — **beklenen** davranış |
| 7.3 | TR-Q → EN-US | Metin | Türkçe karakterler ve @ € { } [ ] \ \| **doğru** yazılır |
| 7.4 | Tümü | Her iki mod | Ctrl+C / Ctrl+V, Ctrl+A, Shift+ok ile seçim, Alt+F4 (uzak pencereyi kapatır, VM-A'yı değil), Alt+Tab ve Win tuşu (yerelde kalır — bilinen sınırlama, aşağıda), Esc, F1–F12 (F11 hariç), Home/End/PgUp/PgDn, sağ Ctrl, NumLock'lu sayısal tuşlar |
| 7.4b | PrintScreen | Fiziksel | VM-B'de ekran görüntüsü alınır (VM-B'de Paint'e Ctrl+V ile yapıştırınca VM-B'nin ekranı gelir). Alt+PrintScreen = VM-B'deki etkin pencere |
| 7.4c | NumLock | Her iki mod | VM-B'de NumLock ışığı/durumu değişir (sayısal tuş takımı 1 → "1" ya da End). Pause **değil** |
| 7.4d | Pause (ör. komut isteminde `dir /s` çalışırken) | Fiziksel | VM-B'de çıktı duraklar, bir tuşla devam eder. NumLock durumu **değişmez** |
| 7.5 | AltGr'ye basılı tut, bırak, sonra "a" yaz | VM-B'de **Ctrl+Alt basılı kalmaz** (yalnızca "a" yazılır) |
| 7.6 | Alt'a tek başına bas-bırak | VM-A'da pencere menüsü açılmaz; VM-B'de Alt gider (ör. Not Defteri menüsü vurgulanır) |
| 7.7 | Bir tuşu basılı tut | VM-B'de otomatik tekrar |
| 7.8 | Metin modunda ölü tuş (EN-US Uluslararası düzenle ^ + e) | ê |
| 7.8b | Metin modunda birleşmeyen ölü tuş (EN-US Uluslararası: ^ sonra x; ' sonra t) | `^x`, `'t` — **iki karakter de** yazılır |
| 7.9 | Araç çubuğunda "Klavye: Fiziksel/Metin" değiştir | Mod değişir, ayar kalıcı olur |

## 8. Takılı tuş testi

| # | Adım | Beklenen |
|---|---|---|
| 8.1 | Shift'e basılı tutarken VM-A'da Alt+Tab ile başka pencereye geç | VM-B'de Shift basılı **kalmaz** (büyük harf yazmaz) |
| 8.2 | Ctrl basılıyken viewer penceresini kapat | VM-B'de Ctrl basılı kalmaz |
| 8.3 | Ctrl basılıyken VM-A'nın ağ kablosunu çek (VM ağ bağdaştırıcısını kapat) | Bağlantı düşer; VM-B'de Ctrl basılı kalmaz (host oturum sonunda her şeyi bırakır) |

## 9. Pano (onayda "Pano" ✓, VM-A araç çubuğunda **"Panoyu paylaş" açık**)

Viewer panosu her oturumda **kapalı** başlar; host izin verse bile teknisyen "Panoyu paylaş"ı açmadıkça hiçbir yöne geçmez (W-1).

| # | Adım | Beklenen |
|---|---|---|
| 9.0 | Pano ✓ ile bağlan, "Panoyu paylaş"a **dokunma**. VM-A'da metin kopyala → VM-B'de yapıştır; VM-B'de metin kopyala → VM-A'da yapıştır | Düğme etkin ama **basılı değil**. Hiçbir yönde geçmez: VM-B'de eski pano, VM-A'da kendi kopyaladığın metin kalır |
| 9.0b | "Panoyu paylaş"ı aç, 9.0'ı tekrarla | İki yönde de geçer |
| 9.0c | Oturum ortasında "Panoyu paylaş"ı kapat, iki tarafta kopyala | Artık hiçbir yönde geçmez |
| 9.0d | Bağlantıyı kes, aynı cihaza yeniden bağlan (Pano ✓) | "Panoyu paylaş" yine **kapalı** başlar |
| 9.0e | Pano ☐ ile bağlan | "Panoyu paylaş" pasif; üzerine gelince "Karşı taraf pano izni vermedi." |
| 9.1 | VM-A'da metin kopyala, VM-B'de yapıştır | Aynı metin (Türkçe karakterler dahil) |
| 9.2 | VM-B'de kopyala, VM-A'da yapıştır | Aynı metin |
| 9.3 | Çok kısa aralıklarla iki tarafta kopyala | Sonsuz döngü yok (app.log büyümez, CPU normal) |
| 9.4 | Pano ☐ ile bağlan | Pano hiçbir yöne geçmez |
| 9.5 | 2 MB'lık metin kopyala | Gönderilmez (1 MiB sınırı), çökme yok |
| 9.6 | VM-B'de parola yöneticisinden (KeePass/KeePassXC, Bitwarden masaüstü, 1Password) bir parola kopyala | Parola VM-A'ya **gitmez** (uygulama "izlenmesin / geçmişe alınmasın" işareti koyar). Ardından normal metin kopyala → gider |
| 9.7 | Oturum bittikten sonra VM-B'de metin kopyala, Görev Yöneticisi'nde uygulamanın CPU'su | Pano okunmaz (oturum dışında dinleyici yok); app.log'a pano satırı düşmez |
| 9.8 | Pano ☐ ile bağlan, VM-B'de parola/metin kopyala | Hiçbir şey okunmaz/gönderilmez |

## 9b. Dosya gönderme (VM-A → VM-B)

Onayda **"Dosya gönderebilir"** varsayılan **kapalı**dır. Gelen dosyalar VM-B'de `İndirilenler\FoxiDesk\` klasörüne yazılır.

| # | Adım | Beklenen |
|---|---|---|
| 9b.1 | "Dosya gönderebilir" ☐ ile bağlan | VM-A'da "Dosya gönder…" pasif; pencereye dosya sürüklenince imleç "yasak" |
| 9b.2 | "Dosya gönderebilir" ✓ ile bağlan, "Dosya gönder…" → küçük bir `.txt` seç | Durum çubuğunda ilerleme, sonra "Dosya gönderildi: …". dosya VM-B'de klasörde, içerik aynı. *(VM-B balonu "Dosya alındı: …": MainForm bağlantısı ayrı commit'te — yoksa bu kontrolü atla)* |
| 9b.3 | VM-B'de dosyaya sağ tık → Özellikler | Altta **"Bu dosya başka bir bilgisayardan geldi…"** (Engellemeyi kaldır) kutusu var. PowerShell: `Get-Content "$env:USERPROFILE\Downloads\FoxiDesk\<ad>" -Stream Zone.Identifier` → `ZoneId=3` |
| 9b.4 | Aynı dosyayı tekrar gönder | Üzerine yazılmaz: `ad (1).txt` oluşur |
| 9b.5 | Bir `.exe` (ör. `notepad.exe` kopyası) gönder, VM-B'de çift tıkla | SmartScreen / "Yayımcı doğrulanamadı" uyarısı çıkar (MOTW) |
| 9b.6 | 1–2 GB'lık dosyayı **sürükle-bırak** ile gönder; gönderirken fareyi oynat, uzak ekranda pencere sürükle | İlerleme çubuğu ilerler; görüntü ve fare akmaya devam eder (donma yok) |
| 9b.7 | 9b.6 sırasında durum çubuğunda **"İptal"** | "Dosya gönderimi iptal edildi."; VM-B'de klasörde `.part` veya yarım dosya **kalmaz** |
| 9b.8 | 9b.6 sırasında VM-B'de bandın "Bağlantıyı kes"i | VM-A: "Bağlantı koptu; dosya gönderilemedi."; VM-B'de yarım dosya kalmaz |
| 9b.9 | VM-A'da `CON.txt` adlı dosya oluşturmayı dene (Windows izin vermez) — bunun yerine adında görünmez U+202E (sağdan sola) karakteri olan bir dosya gönder (ör. PowerShell: `New-Item ("a" + [char]0x202E + "gpj.exe")`) | "Dosya adı güvenli değil…" ; VM-B'de hiçbir şey yazılmaz |
| 9b.10 | Bir klasör sürükle-bırak / iki dosya birden | "Klasör gönderilemez…" / "Tek seferde bir dosya gönderilebilir." |
| 9b.11 | Gönderim sürerken ikinci bir dosya sürükle | Kabul edilmez ("Başka bir dosya gönderiliyor") |
| 9b.12 | VM-B'de `%LocalAppData%\FoxiDesk\audit.log` | `file_received` (`size=…;name=…`) ve iptal/ret için `file_rejected` (`reason=…`) satırları; **dosya içeriği yok** |
| 9b.13 | VM-B'de diski neredeyse doldur, büyük dosya gönder | "Dosya okunamadı ya da karşı tarafta kaydedilemedi…"; yarım dosya kalmaz |

## 10. Bağlantıyı kesme ve kimlik

| # | Adım | Beklenen |
|---|---|---|
| 10.1 | VM-A'da "Bağlantıyı kes" | Her iki tarafta oturum biter; VM-B'de bant kaybolur |
| 10.2 | VM-B'de uygulamayı kapat | VM-A'da "Bağlantı kapandı…" |
| 10.3 | Denetim logu | `%LocalAppData%\FoxiDesk\audit.log` (kullanıcıya özel; `%ProgramData%`'da **oluşmaz**, W-7): istek/kabul/ret/başla/bitti satırları; **ekran/tuş/pano içeriği yok** |
| 10.4 | VM-B'de cihaz anahtarını sil (PowerShell, aşağıda), uygulamayı yeniden aç, VM-A'dan bağlan | VM-A'da kırmızı "CİHAZ KİMLİĞİ DEĞİŞTİ" uyarısı; Enter = İptal. "Riski anlıyorum" işaretlenmeden "güven" düğmesi pasif |
| 10.5 | "Yeni anahtara güven ve bağlan" | Bağlanır; sonraki bağlantılarda uyarı çıkmaz |

Cihaz anahtarını silmek (VM-B, uygulama kapalıyken):
```powershell
$k = [System.Security.Cryptography.CngKey]::Open("FoxiDesk-Device"); $k.Delete()
Remove-Item "$env:APPDATA\FoxiDesk\device.cer"
```

## 11. Kararlılık

| # | Adım | Beklenen |
|---|---|---|
| 11.1 | 30 dk açık oturum | Bellek sabit (Görev Yöneticisi), donma yok |
| 11.2 | VM-B'yi kilitle (Win+L) ve aç | Görüntü kilitliyken durabilir; açınca **akıcı** devam eder (GDI'ye kalıcı geçiş yok) |
| 11.3 | Hyper-V "Gelişmiş oturum" / RDP içinde host | DXGI çalışmazsa GDI yedeğine geçer (görüntü yine gelir, daha düşük fps) |
| 11.4 | Oturum sırasında VM-B'de ekran kartı sürücüsünü yeniden başlat (Win+Ctrl+Shift+B) | Görüntü kısa süre durur, sonra devam eder. GDI'ye düşülse bile en geç ~3 sn sonra DXGI'ye (akıcı görüntüye) geri dönülür |
| 11.5 | Oturum açıkken VM-B'de Windows'u yeniden başlat / oturumu kapat | Windows **"bu uygulama kapanmayı engelliyor"** ekranı göstermeden kapanır |
| 11.6 | Görev Yöneticisi'nde uygulamayı "Görevi sonlandır" | Uygulama hemen kapanır |

## Bilinen sınırlamalar (bu sürüm)

- **Dosya aktarımı yalnızca VM-A → VM-B** (teknisyenden kullanıcıya). Ters yön, klasör ve aynı anda birden çok dosya sonraki sürümde.
  Kopan aktarım yeniden baştan gönderilir (v1 alıcısı yarım dosyayı güvenlik için siler; protokol devam etmeyi destekler).

- **Win tuşu ve Alt+Tab / Win+Tab yerelde çalışır** (VM-A'da). Bunları uzak tarafa göndermek düşük seviyeli klavye kancası
  (low-level keyboard hook) gerektirir; güvenlik ve kararlılık nedeniyle şimdilik eklenmedi. Uzak tarafta pencere değiştirmek için fareyi
  (görev çubuğu) kullan.
- **UAC / Ctrl+Alt+Del / kilit ekranı** (güvenli masaüstü) görüntülenemez ve kontrol edilemez; bu ekranlar açıkken görüntü donar.
  Servis modu (Faz 5) ile çözülecek.
- **NumLock / Pause:** ikisi de aynı scancode (0x45) ile gelir; host bu iki tuşu scancode yerine sanal tuş koduyla gönderir
  (`SendInputInjector` açıklaması). Bu yüzden tuş düzeni farkından etkilenmezler.
