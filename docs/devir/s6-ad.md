# Devir notu: S6-3 (domain grubuyla katılımsız erişim) + S6-4 (Olay Günlüğü, adla bağlanma)

Dal: `faz/ci-s6-ad` (taban `faz/ci-s5-all` @ 2da0052). `faz/3-urun`'a birleştirilmedi.

## Karar (PM): yalnızca Kerberos, NTLM'e düşme yok
- Viewer yalnızca `Kerberos` paketiyle belirteç üretir. NTLM yalnızca host'ta **ve** teknisyen bilgisayarında ayrı ayrı
  `HKLM\Software\Policies\FoxiDesk\DomainAuthAllowNtlm=1` varsa ("Negotiate"). Yerel ayar NTLM'i açamaz.
- Kanal bağı (`tls-server-end-point`) iki uçta zorunlu; karşılıklı doğrulama zorunlu; taklit düzeyi Identification.
- Kapsam: teknisyen müşterinin domain'i/VPN'i içinde (DC'ye ulaşıyor). İnternet/başka domain → ileride teknisyen
  sertifikaları (ayrı iş). Ayrıntı: `docs/adr/009-domain-kimlik.md`.

## Yapılanlar
- Protokol: 0x52 DOMAIN_AUTH_INFO, 0x53 DOMAIN_AUTH_TOKEN, `caps.domainAuth` (protocol.md §4.1.2); LAN duyurusunda
  isteğe bağlı `name`, DNS adıyla bağlanma (§5.3).
- Core: `DomainUnattendedAccess` (ilke, SID denetimi, hız sınırı/kilit), `HostSession.DomainAuth.cs`,
  `ViewerSession.DomainAuth.cs`, `NegotiateDomainClient`, `EndpointBinding` (Linux .NET kanal bağı hatasına çözüm),
  `ManagedPolicy`, `AuditEventIds` + `CompositeAuditLog`, `LanNames`, `ViewerConnector.ConnectLanByNameAsync`,
  bant IPC'de `DomainUser`.
- Windows: `NegotiateDomainAuthenticator` (SPN `HOST/<fqdn>`, IsInRole), `RegistryPolicySource`, `EventLogAuditLog`.
- Servis: ilke, domain erişimi, Olay Günlüğü (1000/1001 + oturum olayları), ilkeyle ad duyurusu, durum alanları.
- Desktop: "Katılımsız bağlan" altında "Şifreyle / Windows hesabımla bağlan"; ID alanına ad/DNS adı; listede
  "AD · ID" ve aynı ad uyarısı; bantta doğrulanmış `ALAN\kullanıcı`; yeni hata metinleri; ekran görüntüsü senaryoları
  25/26/27.
- Belgeler: ADR-009, `docs/kurumsal-dagitim.md` (ilke değerleri, olay kimlikleri, MSI kaynak kaydı),
  SERVIS-TEST.md §6–7, protocol.md.

## Kalanlar
- CI'yi yeşile getirmek: Windows işinde görülen hatalar (FileBrowse/Downloads `connection_lost`, CollabUi WindowChrome,
  Agent_dispose timeout) diğer dallarda da görülen kararsız testler; yeni Windows testleri
  (`DomainAuthWindowsTests`: NTLM döngü, kanal bağı uyuşmazlığı, SPN, Kerberos-only, uçtan uca, ilke, Olay Günlüğü)
  ilk kez CI'da koşuyor — sonuçları kontrol edin. Ekran görüntüsü düzen raporu (25–27) 0 bulgu olmalı.
- core-api.md, threat-model.md (§4.3b ad taklidi, yeni domain bölümü), CHANGELOG.md, docs/NEXT.md, BACKLOG durumu
  güncellenmedi (yapılacak).
- Yönetici penceresinde (UnattendedAdmin) domain ayarı arayüzü yok: şimdilik yalnızca Grup İlkesi/kayıt defteri.
- S6-2 ADMX şablonu `RegistryPolicySource` değer adlarıyla hizalanmalı; S6-1 MSI olay kaynağını kaydetmeli.

## Nasıl doğrulanır
```bash
dotnet build FoxiDesk.sln
dotnet test app/FoxiDesk.Tests --filter "DomainAuthTests|LanNameTests|AuditEventIdsTests"
gh run list --branch faz/ci-s6-ad
```
Gerçek domain adımları: `docs/SERVIS-TEST.md` §6 (Kerberos, iç içe grup, devre dışı hesap, DC'siz, NTLM'e düşmeme,
Olay Görüntüleyicisi) ve §7 (olay kimlikleri, adla bağlanma, ad çakışması).
