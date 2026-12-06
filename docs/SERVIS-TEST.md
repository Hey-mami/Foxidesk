# Servis modu ve katılımsız erişim — elle test (S4-2, S4-4)

CI bunları test **edemez**: oturum açma ekranı, UAC (güvenli masaüstü), Ctrl+Alt+Del, kullanıcı değiştirme. Bu adımlar iki VM ile yapılır.
**A** = bağlanan (teknisyen), **B** = servis kurulan bilgisayar. Kurulum: `docs/KURULUM.md` → "Servis modu".

Hazırlık (B):
1. Actions → Artifacts → **FoxiDesk-Service-win-x64** → zip'i açın (ör. `C:\Users\<siz>\Downloads\FoxiDesk-Service`).
2. **Yönetici olarak** komut istemi: `cd` ile klasöre girin → `FoxiDesk.exe --install-service`.
3. "Uzaktan Ctrl+Alt+Del gönderilmesine izin verilsin mi?" → **Evet** (bölüm 3 için gerekli).
4. Beklenen: "Servis çalışıyor." mesajı; `services.msc` içinde **FoxiDesk Servisi** "Çalışıyor", başlangıç "Otomatik".
5. B'de normal `FoxiDesk.exe`'yi açın: "Bu bilgisayar" kartında ID görünür ve "FoxiDesk servisi bağlantıları kabul ediyor" notu çıkar.

## 0. Süreçler ve yetkiler (S4-4)
Görev Yöneticisi → **Ayrıntılar** sekmesi → sütunlara "Kullanıcı adı" ve "Oturum kimliği" ekleyin (sağ tık → Sütun seç).

| # | Adım | Beklenen |
|---|---|---|
| 0.1 | B'de oturum açıkken listeye bakın | `FoxiDesk.Service.exe` **iki kez**: oturum 0'da SYSTEM (servis) ve sizin oturumunuzda SYSTEM (yakalama ajanı, penceresi yok). `FoxiDesk.exe` sizin oturumunuzda **sizin kullanıcı adınızla** (arayüz ajanı). SYSTEM olarak çalışan `FoxiDesk.exe` **yok** |
| 0.2 | Oturumu kilitleyin (`Win+L`), başka bilgisayardan değil B'nin kendisinden tekrar açın | Süreçler aynı kalır (oturum değişmedi) |
| 0.3 | A bağlıyken B'de arayüz `FoxiDesk.exe` (sizin kullanıcınız) sürecini Görev Yöneticisi'nden sonlandırın | Birkaç saniye içinde servis yeniden başlatır ve **bant geri gelir**; geri gelmezse en geç ~30 sn içinde A'nın bağlantısı kesilir ("Bağlantı sonlandırıldı"). Bant gizlenerek oturum sürdürülemez |
| 0.4 | `%ProgramData%\FoxiDesk\Service\service.log` (yönetici) | `capture agent connected`, `ui agent connected`; oturum açma ekranında yalnızca `capture agent connected` |
| 0.5 | A'dan bağlanın, viewer'daki kalite çipine bakın | Kodek **H.264** (servis modunda da; S4-4). Kodlayıcı yoksa "JPEG" — oturum yine çalışır |

## 1. Onaylı bağlantı (varsayılan)
| # | Adım | Beklenen |
|---|---|---|
| 1.1 | A'dan B'nin ID'sine bağlanın | B'de onay paneli çıkar (kullanıcı olarak çalışan arayüz ajanı gösterir). Uyarı metni, güvenlik kodu, "Reddet" varsayılan |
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
| 4.9b | C'den (izin listesinde değil) 20 kez herhangi bir şifre, ardından A'dan doğru şifre | C her seferinde hemen reddedilir; **A'nın erişimi kilitlenmez** (S4-4: yabancı cihaz sahibi kilitleyemez) |
| 4.10 | A'dan (izinli) 10 kez yanlış şifre | 1 saat kilit; servis yeniden başlatılsa da (`services.msc` → Yeniden başlat) kilit sürer; yönetici penceresinde "Kilidi sıfırla" |
| 4.11 | B kimse oturum açmamışken (oturum açma ekranı) A katılımsız bağlanır | Oturum açma ekranı görünür (bant yok: arayüz ajanı yalnızca kullanıcı oturum açınca başlar); Ctrl+Alt+Del → oturum açılabilir; oturum açılınca birkaç saniye içinde bant + balon görünür |
| 4.12 | `%ProgramData%\FoxiDesk\Service\audit.log` | Her denemede `unattended_request` + `unattended_ok/fail`; şifre **yok** |
| 4.13 | Standart kullanıcıyla `%ProgramData%\FoxiDesk\Service` açmayı deneyin | Erişim reddedilir |

## 6. Windows hesabıyla katılımsız erişim (S6-3) — gerçek domain gerekir
Gerekenler: bir etki alanı (DC), domain'e katılmış **B** (servis kurulu), domain'e katılmış **A** (teknisyen; domain
hesabıyla oturum açık, DC'ye ulaşıyor), AD'de bir grup (ör. `IT-Destek`) ve içinde teknisyen hesabı. Ayrıntılar:
`docs/kurumsal-dagitim.md`.

B'de **yönetici** PowerShell'de grubu SID ile açın (`CORP\IT-Destek` yerine kendi grubunuz):
```powershell
$sid = (New-Object System.Security.Principal.NTAccount('CORP\IT-Destek')).Translate([System.Security.Principal.SecurityIdentifier]).Value
New-Item -Path 'HKLM:\Software\Policies\FoxiDesk' -Force | Out-Null
Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' DomainAuthEnabled 1 -Type DWord
Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' DomainAuthGroups @($sid) -Type MultiString
```

| # | Adım | Beklenen |
|---|---|---|
| 6.1 | İlke yokken A: "Katılımsız bağlan" → "Windows hesabımla bağlan" | "Windows hesabıyla erişim reddedildi"; B'de onay paneli **çıkmaz** |
| 6.2 | İlkeyi yazın (yukarıdaki komutlar; servis yeniden başlatılmaz). A tekrar dener | Onay paneli yok; B'de bant **`CORP\teknisyen`** adını gösterir, balon "Windows hesabıyla"; audit.log'da `unattended_ok`, `user`, `userSid` |
| 6.3 | A'da `klist` | `HOST/<b-bilgisayarı>.<domain>` için bilet görünür (Kerberos kullanıldı) |
| 6.4 | Teknisyeni `IT-Destek` içindeki **iç içe** bir gruba taşıyın (ör. `IT-Destek` ⊃ `Saha-Ekibi` ⊃ kullanıcı); A'da oturumu kapatıp açın veya `klist purge` | Bağlantı yine kabul edilir (iç içe grup) |
| 6.5 | Grubu olmayan bir domain kullanıcısıyla A'da oturum açıp deneyin | Reddedilir; audit.log `unattended_fail` `domain_not_member` |
| 6.6 | Teknisyen hesabını AD'de **devre dışı** bırakın, A'da `klist purge`, tekrar deneyin | Reddedilir (bilet alınamaz: viewer "kimlik doğrulanamadı") |
| 6.7 | A'yı domain ağından ayırın (VPN kapalı / DC'ye ulaşamıyor), `klist purge`, deneyin | "Windows hesabınızla kimlik doğrulanamadı (Kerberos)"; NTLM'e **düşmez** |
| 6.8 | Domain'e katılmamış bir bilgisayardan deneyin | Reddedilir |
| 6.9 | Aynı A'dan 10 kez reddedilen deneme (ör. 6.5'teki hesapla) | 4. denemeden sonra bekleme, 10'dan sonra 1 saat kilit (`domain_backoff`/`domain_locked`); şifre yolu etkilenmez |
| 6.10 | Olay Görüntüleyicisi → Windows Günlükleri → Uygulama, kaynak **FoxiDesk** | 1110/1111 (bilgi), reddedilenlerde 1112 (uyarı); iletide `user=`, `userSid=`; belirteç/şifre **yok** |
| 6.11 | `Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' DomainAuthEnabled 0 -Type DWord` | Hemen (yeniden başlatmasız) reddedilir |
| 6.12 | (İsteğe bağlı) `DomainAuthRequireKnownDevice=1` | Yalnızca izin listesindeki cihazlardan (4.5) kabul |

Bilinçli olarak test edilmeyen: MITM/aktarım saldırısı elle kurulamaz; CI'da kanal bağı uyuşmazlığı testi var.

## 7. Olay Günlüğü ve bilgisayar adıyla bağlanma (S6-4)
| # | Adım | Beklenen |
|---|---|---|
| 7.1 | Servisi başlatın/durdurun, Olay Görüntüleyicisi → Uygulama | Kaynak **FoxiDesk**, olay 1000 (başladı) / 1001 (durdu) |
| 7.2 | Onaylı bir oturum açıp kapatın | 1100 istek, 1101 kabul, 1103 başladı, 1104 bitti; yalnızca meta veri |
| 7.3 | `Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' EventLogEnabled 0 -Type DWord` | Yeni olay yazılmaz (audit.log sürer) |
| 7.4 | Yerel ağ modunda A'nın listesi | B yalnızca ID ile görünür (ad yok) |
| 7.5 | B'de `Set-ItemProperty 'HKLM:\Software\Policies\FoxiDesk' LanAnnounceComputerName 1 -Type DWord` | ~2 sn içinde A'nın listesinde `B-ADI · 123 456 789` |
| 7.6 | A'da ID alanına B'nin adını yazıp Bağlan | B'ye bağlanır; pencere başlığında ad + ID |
| 7.7 | İkinci bir bilgisayarın adını aynı yapın (veya aynı adı duyuran ikinci kopya) | Listede iki satırda "Bu ad başka bir cihazda da var"; adı yazınca "ID'sine bakarak seçin" |
| 7.8 | A'da DNS adı yazın (ör. `b-adi.corp.example`) veya listede olmayan bir ad | DNS ile çözülür, bağlanır ve ID gösterilir; olmayan ad: "Ad bulunamadı" |

## 5. Kaldırma
1. Yönetici komut istemi: `"C:\Program Files\FoxiDesk\FoxiDesk.exe" --uninstall-service --purge` çalıştırmayın (kendi dizinini silemez);
   bunun yerine indirdiğiniz klasörden: `FoxiDesk.exe --uninstall-service --purge`.
2. Beklenen: servis silinir, `Program Files\FoxiDesk` ve `%ProgramData%\FoxiDesk\Service*` silinir, servis cihaz anahtarı silinir.
3. `SoftwareSASGeneration` ilkesi kendiliğinden geri alınmaz; gerekirse `reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System" /v SoftwareSASGeneration /f`.
