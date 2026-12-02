# Servis modu ve katılımsız erişim — elle test (S4-2)

CI bunları test **edemez**: oturum açma ekranı, UAC (güvenli masaüstü), Ctrl+Alt+Del, kullanıcı değiştirme. Bu adımlar iki VM ile yapılır.
**A** = bağlanan (teknisyen), **B** = servis kurulan bilgisayar. Kurulum: `docs/KURULUM.md` → "Servis modu".

Hazırlık (B):
1. Actions → Artifacts → **FoxiDesk-Service-win-x64** → zip'i açın (ör. `C:\Users\<siz>\Downloads\FoxiDesk-Service`).
2. **Yönetici olarak** komut istemi: `cd` ile klasöre girin → `FoxiDesk.exe --install-service`.
3. "Uzaktan Ctrl+Alt+Del gönderilmesine izin verilsin mi?" → **Evet** (bölüm 3 için gerekli).
4. Beklenen: "Servis çalışıyor." mesajı; `services.msc` içinde **FoxiDesk Servisi** "Çalışıyor", başlangıç "Otomatik".
5. B'de normal `FoxiDesk.exe`'yi açın: "Bu bilgisayar" kartında ID görünür ve "FoxiDesk servisi bağlantıları kabul ediyor" notu çıkar.

## 1. Onaylı bağlantı (varsayılan)
| # | Adım | Beklenen |
|---|---|---|
| 1.1 | A'dan B'nin ID'sine bağlanın | B'de onay paneli çıkar (SYSTEM ajanı gösterir). Uyarı metni, güvenlik kodu, "Reddet" varsayılan |
| 1.2 | B'de "Kontrol" işaretleyip kabul edin | A ekranı görür; B'de her monitörde üstte bant + bildirim balonu |
| 1.3 | Onay panelinde "Bu cihaza katılımsız erişim izni ver" | **İşaretsiz** gelir; işaretlemeden kabul edin → izin listesi değişmez (Ayarlar › Güvenlik) |
| 1.4 | B'de banttan "Bağlantıyı kes" | A'da "Bağlantı sonlandırıldı" |
| 1.5 | B'de yönetici olarak açılmış bir pencereye (ör. yönetici komut istemi) A'dan yazın | Yazı gider (servis SYSTEM; UIPI engeli yok) |

## 2. Oturum açma ekranı ve UAC
| # | Adım | Beklenen |
|---|---|---|
| 2.1 | Bağlıyken B'de `Win+L` (kilitle) | A'da kilit ekranı görünür (ajan Winlogon masaüstüne geçer); A'dan fare/klavye çalışır |
| 2.2 | A'dan Ctrl+Alt+Del düğmesi (araç çubuğu) | Düğme etkin (ipucu "Ctrl+Alt+Del gönder"); B'de güvenli ekran açılır, A'da görünür |
| 2.3 | A'dan parola yazıp oturum açın | B masaüstü gelir; bant ve oturum sürer |
| 2.4 | B'de yönetici gerektiren bir program açın (UAC istemi) | A'da UAC penceresi görünür; A'dan **Evet** tıklanabilir. UAC **kapatılmamıştır** (Denetim Masası'ndan kontrol edin) |
| 2.5 | Kontrol izni vermeden bağlanın | A'da Ctrl+Alt+Del düğmesi pasif; ipucu "kontrol izni gerekir" |
| 2.6 | `SoftwareSASGeneration` kapalı (kurulumda "Hayır") | A'da düğme pasif, ipucunda neden yazar |

## 3. Kullanıcı değiştirme / oturum kapatma
| # | Adım | Beklenen |
|---|---|---|
| 3.1 | B'de oturumu kapatın (Çıkış yap) | Etkin oturum kapanır; servis ajanı yeniden başlatır (birkaç sn). Oturum açma ekranında **onaylı** bağlantı reddedilir (onaylayacak kimse yok) |
| 3.2 | B'de ikinci kullanıcıya geçin (Kullanıcı değiştir) | Ajan yeni konsol oturumunda yeniden başlar; yeni bağlantıda onay paneli yeni kullanıcıda çıkar |
| 3.3 | `%ProgramData%\FoxiDesk\Service\service.log` (yönetici) | "agent started … session N", "session change: …" satırları; içerik/parola yok |

## 4. Katılımsız erişim (varsayılan KAPALI)
| # | Adım | Beklenen |
|---|---|---|
| 4.1 | A'da "Katılımsız bağlan" + herhangi bir şifre | "Katılımsız erişim reddedildi"; B'de onay paneli **çıkmaz** |
| 4.2 | B: Ayarlar › Güvenlik → "Yönet… (yönetici)" | UAC istemi; yönetici penceresi açılır. Standart kullanıcı yönetici parolası olmadan açamaz |
| 4.3 | Pencerede "aç" + 11 karakterlik şifre | "en az 12 karakter" hatası |
| 4.4 | 12+ karakter şifre, izinli cihaz yokken kaydet | "en az bir izinli cihaz gerekir" hatası |
| 4.5 | A'dan onaylı bağlanın, onay panelinde "Bu cihaza katılımsız erişim izni ver"i işaretleyip kabul edin | Ayarlar › Güvenlik listesinde A görünür |
| 4.6 | Yönetici penceresinde açın + şifre → Kaydet | "Katılımsız erişim AÇIK" |
| 4.7 | A: "Katılımsız bağlan" + doğru şifre | Onay paneli yok; B'de bant + balon "katılımsız erişimle bağlandı"; denetim kaydında `unattended_ok` |
| 4.8 | Başka bir cihazdan (C) doğru şifreyle | Reddedilir (izin listesinde değil) |
| 4.9 | A'dan 3 kez yanlış şifre, hemen 4. deneme doğru şifreyle | 4. deneme de reddedilir (bekleme); 2 sn sonra doğru şifre çalışır |
| 4.10 | 10 kez yanlış şifre | 1 saat kilit; servis yeniden başlatılsa da (`services.msc` → Yeniden başlat) kilit sürer; yönetici penceresinde "Kilidi sıfırla" |
| 4.11 | B kimse oturum açmamışken (oturum açma ekranı) A katılımsız bağlanır | Oturum açma ekranı görünür; Ctrl+Alt+Del → oturum açılabilir; oturum açılınca bant görünür |
| 4.12 | `%ProgramData%\FoxiDesk\Service\audit.log` | Her denemede `unattended_request` + `unattended_ok/fail`; şifre **yok** |
| 4.13 | Standart kullanıcıyla `%ProgramData%\FoxiDesk\Service` açmayı deneyin | Erişim reddedilir |

## 5. Kaldırma
1. Yönetici komut istemi: `"C:\Program Files\FoxiDesk\FoxiDesk.exe" --uninstall-service --purge` çalıştırmayın (kendi dizinini silemez);
   bunun yerine indirdiğiniz klasörden: `FoxiDesk.exe --uninstall-service --purge`.
2. Beklenen: servis silinir, `Program Files\FoxiDesk` ve `%ProgramData%\FoxiDesk\Service*` silinir, servis cihaz anahtarı silinir.
3. `SoftwareSASGeneration` ilkesi kendiliğinden geri alınmaz; gerekirse `reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System" /v SoftwareSASGeneration /f`.
