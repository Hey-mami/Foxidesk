# ADR-009: Katılımsız erişimde domain (Active Directory) kimliği
**Durum:** Kabul edildi (S6-3; PM kararı: yalnızca Kerberos, NTLM yalnızca Grup İlkesiyle)

## Bağlam
Katılımsız erişimin tek yolu "izinli cihaz + ortak şifre" idi (S4-2). Kurumda bu şifre teknisyenler arasında paylaşılır,
işten ayrılan kişiden geri alınamaz ve denetim kaydı "kim bağlandı" sorusunu yanıtlayamaz. Kurumlar zaten Active
Directory'de bir "IT-Destek" grubu tutar.

## Karar
1. Teknisyen kendi **Windows domain hesabıyla** doğrulanır; şifre yazılmaz (oturum açmış kullanıcının Kerberos bileti).
2. Mekanizma .NET'in yerleşik `System.Net.Security.NegotiateAuthentication` sınıfı (Windows'ta SSPI). **Yeni bağımlılık
   yok, kendi kriptomuz yok** (ADR-001, ADR-006). Belirteçler mevcut **iç TLS** içinde iki yeni mesajla taşınır
   (DOMAIN_AUTH_INFO 0x52, DOMAIN_AUTH_TOKEN 0x53; protocol.md §4.1.2).
3. **Yalnızca Kerberos.** Viewer NTLM'e düşmez. NTLM yalnızca hem host'ta hem teknisyen bilgisayarında ayrı ayrı
   `DomainAuthAllowNtlm=1` Grup İlkesi varsa (varsayılan kapalı) "Negotiate" ile kabul edilir. Yerel ayar (service.json)
   NTLM'i asla açamaz.
4. **Kanal bağı** (`tls-server-end-point`, RFC 5929) iki tarafta zorunlu; **karşılıklı doğrulama** zorunlu; taklit düzeyi
   yalnızca **Identification**.
5. Host (servis, SYSTEM) bileti bilgisayar hesabının `HOST/<fqdn>` SPN'i ile kabul eder; yetki, jetondaki (iç içe gruplar
   dahil) **izinli grup SID'leriyle** verilir. Gruplar Grup İlkesinde **SID** olarak (veya `ALAN\Grup`, SID'e çevrilir)
   yazılır; ad değişse de yetki kaymaz.
6. Varsayılan **kapalı**; Grup İlkesi (`DomainAuthEnabled`, `DomainAuthGroups`) veya yönetici servis ayarı açar, ilke ezer.
   Bant ve denetim kaydı aynen geçerli (PLAN.md §5 kural 1); kayıt `ALAN\kullanıcı` + SID yazar, belirteç asla.

## Kapsam (bilinçli sınır)
Domain grubu yetkisi **müşterinin domain'i / VPN'i içindeki** teknisyenler içindir: teknisyen bilgisayarı aynı (veya
güvenen) ormanda olmalı ve **etki alanı denetleyicisine (DC) ulaşabilmelidir** (Kerberos bileti için). İnternet
üzerinden veya başka bir domain'den bağlanan teknisyenler bu yolu kullanamaz; onlar için ileride **teknisyen
sertifikaları** (ayrı iş) gelecek. O zamana kadar onlar için şifre + izinli cihaz yolu (S4-2) geçerlidir.

## Tehdit analizi
| Tehdit | Önlem | Kalan risk |
|---|---|---|
| **Çalınan dizüstü** (teknisyen oturumu açık veya önbellekli kimlik bilgisiyle) | Bilet, DC'ye ulaşılmadan alınamaz: domain dışında (internet) çalışmaz. Hesap AD'de devre dışı bırakılınca/gruptan çıkarılınca yeni bilet alınamaz (en geç bilet ömrü, varsayılan 10 saat; grup üyeliği yeni bilette güncellenir). İsteğe bağlı `DomainAuthRequireKnownDevice=1`: ayrıca cihaz anahtarı izin listesinde olmalı. Denetim kaydı kişiyi gösterir | Orta: oturumu açık bir dizüstü VPN'e bağlıyken kullanılabilir (tüm domain hizmetleri için aynı). Kayıp bildiriminde hesabı kapatın |
| **NTLM'e düşme** (Kerberos yoksa Negotiate sessizce NTLM kullanır): kötü niyetli host NTLMv2 yanıtını çevrimdışı kırabilir veya başka bir sunucuya aktarabilir | Viewer yalnızca `Kerberos` paketini kullanır; host `Negotiate` isterse viewer'ın kendi ilkesi izin vermedikçe belirteç üretilmez. Tamamlanınca kullanılan paket iki uçta da denetlenir (`package`). NTLM yalnızca iki tarafta GPO ile | Düşük (varsayılan). GPO ile açılırsa: kanal bağı + SPN denetimi aktarımı engeller; çevrimdışı kırma riski kabul edilmiş olur |
| **Kanal bağı yoksa aktarım/MITM**: saldırgan teknisyenle host arasına girip belirteci kendi TLS bağlantısıyla gerçek host'a iletir | İki uç da iç TLS'in `tls-server-end-point` değerini SSPI'ye verir; farklı TLS (farklı sertifika) → `SEC_E_BAD_BINDINGS`. Kanal bağı alınamazsa host denemeyi başlatmaz (`domain_no_binding`), viewer belirteç üretmez. Test: `Token_bound_to_another_tls_connection_is_rejected` (Windows), `Channel_binding_is_the_same_on_both_ends_and_differs_per_host_key` | Düşük |
| **Sahte host** (teknisyeni kendine bağlatıp jetonunu kullanmak) | Karşılıklı doğrulama: viewer, host'un SPN'in sahibi (bilgisayar hesabı) olduğunu AP-REP ile kanıtlamadan gelen kabulü reddeder. Taklit düzeyi Identification: host jetonla teknisyen adına hiçbir kaynağa erişemez, yetki devri yok | Düşük |
| **İç içe gruplar / geniş grup** | Üyelik `WindowsPrincipal.IsInRole(SID)` (CheckTokenMembership): PAC'teki iç içe gruplar dahil, "yalnızca reddet" SID'leri hariç. Domain Users, Domain Computers, Everyone, Authenticated Users gibi geniş SID'ler izinli grup olamaz (`DomainSids.IsTooBroad`); yalnızca `S-1-5-21-…-RID` | Orta: AD'de izinli gruba iç içe eklenen her grup yetki alır — grup yönetimi kurumun sorumluluğu (belge: kurumsal-dagitim.md) |
| **Tahmin / kaba kuvvet / DoS** | Cihaz başına 3 ücretsiz, sonra üstel bekleme, 10'da 1 saat kilit (bellekte, 1024 LRU); genel dakikada 30. SSPI'den önce denetlenir. Şifre yolundan ayrı: biri diğerini kilitleyemez | Düşük |
| **Bilgi sızması** | SPN (bilgisayar FQDN) yalnızca özellik açıkken ve viewer istediğinde gider; ret nedeni viewer'a söylenmez (`unattended_denied`) | Düşük |

## Uygulama notu (Linux .NET)
.NET'in Linux sunucu tarafında `GetChannelBinding(Endpoint)` istemci sertifikasının özetini döndürüyor. Core bu yüzden
`EndpointBinding` ile sunucu tarafında değeri kendisi hesaplar (sertifika DER'inin imza algoritmasına göre SHA-256/384/512
özeti, SEC_CHANNEL_BINDINGS düzeni); Windows'ta Schannel'in değeri kullanılır. Üretim host'u yalnızca Windows'tur.

## Sonuçlar
- Teknisyen bazında iz (kim, hangi SID) Olay Günlüğü'ne de gider (S6-4, olay 1111/1112).
- Gerçek Kerberos yalnızca gerçek domain'de sınanabilir: CI'da aynı SSPI yolu yalnızca-test NTLM anahtarıyla döngüde sınanır;
  elle adımlar SERVIS-TEST.md §6.
