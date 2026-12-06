# Hız testi: FoxiDesk ve AnyDesk yan yana

Bu sayfa, FoxiDesk'in ne kadar hızlı ve akıcı olduğunu **kendi gözünüzle** ölçmeniz için. Programcı olmanız gerekmez.
Bir telefon, iki bilgisayar ve yaklaşık 30 dakika yeter.

> **Not:** Ölçüm sırasında hiçbir ekran görüntüsü veya içerik kaydedilmez. FoxiDesk'in ölçüm paneli ve CSV dosyası yalnızca **sayı** tutar (süreler, kare sayısı, veri hızı).

---

## 1. Ne lazım?

| Gereken | Açıklama |
|---|---|
| **Host** bilgisayar | Uzaktan bağlanılacak bilgisayar (ekranı paylaşılan). |
| **Viewer** bilgisayar | Bağlanan teknisyenin bilgisayarı. |
| **Telefon** | Fotoğraf veya ağır çekim video çekebilen herhangi bir telefon. Ağır çekim (240 kare/sn) varsa daha iyi. |
| FoxiDesk ve AnyDesk | İkisi de iki bilgisayarda kurulu olsun. |
| Bir Word/PDF belgesi | En az 10 sayfa, yazı dolu (kaydırma testi için). |
| Bir YouTube videosu | 1080p, hareketli bir video (video testi için). |

İki bilgisayarı **yan yana** koyun. Telefonla ikisini **aynı karede** görebilmelisiniz.

---

## 2. Gecikme desenini açın (host bilgisayarda)

Host bilgisayarda komut istemini (cmd) açın ve FoxiDesk'in bulunduğu klasörde şunu yazın:

```bat
FoxiDesk.exe --latency-pattern
```

Ekranı kaplayan siyah bir pencere açılır:

- Ortada **büyük bir sayı** var. Bu sayı milisaniyedir (1 ms = saniyenin binde biri) ve sürekli artar.
- Altında **bir kare** var. Kare her yarım saniyede siyah ↔ beyaz değişir.
- Kareye **tıklarsanız** kısa süre **kırmızı** yanar.
- `Esc` ile kapanır. `F` tuşu tam ekran ile pencere arasında geçiş yapar.

Bu pencere ağa bağlanmaz, hiçbir şey kaydetmez. AnyDesk testinde de **aynı pencereyi** kullanacağız.

---

## 3. Fotoğraf yöntemi (gecikmeyi ölçmek)

Fikir basit: Host ekranındaki sayı ile viewer ekranında görünen sayı arasındaki **fark**, görüntünün size kaç milisaniyede ulaştığıdır.

1. Viewer bilgisayardan host'a bağlanın (önce AnyDesk ile, sonra FoxiDesk ile — bkz. Bölüm 5).
2. Viewer penceresinde host'un ekranı görünsün; desen penceresi tam görünür olsun.
3. Telefonu öyle tutun ki **iki ekran da** aynı fotoğrafa girsin.
4. **10 fotoğraf** çekin (birkaç saniye arayla).
5. Her fotoğrafta iki sayıyı okuyun ve farkı yazın:
   `gecikme = host'taki sayı − viewer'daki sayı`
   Örnek: host `052310`, viewer `052248` → gecikme **62 ms**.
6. Sayı okunamayan (bulanık, iki rakam üst üste) fotoğrafları atın.
7. Kalan farkları küçükten büyüğe sıralayın, **ortadakini** (ortanca) yazın.

> **İpucu:** Ekranlar saniyede 60 kez yenilendiği için sayı 16–17 ms'lik adımlarla değişir. Bu yüzden tek bir fotoğraf ±17 ms yanılabilir; 10 fotoğrafın ortancası güvenilirdir.

### Tıklama → ışık (isteğe bağlı, ağır çekimle)

1. Telefonu **ağır çekim** video moduna alın.
2. Hem viewer'daki fareyi (eliniz) hem de host ekranındaki kareyi çekin.
3. Viewer penceresinde desen karesine tıklayın.
4. Videoda, farenin tıklandığı kare ile host ekranındaki karenin kırmızı olduğu kare arasındaki **kare sayısını** sayın.
   240 kare/sn videoda her kare ≈ 4,2 ms'dir. Örnek: 25 kare → ≈ 104 ms.

---

## 4. Senaryolar

Her senaryoyu **önce AnyDesk**, sonra **FoxiDesk** ile yapın. Sonra sırayı değiştirip bir kez daha yapın (önce FoxiDesk). Böylece "ikinci denemede alıştım" etkisi dengelenir.

| # | Senaryo | Nasıl | Neye bakılır |
|---|---|---|---|
| A | **Gecikme deseni** | Bölüm 3 | Ortanca gecikme (ms) |
| B | **Belge kaydırma** | Word/PDF belgesini fare tekerleğiyle 10 sn boyunca hızlıca aşağı-yukarı kaydırın | Akıcılık puanı (1–5), takılma var mı, yazı ne kadar sürede netleşiyor |
| C | **Video** | YouTube'da 1080p videoyu 30 sn oynatın | Akıcılık puanı (1–5), görüntü bozulması var mı |
| D | **Pencere sürükleme** | Bir pencereyi başlığından tutup ekranda 10 sn daire çizerek gezdirin | Akıcılık puanı (1–5), pencere fareden geride kalıyor mu |
| E | **İmleç hissi** | Fareyi hızlıca çizgiler çizerek oynatın | İmleç elinizi hemen takip ediyor mu (1–5) |

**Akıcılık puanı:** 1 = çok takılıyor, 3 = kullanılabilir, 5 = yerel bilgisayar gibi.

Testi önce **kablolu** ağda, sonra **Wi-Fi**'da yapın.

---

## 5. FoxiDesk'te ölçüm paneli (Ctrl+Shift+D)

FoxiDesk ile bağlıyken viewer penceresinde **Ctrl+Shift+D** tuşlarına basın. Sol üstte bir ölçüm paneli açılır (tekrar basınca kapanır). Panel saniyede bir güncellenir:

| Satır | Anlamı |
|---|---|
| Kodlayıcı | Host görüntüyü nasıl sıkıştırıyor: "H.264 · donanım" (en iyisi), "H.264 · yazılım" veya "JPEG karolar" |
| Kodlama (karşı taraf) | Host'ta bir karenin sıkıştırılma süresi (ortalama ve en uzun) |
| Ağ (gidiş-dönüş) | Bir mesajın gidip gelme süresi (ms) |
| Bekleme (çözme öncesi) | Gelen karenin açılmayı beklediği süre |
| Çözme | Viewer'da karenin açılma süresi |
| Çizim | Karenin ekrana yazılma süresi |
| Kare hızı | Saniyede gösterilen ve gönderilen kare |
| Veri hızı | Saniyede alınan veri ve hedef |
| Düşen kare | Çizilmeden atlanan (viewer) ve ağ yoğun olduğu için gönderilemeyen (host) kareler |
| Uçuştaki kare | Yolda olan, henüz onaylanmamış kare sayısı |
| Anahtar kare | Saniyedeki tam kare sayısı (normalde 0; yalnızca başlangıçta ve ekran/monitör değişince) |

Her senaryoda paneli açın ve **ekran görüntüsünü** (veya telefonla fotoğrafını) alın.

**CSV kaydı:** Paneldeki **"CSV kaydını başlat"** düğmesi her saniyenin sayılarını bir dosyaya yazar. Dosya şurada olur:
`%AppData%\FoxiDesk\olcumler\olcum-TARİH-SAAT.csv` (dosyayı Excel ile açabilirsiniz). Dosyada yalnızca sayılar vardır; ekran içeriği, ad veya ID yoktur. İşiniz bitince **"CSV kaydını durdur"** deyin.

---

## 6. Sonuç tablosu (bunu doldurun)

Her satır bir deneme. Kopyalayıp doldurun:

| Tarih | Ağ (kablo/Wi-Fi) | Program | A: gecikme ortancası (ms) | B: kaydırma (1–5) | C: video (1–5) | D: sürükleme (1–5) | E: imleç (1–5) | FoxiDesk panel: kare hızı | FoxiDesk panel: kodlayıcı | Not |
|---|---|---|---|---|---|---|---|---|---|---|
| | Kablo | AnyDesk | | | | | | — | — | |
| | Kablo | FoxiDesk | | | | | | | | |
| | Wi-Fi | AnyDesk | | | | | | — | — | |
| | Wi-Fi | FoxiDesk | | | | | | | | |

Ayrıca şunları yazın:
- İki bilgisayarın ekran çözünürlüğü (ör. 1920×1080).
- Bağlantı yolu (FoxiDesk panelinde/kalite rozetinde: "Doğrudan (yerel ağ)" veya "Sunucu üzerinden").
- Varsa CSV dosyaları (e-postaya ekleyebilirsiniz; içerik yok, yalnızca sayı).

---

## 7. Sık sorulanlar

- **Sayılar fotoğrafta bulanık çıkıyor.** Telefonda pozlama süresi uzun. Ekran parlaklığını artırın, ortamı aydınlatın veya ağır çekim videodan kare seçin.
- **Viewer'daki sayı host'tan büyük çıktı.** Fotoğraf ekran yenilenirken çekilmiş; o fotoğrafı atın.
- **Ctrl+Shift+D uzak bilgisayara gitti mi?** Hayır. Bu kısayol FoxiDesk'te yerel kalır.
- **Gecikme deseni AnyDesk'te de kullanılabilir mi?** Evet; desen yalnızca host ekranında çalışan ayrı bir penceredir, hangi programla bakıldığı önemli değil.
