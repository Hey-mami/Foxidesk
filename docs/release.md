# Sürüm yayınlama ve güncelleme imzası (S3-3, Faz 8)

Bu belge güncelleme manifest'inin nasıl imzalanıp yayınlandığını anlatır.
**Kural (PLAN.md §5 madde 8):** imza anahtarları en değerli varlıktır. Çevrimdışı tutulur;
CI'a, sunucuya, buluta, e-postaya, sohbete ve **repoya asla** konmaz.

> Ders: 2024'te bir uzaktan erişim üreticisinin üretim sistemleri ele geçirildi; kod imzalama
> sertifikalarını iptal edip tüm kullanıcılarına yeni sürüm dağıtmak zorunda kaldı. Anahtar
> internete bağlı bir makinedeyse, o makineyi ele geçiren sahte "güncelleme" imzalayabilir.

Şu an istemci yalnızca **yeni sürüm olduğunu bildirir**; indirme ve kurulum yapmaz
(Authenticode doğrulamasıyla birlikte Faz 8 sonunda gelecek).

---

## 1. Nasıl çalışır (kısa)

- Sunucuda kanal başına iki dosya durur:
  `https://<sunucu>/<kök>/stable/manifest.json` ve `.../stable/manifest.json.sig` (beta için `beta/`).
- `manifest.json.sig`, manifest'in **ham baytları** üzerinde ECDSA P-256 / SHA-256 imzasıdır
  (base64 DER), bir JSON sarmalayıcıda: `{"keyId":"…","sig":"…"}`.
  `keyId` = imzalayan açık anahtarın SHA-256(SPKI) özetinin ilk 8 baytı (hex).
- Uygulama, `app/FoxiDesk.Core/Update/UpdateKeys.cs` içine gömülü açık anahtar listesiyle doğrular.
- İstemci denetimleri: yalnızca https · manifest ≤ 64 KiB, imza ≤ 4 KiB · imza geçerli ve anahtar
  listede · ürün adı ve kanal eşleşiyor · sürüm mevcut sürümden **büyük** (eşit/eski asla önerilmez) ·
  daha önce görülen en yüksek sürümden eski geçerli bir manifest gelirse (tekrar oynatma) yok sayılır ·
  mevcut sürüm `minVersion`'dan eskiyse güncelleme "önemli/zorunlu" işaretlenir · (ileride) indirilen
  dosya manifest'teki boyutla sınırlanır ve SHA-256'sı eşleşmezse silinir.

Manifest biçimi:

```json
{"schema":1,"product":"FoxiDesk","channel":"stable","version":"0.2.0","minVersion":"0.1.0",
 "released":"2027-01-15T10:00:00Z","notes":"Yenilikler…",
 "files":[{"name":"FoxiDesk.App.exe","url":"https://…/FoxiDesk.App.exe","size":12345678,"sha256":"<64 küçük harf hex>"}]}
```

`product`, `brand/brand.json`'daki ürün adıyla birebir aynı olmalıdır.
Sürüm, `app/FoxiDesk.App/FoxiDesk.App.csproj` içindeki `<Version>` değeridir (SemVer 2.0).

---

## 2. Üretim anahtarı oluşturma (bir kez, çevrimdışı)

Gerekenler: internete **hiç** bağlanmayacak bir bilgisayar (veya canlı USB ile açılan, ağ kartı
kapalı bir Linux), iki adet şifreli USB bellek, `foxidesk-sign` aracı.

1. İnternete bağlı makinede aracı derleyin (Go yalnızca standart kütüphane kullanır):
   ```bash
   cd tools/foxidesk-sign
   GOOS=linux GOARCH=amd64 CGO_ENABLED=0 go build -trimpath -o foxidesk-sign .
   sha256sum foxidesk-sign
   ```
   İkiliyi ve özetini bir USB'ye kopyalayın.
2. Çevrimdışı makinede özeti tekrar kontrol edin (`sha256sum foxidesk-sign`), sonra:
   ```bash
   ./foxidesk-sign keygen -out /media/guvenli-usb-1/foxidesk-update-1.pem
   ```
   Araç repo (git) klasörünün içine yazmayı ve var olan dosyanın üzerine yazmayı reddeder.
   Ekrana yalnızca **keyId** ve **açık anahtar (SPKI base64)** yazar.
3. Yedekler: anahtar dosyasını **ikinci** şifreli USB'ye kopyalayın (iki yedek, iki ayrı fiziksel yer —
   ör. ev kasası ve banka kiralık kasası). USB şifresini parola yöneticisinde değil, kâğıtta kasada tutun.
4. Açık anahtarı ve keyId'yi not alın (bunlar sır değildir) ve `UpdateKeys.cs`'e ekleyin:
   ```csharp
   internal const string Production1 = "MFkw…";   // keyId …
   public static IReadOnlyList<string> Trusted { get; } = [Production1];
   ```
   **İlk genel sürümden önce** geliştirme anahtarını (`Development`) listeden ve dosyadan silin.

> Geliştirme anahtarı (`keyId 6ad8f00239837cd6`) yalnızca deneme sunucuları içindir; özel anahtarı
> geliştiricinin bilgisayarında repo dışında durur (`~/.foxidesk/dev-update-key.pem`). Ona üretim
> anahtarı muamelesi yapılmaz.

---

## 3. Sürüm yayınlama

1. CI'ın ürettiği `FoxiDesk-win-x64` artifact'ini indirin; `SHA256SUMS.txt` ile doğrulayın.
   (Authenticode imzası Faz 8 §8.4 — donanım token'ı ile — ayrıca atılır.)
2. Dosyanın boyut ve özetini alın:
   ```bash
   ./foxidesk-sign hash FoxiDesk.App.exe
   # "name": "FoxiDesk.App.exe", "size": 12345678, "sha256": "…"
   ```
3. `manifest.json`'ı yazın (yukarıdaki biçim). `version` > yayındaki sürüm olmalı.
   Kullanıcıları zorunlu güncellemeye itmek için `minVersion`'ı yükseltin (ör. güvenlik düzeltmesi).
4. `manifest.json`'ı USB ile **çevrimdışı** makineye taşıyın ve imzalayın:
   ```bash
   chmod 600 /media/guvenli-usb-1/foxidesk-update-1.pem   # araç başkalarınca okunabilir anahtarı reddeder
   ./foxidesk-sign sign -key /media/guvenli-usb-1/foxidesk-update-1.pem -manifest manifest.json
   ```
   Araç önce manifest'i denetler (schema, kanal, SemVer, https, sha256 biçimi); hatalıysa imzalamaz.
   Çıktı: `manifest.json.sig`. USB'yi çıkarıp kasaya geri koyun.
5. İnternete bağlı makinede doğrulayın:
   ```bash
   ./foxidesk-sign verify -pub "<SPKI base64>" -manifest manifest.json
   ```
6. Önce exe'yi, **sonra** `manifest.json` ve `manifest.json.sig`'i sunucuya yükleyin
   (`stable/` veya `beta/`). Önce `beta`'da deneyin.
7. Bir istemcide Ayarlar → Güncelleme sunucusu adresini girip `app.log`'da
   `Güncelleme denetimi: durum=UpdateAvailable …` satırını görün.

**Dikkat:** manifest imzalandıktan sonra tek bir bayt bile değişirse (boşluk, satır sonu dahil) imza
geçersiz olur. Dosyayı imzadan sonra düzenlemeyin; FTP "metin modu" gibi satır sonu çeviren yükleme
yöntemleri kullanmayın.

---

## 4. Anahtar döndürme (rotation)

Planlı değişim (ör. yılda bir veya USB yenilenirken):

1. Çevrimdışı makinede yeni anahtar üretin (`foxidesk-update-2.pem`), iki yedek alın.
2. Yeni açık anahtarı `UpdateKeys.Trusted`'a **ekleyin** (eskisiyle birlikte) ve bu sürümü
   **eski anahtarla** imzalayarak yayınlayın.
3. Kullanıcıların çoğu bu sürüme geçince sonraki sürümleri yeni anahtarla imzalayın.
4. Bir sonraki sürümde eski anahtarı listeden çıkarın. Eski özel anahtarı imha edin
   (USB'yi biçimlendirip fiziksel olarak yok edin).

## 5. Anahtar sızarsa (olay müdahalesi)

Şüphe bile yeterlidir — anahtar sızmış kabul edin.

1. **Hemen:** sızan anahtarın keyId'sini not edin. Güncelleme sunucusundaki tüm dosyaların
   özetlerini bilinen değerlerle karşılaştırın; tanımadığınız manifest'i kaldırın.
2. Yedekteki **başka** bir anahtarla (yoksa çevrimdışı yeni üretin) imzalanmış, `UpdateKeys`'ten
   sızan keyId'yi **çıkaran** bir sürüm hazırlayın; `minVersion`'ı bu sürüme yükseltin
   (istemciler "önemli güncelleme" görür).
   - Sızan anahtar hâlâ listede olan eski istemciler o anahtarla imzalanmış sahte manifest'e
     inanabilir. Bu yüzden Faz 8'deki kurulum adımı ayrıca **Authenticode yayıncı denetimi**
     yapar (YOL-HARITASI §8.3 madde 4): sahte manifest, bizim kod imzalama sertifikamızla imzalanmamış
     bir exe'yi kurduramaz. İki anahtarın aynı anda sızmaması için ayrı yerlerde tutulurlar.
3. Kullanıcıları duyuru ile bilgilendirin (web sitesi, e-posta): ne oldu, hangi sürüme geçilmeli,
   elle nasıl indirilir. `SECURITY.md`'deki iletişim kanalını kullanın.
4. Kök neden: anahtar nasıl dışarı çıktı? Çevrimdışı makine/USB süreci gözden geçirilir.
5. `CHANGELOG.md`'ye "Güvenlik" başlığıyla kayıt düşün.

## 6. Asla yapılmayacaklar

- Anahtarı CI gizli değişkenine, sunucuya, buluta veya repoya koymak (`.gitignore` `*.pem`/`*.key`
  dosyalarını dışlar, ama buna güvenmeyin; araç zaten git klasörüne yazmayı reddeder).
- Anahtarı internete bağlı makinede açmak ya da sohbet/e-posta ile göndermek.
- Manifest'i imzaladıktan sonra düzenlemek.
- Eski sürümü "geri almak" için `version`'ı düşürmek: istemciler eski sürümü asla önermez.
  Hatalı sürümü düzeltmek için daha yüksek sürüm numarasıyla yeni sürüm yayınlanır.
