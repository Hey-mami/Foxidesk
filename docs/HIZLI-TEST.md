# Hızlı test: aynı Wi-Fi'daki iki bilgisayar (sunucu yok)

Gerekenler: aynı ev ağına (Wi-Fi veya kablo) bağlı **iki Windows bilgisayar**. Relay sunucusu, pin veya IP gerekmez.

## 1. Programı indir
1. GitHub'da repo → **Actions** → en üstteki yeşil ✓ çalıştırma (dal `faz/ci-lan` veya `main`).
2. Sayfanın altında **Artifacts** → **FoxiDesk-win-x64** → indir, zip'i aç.
3. İçindeki `FoxiDesk.App.exe` dosyasını iki bilgisayara da kopyala (USB bellek, paylaşılan klasör…).

## 2. İki bilgisayarda da çalıştır
- `FoxiDesk.App.exe`'ye çift tıkla.
- **SmartScreen** ("Windows bilgisayarınızı korudu") çıkarsa: **Ek bilgi** → **Yine de çalıştır**. (Exe henüz imzasız.)
- **Windows Güvenlik Duvarı** sorarsa: **Özel ağlar** kutusu işaretli olsun → **İzin ver**.
- Ana pencerede **"YEREL AĞ MODU"** etiketi ve **Benim ID'm** görünür.

## 3. Bağlan (A bilgisayarından B'ye)
1. A'da **"Ağdaki cihazlar"** listesinde birkaç saniye içinde B'nin ID'si belirir (B'nin ana penceresindeki ID ile aynı).
2. Satıra çift tıkla (veya seç → **Seçiliye bağlan**).

## 4. B'de onayla
1. B'de onay penceresi açılır. A'daki pencerede yazan **güvenlik kodu** ile B'dekini karşılaştır — **aynı olmalı**.
2. Aynıysa **Kabul et**. A'da B'nin ekranı görünür; B'de üstte kırmızı bant çıkar.
3. Bitirmek için bantta veya A'da **Bağlantıyı kes**.

## Sorun giderme

| Sorun | Çözüm |
|---|---|
| Liste boş kalıyor | Diğer bilgisayarda program açık mı? İkisi aynı Wi-Fi'da mı? **Misafir ağı** cihazları birbirinden yalıtır (AP isolation) — ana ağa bağlanın. |
| Hâlâ boş | Windows ağı **Ortak (Public)** sayıyor olabilir: Ayarlar → Ağ ve İnternet → Wi-Fi → ağın adı → **Özel ağ**. Güvenlik duvarında izin verilmediyse: Windows Güvenliği → Güvenlik duvarı → "Uygulamaya izin ver" → FoxiDesk için **Özel** ✓. |
| Yine görünmüyor | Bağlan kutusuna B'nin **IP adresini** yaz (ör. `192.168.1.20`) → **Bağlan**. B'de IP'yi öğrenmek için: Başlat → `cmd` → `ipconfig` → "IPv4 Address" satırı. |
| "Cihaza ulaşılamadı" | B'de güvenlik duvarı izni (yukarıda) ve iki bilgisayarın aynı ağda olduğu. |
| "Güvenlik uyarısı: bu adresteki cihaz … değil" | Listedeki ID ile o adresteki cihaz eşleşmedi. Bağlanma; listeyi **Yenile** ve tekrar dene. |
| Güvenlik kodları farklı | **Reddet.** Arada başka biri olabilir. |

Sorun sürerse iki bilgisayarda `%AppData%\FoxiDesk\app.log` dosyasını gönder.
